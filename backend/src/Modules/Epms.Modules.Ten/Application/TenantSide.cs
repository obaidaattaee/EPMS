using System.Text.Json;
using Epms.Kernel;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using StackExchange.Redis;

namespace Epms.Modules.Ten.Application;

public sealed record SubscriptionPlanDto(Guid Id, string Code, string NameEn, string NameAr, string DescriptionEn, string DescriptionAr);
public sealed record FeatureOnDto(string Key, bool Enabled);
public sealed record QuotaDto(string Kind, long Used, long? Limit, int Pct);
public sealed record TrendPoint(string Month, long ActiveUsers, long StorageBytes);
public sealed record SubscriptionDto(SubscriptionPlanDto Plan, string Edition, string Region, DateOnly? RenewsAt, IReadOnlyList<FeatureOnDto> Features,
    IReadOnlyList<QuotaDto> Quotas, IReadOnlyList<TrendPoint> Trend);
public sealed record QuotaStatusItem(string Kind, int Pct, bool Blocked);
public sealed record QuotaStatusDto(IReadOnlyList<QuotaStatusItem> Quotas);
public sealed record OnboardingStepDto(string Key, string Status, bool Auto, DateTimeOffset? CompletedAt, string? SkipReason);
public sealed record OnboardingAdminDto(string Name, string Email);
public sealed record OnboardingDto(string TenantNameEn, string TenantNameAr, OnboardingAdminDto? Admin, int Done, int Total, int Pct, IReadOnlyList<OnboardingStepDto> Steps);
public sealed record OnboardingUpdate(string? Status, string? Reason);
public sealed record DnsRecordDto(string Type, string Name, string Value);
public sealed record DomainsDto(string Subdomain, string Host, string? CustomDomain, string? CustomDomainStatus, IReadOnlyList<DnsRecordDto> Records, string? FailureReason);
public sealed record CustomDomainRequest(string? Domain);
public sealed record MyTenantDto(string Slug, string NameEn, string NameAr, bool Current, string Url);
public sealed record SwitchTenantRequest(string? Slug);
public sealed record SwitchTenantDto(string Url);

/// <summary>Tenant admin views of the subscription (TEN-04/05) and the quota banner data.</summary>
public sealed class SubscriptionService(DbSession session, ITenantContext tenant, QuotaService quotas, FlagWriter flags, IClock clock)
{
    public async Task<SubscriptionDto> GetAsync(CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var plan = (await Sql.ListAsync(conn, session.Transaction, """
            SELECT p.id, p.code, p.name_en, p.name_ar, p.description_en, p.description_ar, pr.renews_at FROM ten.tenant_profile pr JOIN ten.plan p ON p.id = pr.plan_id
            WHERE pr.tenant_id = $1
            """, r => (Plan: new SubscriptionPlanDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)),
                Renews: r.IsDBNull(6) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(6)), ct, tenant.TenantId)).FirstOrDefault();
        if (plan.Plan is null) throw new EpmsProblemException(404, "subscription_not_found");
        // "The page numbers match usage_snapshot for that day": refresh today's snapshot, then read the same numbers.
        var snap = await quotas.SnapshotAsync(ct);
        var uses = await quotas.UsesAsync(ct);
        var quotaDtos = uses.Select(u =>
        {
            var used = u.Kind switch { QuotaKinds.Users => snap.Users, QuotaKinds.Storage => snap.StorageBytes, QuotaKinds.AiTokens => snap.AiTokens, _ => snap.Documents };
            var q = new QuotaUse(u.Kind, used, u.Limit);
            return new QuotaDto(u.Kind, used, u.Limit, q.Pct);
        }).ToList();
        var features = (await flags.ResolveAsync(tenant.TenantId, ct)).Select(f => new FeatureOnDto(f.Key, f.Enabled)).ToList();
        var since = new DateOnly(clock.UtcNow.Year, clock.UtcNow.Month, 1).AddMonths(-11);
        conn = await session.OpenAsync(ct);
        var monthly = (await Sql.ListAsync(conn, session.Transaction, """
            SELECT to_char(day, 'YYYY-MM'), max(active_users), max(storage_bytes) FROM ten.usage_snapshot WHERE tenant_id = $1 AND day >= $2 GROUP BY 1
            """, r => (r.GetString(0), (long)r.GetInt32(1), r.GetInt64(2)), ct, tenant.TenantId, since)).ToDictionary(x => x.Item1);
        var trend = Enumerable.Range(0, 12).Select(i => since.AddMonths(i).ToString("yyyy-MM"))
            .Select(m => monthly.TryGetValue(m, out var v) ? new TrendPoint(m, v.Item2, v.Item3) : new TrendPoint(m, 0, 0)).ToList();
        var t = tenant.Tenant!;
        return new SubscriptionDto(plan.Plan, t.Edition, t.Region, plan.Renews, features, quotaDtos, trend);
    }

    public async Task<QuotaStatusDto> StatusAsync(CancellationToken ct) =>
        new((await quotas.UsesAsync(ct)).Where(u => u.Limit is not null && u.Pct >= 80)
            .Select(u => new QuotaStatusItem(u.Kind, u.Pct, QuotaMath.Blocks(u.Used, u.Limit, 1))).ToList());
}

/// <summary>TEN-06 guided onboarding: each step is done when its source module says so, or marked done/skipped (skip needs a reason).</summary>
public sealed class OnboardingService(DbSession session, IUnitOfWork uow, ITenantContext tenant, ICurrentUser me, IAuditWriter audit, IClock clock, IServiceProvider sp)
{
    public async Task<OnboardingDto> GetAsync(CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var stored = (await Sql.ListAsync(conn, session.Transaction,
            "SELECT step, status, completed_at, skip_reason FROM ten.tenant_onboarding_step WHERE tenant_id = $1",
            r => (Step: r.GetString(0), Status: r.GetString(1), At: r.D(2), Reason: r.S(3)), ct, tenant.TenantId)).ToDictionary(x => x.Step);

        var admins = (await sp.GetRequiredService<IUserDirectory>().ListByPermissionAsync(TenPermissions.ConfigOrg, ct)).Where(u => u.Status == "active").ToList();
        var auto = new Dictionary<string, bool>
        {
            ["admin"] = admins.Count > 0,
            ["languages"] = admins.Count > 0, // English is fixed, Arabic ships enabled: done once the admin is in (M19-US-07)
            ["branding"] = sp.GetService<IBranding>() is { } b && (await b.GetAsync(ct)).LogoFileId is not null,
            ["sso"] = sp.GetService<IIdentityProviderStatus>() is { } idp && await idp.ActiveCountAsync(ct) > 0,
            // HR sync status arrives with M20 (IHrSyncStatus); until then the step is ticked by hand after an import.
            ["org_data"] = false,
            ["frameworks"] = sp.GetService<IFrameworkQuery>() is { } fw && (await fw.ListAsync(true, ct)).Count > 0,
        };
        var steps = OnboardingSteps.All.Select(k =>
        {
            stored.TryGetValue(k, out var s);
            if (auto[k]) return new OnboardingStepDto(k, "done", true, s.Status == "done" ? s.At : null, null);
            return s.Status is "done" or "skipped" ? new OnboardingStepDto(k, s.Status, false, s.At, s.Reason) : new OnboardingStepDto(k, "pending", false, null, null);
        }).ToList();
        var done = steps.Count(s => s.Status is "done" or "skipped");
        var admin = admins.OrderBy(a => a.NameEn).FirstOrDefault();
        var t = tenant.Tenant!;
        return new OnboardingDto(t.NameEn, t.NameAr, admin is null ? null : new OnboardingAdminDto(admin.NameEn, admin.Email), done, steps.Count,
            steps.Count == 0 ? 0 : done * 100 / steps.Count, steps);
    }

    public async Task<OnboardingDto> UpdateAsync(string step, OnboardingUpdate req, CancellationToken ct)
    {
        if (!OnboardingSteps.All.Contains(step)) throw new NotFoundException();
        if (req.Status is not ("done" or "skipped" or "pending")) throw new ValidationFailedException(new Dictionary<string, string[]> { ["status"] = ["done, skipped or pending"] });
        if (req.Status == "skipped" && (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length < 3 || req.Reason.Length > 300))
            throw new EpmsProblemException(422, "reason_required");
        await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            await Sql.ExecAsync(conn, session.Transaction, """
                INSERT INTO ten.tenant_onboarding_step (tenant_id, step, status, completed_by, completed_at, skip_reason) VALUES ($1, $2, $3, $4, $5, $6)
                ON CONFLICT (tenant_id, step) DO UPDATE SET status = EXCLUDED.status, completed_by = EXCLUDED.completed_by,
                    completed_at = EXCLUDED.completed_at, skip_reason = EXCLUDED.skip_reason
                """, c, tenant.TenantId, step, req.Status, req.Status == "pending" ? null : me.UserId,
                req.Status == "pending" ? Sql.Null(NpgsqlTypes.NpgsqlDbType.TimestampTz) : clock.UtcNow, req.Status == "skipped" ? req.Reason!.Trim() : null);
            audit.Record("tenant.onboarding_step", "onboarding_step", step, after: new { status = req.Status, reason = req.Status == "skipped" ? req.Reason!.Trim() : null });
        }, ct);
        return await GetAsync(ct);
    }
}

/// <summary>
/// TEN-07: the tenant's subdomain and an optional customer-owned domain. Proof of control is a per-tenant random token published as
/// TXT <c>_epms-challenge.&lt;domain&gt;</c> = <c>epms-verify=&lt;token&gt;</c> (real DNS lookup) AND the domain pointing at the ingress; then
/// cert-manager issues the certificate and only an issued certificate makes the domain active (and resolvable to this tenant).
/// A domain claimed by another tenant is refused (canonical, case-insensitive, IDN-normalised).
/// </summary>
public sealed class DomainService(DbSession session, IUnitOfWork uow, ITenantContext tenant, IAuditWriter audit, PlatformDb db, IOptions<TenOptions> options,
    IOptions<KernelOptions> kernel, ITenantDirectoryReader directory, TenantUrls urls, IDnsResolver dns, ICertificateIssuer certificates,
    Microsoft.Extensions.Hosting.IHostEnvironment env)
{
    public const string ChallengeLabel = "_epms-challenge";

    public async Task<DomainsDto> GetAsync(CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var row = (await Sql.ListAsync(conn, session.Transaction, """
            SELECT subdomain, custom_domain, custom_domain_status, custom_domain_token, custom_domain_error FROM ten.tenant_profile WHERE tenant_id = $1
            """, r => (Sub: r.GetString(0), Domain: r.S(1), Status: r.S(2), Token: r.S(3), Error: r.S(4)), ct, tenant.TenantId)).FirstOrDefault();
        var sub = row.Sub ?? tenant.Tenant!.Slug;
        var records = row.Domain is null || row.Token is null ? new List<DnsRecordDto>() :
        [
            new("CNAME", row.Domain, options.Value.IngressHost),
            new("TXT", $"{ChallengeLabel}.{row.Domain}", $"epms-verify={row.Token}"),
        ];
        return new DomainsDto(sub, urls.Host(sub), row.Domain, row.Status, records, row.Error);
    }

    public async Task<DomainsDto> SetAsync(CustomDomainRequest req, CancellationToken ct)
    {
        var problem = CustomDomainRules.Check(req.Domain, [.. kernel.Value.BaseDomains, options.Value.PublicDomain]);
        if (problem is not null) throw new EpmsProblemException(422, "domain_" + problem);
        var domain = CustomDomainRules.Normalize(req.Domain)!;
        if (await ClaimedElsewhereAsync(domain, ct)) throw new EpmsProblemException(409, "domain_taken");
        try
        {
            await uow.ExecuteAsync(async c =>
            {
                var conn = await session.OpenAsync(c);
                // A new token every time the domain is (re)entered: an old TXT record never proves control of a new claim.
                await Sql.ExecAsync(conn, session.Transaction, """
                    UPDATE ten.tenant_profile SET custom_domain = $2, custom_domain_status = 'pending_dns', custom_domain_token = $3, custom_domain_error = NULL WHERE tenant_id = $1
                    """, c, tenant.TenantId, domain, OperatorOidcClient.RandomToken());
                audit.Record("tenant.custom_domain_set", "tenant", tenant.TenantId.ToString(), after: new { domain });
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new EpmsProblemException(409, "domain_taken");
        }
        await SetResolverDomainAsync(null, ct);
        return await GetAsync(ct);
    }

    /// <summary>One step per call: pending_dns/failed → issuing (TXT token AND ingress target) → active (certificate issued).</summary>
    public async Task<DomainsDto> VerifyAsync(CancellationToken ct)
    {
        var current = await GetAsync(ct);
        if (current.CustomDomain is null) throw new EpmsProblemException(409, "domain_not_set");
        var domain = current.CustomDomain;
        if (await ClaimedElsewhereAsync(domain, ct)) throw new EpmsProblemException(409, "domain_taken");
        string next;
        string? error = null;
        if (current.CustomDomainStatus is "issuing" or "active")
        {
            var cert = await certificates.StatusAsync(tenant.TenantId, domain, ct);
            (next, error) = cert switch { "issued" => ("active", null), "failed" => ("failed", "certificate_failed"), _ => ("issuing", null) };
        }
        else
        {
            error = await ProofErrorAsync(domain, current.Records.First(r => r.Type == "TXT").Value, ct);
            next = error is null ? "issuing" : "failed";
            if (error is null) await certificates.RequestAsync(tenant.TenantId, domain, ct);
        }
        await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            await Sql.ExecAsync(conn, session.Transaction, "UPDATE ten.tenant_profile SET custom_domain_status = $2, custom_domain_error = $3 WHERE tenant_id = $1",
                c, tenant.TenantId, next, error);
            audit.Record("tenant.custom_domain_verified", "tenant", tenant.TenantId.ToString(), after: new { domain, status = next, error });
        }, ct);
        if (next == "active") await SetResolverDomainAsync(domain, ct);
        return await GetAsync(ct);
    }

    /// <summary>null when the tenant proved control: the exact TXT value at the challenge name, and the domain reaching the ingress.</summary>
    private async Task<string?> ProofErrorAsync(string domain, string expected, CancellationToken ct)
    {
        // Development only: listed demo domains skip DNS (never honoured in other environments).
        if (Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsDevelopment(env)
            && options.Value.VerifiedCustomDomains.Any(d => CustomDomainRules.Normalize(d) == domain)) return null;
        var txt = await dns.TxtAsync($"{ChallengeLabel}.{domain}", ct);
        if (txt.Count == 0) return "txt_missing";
        if (!txt.Any(t => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(t.Trim()), System.Text.Encoding.UTF8.GetBytes(expected)))) return "txt_mismatch";
        var target = await dns.AddressesAsync(options.Value.IngressHost, ct);
        var mine = await dns.AddressesAsync(domain, ct);
        return target.Count > 0 && mine.Any(a => target.Contains(a)) ? null : "not_pointing_to_ingress";
    }

    /// <summary>Another tenant already claimed (any status) or serves this domain. Checked on the operator plane: the tenant can't see other rows.</summary>
    private async Task<bool> ClaimedElsewhereAsync(string domain, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await Sql.ScalarLongAsync(conn, null, """
            SELECT (SELECT count(*) FROM ten.tenant_profile WHERE lower(custom_domain) = $1 AND tenant_id <> $2)
                 + (SELECT count(*) FROM kernel.tenant WHERE lower(custom_domain) = $1 AND id <> $2)
            """, ct, domain, tenant.TenantId) > 0;
    }

    public async Task<DomainsDto> RemoveAsync(CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            await Sql.ExecAsync(conn, session.Transaction, """
                UPDATE ten.tenant_profile SET custom_domain = NULL, custom_domain_status = NULL, custom_domain_token = NULL, custom_domain_error = NULL WHERE tenant_id = $1
                """, c, tenant.TenantId);
            audit.Record("tenant.custom_domain_removed", "tenant", tenant.TenantId.ToString());
        }, ct);
        await SetResolverDomainAsync(null, ct);
        return await GetAsync(ct);
    }

    /// <summary>kernel.tenant.custom_domain drives host resolution (written on the operator plane, for this tenant only).</summary>
    private async Task SetResolverDomainAsync(string? domain, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await Sql.ExecAsync(conn, null, "UPDATE kernel.tenant SET custom_domain = $2 WHERE id = $1", ct, tenant.TenantId, domain);
        directory.Invalidate();
    }
}

/// <summary>IAM-09 (Could): the organizations the signed-in person belongs to, by the same verified e-mail; each tenant's own rules apply after the switch.</summary>
public sealed class TenantSwitchService(ICurrentUser me, ITenantContext tenant, ITenantDirectoryReader directory, ITenantScopeFactory scopes, IUserDirectory users,
    TenantUrls urls)
{
    public async Task<IReadOnlyList<MyTenantDto>> ListAsync(CancellationToken ct)
    {
        var email = await EmailAsync(ct);
        var result = new List<MyTenantDto>();
        foreach (var t in (await directory.ListActiveAsync(ct)).Take(200))
        {
            var member = t.Id == tenant.TenantId || (email is not null && await IsMemberAsync(t.Id, email, ct));
            if (member) result.Add(new MyTenantDto(t.Slug, t.NameEn, t.NameAr, t.Id == tenant.TenantId, urls.Web(t.Slug)));
        }
        return result.OrderByDescending(x => x.Current).ThenBy(x => x.NameEn).ToList();
    }

    public async Task<SwitchTenantDto> SwitchAsync(SwitchTenantRequest req, CancellationToken ct)
    {
        var target = (await ListAsync(ct)).FirstOrDefault(t => t.Slug == req.Slug) ?? throw new ForbiddenException("tenant_not_member");
        var email = await EmailAsync(ct);
        // The platform (Keycloak) session carries over: the target tenant's sign-in completes without a password and applies only its own roles.
        return new SwitchTenantDto($"{target.Url}/bff/login?returnUrl=%2F" + (email is null ? "" : "&loginHint=" + Uri.EscapeDataString(email)));
    }

    private async Task<string?> EmailAsync(CancellationToken ct) =>
        Guid.TryParse(me.UserId, out var uid) ? (await users.GetAsync(uid, ct))?.Email : null;

    private async Task<bool> IsMemberAsync(Guid tenantId, string email, CancellationToken ct)
    {
        await using var scope = await scopes.CreateAsync(tenantId, "ten.switch", ct);
        var found = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().FindAsync(email, 5, ct);
        return found.Any(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase) && u.Status == "active");
    }
}

/// <summary>Tenant-host end of "Open tenant (read-only)": swaps the one-time link for a session cookie bound to the grant.</summary>
public sealed class OperatorSessionStarter(IConnectionMultiplexer redis, ITenantContext tenant, IOperatorAccessGrant grants, IUnitOfWork uow, IAuditWriter audit,
    CurrentUser user, IOptions<OperatorOidcOptions> oidc)
{
    public async Task<string> StartAsync(HttpContext http, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return "/login?error=operator_access_required";
        var raw = await redis.GetDatabase().StringGetDeleteAsync(OperatorGrantSessions.LinkKey(token));
        if (raw.IsNullOrEmpty) return "/login?error=operator_access_required";
        var link = JsonSerializer.Deserialize<OperatorGrantSessions.Link>(raw.ToString())!;
        if (link.TenantId != tenant.TenantId) return "/login?error=tenant_mismatch";
        var grant = await grants.ActiveGrantAsync(tenant.TenantId, link.OperatorId, link.RequestId, ct);
        if (grant is null) return "/login?error=operator_access_required";
        var handle = (await Sql.ListAsync(await http.RequestServices.GetRequiredService<DbSession>().OpenAsync(ct), null,
            "SELECT operator_handle FROM ten.operator_access_request WHERE id = $1", r => r.GetString(0), ct, link.RequestId)).First();
        var sid = Guid.NewGuid();
        var ttl = grant.EndsAt - DateTimeOffset.UtcNow;
        if (ttl <= TimeSpan.Zero) return "/login?error=operator_access_required";
        await redis.GetDatabase().StringSetAsync(OperatorGrantSessions.SessionKey(sid),
            JsonSerializer.Serialize(new OperatorGrantSessions.Session(link.RequestId, link.OperatorId, link.TenantId, link.TenantSlug, handle)), ttl);
        user.SignIn("operator:" + handle, grant.OperatorName, link.TenantSlug, new Dictionary<string, IReadOnlySet<string>>(), [], ActorType.Operator);
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("operator.access_session_started", "operator_access", link.RequestId.ToString(), after: new { ends_at = grant.EndsAt });
            return Task.CompletedTask;
        }, ct);
        http.Response.Cookies.Append(OperatorGrantSessions.Cookie, sid.ToString(), new CookieOptions
        {
            HttpOnly = true, Secure = oidc.Value.SecureCookies, SameSite = SameSiteMode.Lax, Path = "/", IsEssential = true, Expires = grant.EndsAt,
        });
        return "/";
    }
}

/// <summary>docs/14 <c>ITenantDirectory</c> for the current tenant.</summary>
public sealed class TenantDirectory(DbSession session, ITenantContext tenant) : ITenantDirectory
{
    public async Task<TenantDirectoryEntry> CurrentAsync(CancellationToken ct)
    {
        var t = tenant.Tenant ?? throw new TenantMissingException();
        var conn = await session.OpenAsync(ct);
        var extra = (await Sql.ListAsync(conn, session.Transaction, """
            SELECT p.code, pr.custom_domain FROM ten.tenant_profile pr LEFT JOIN ten.plan p ON p.id = pr.plan_id WHERE pr.tenant_id = $1
            """, r => (r.S(0), r.S(1)), ct, t.Id)).FirstOrDefault();
        return new TenantDirectoryEntry(t.Id, t.Slug, t.NameEn, t.NameAr, t.Region, t.Edition, t.Status, t.TimeZone, t.DefaultLanguage, extra.Item1, extra.Item2);
    }
}
