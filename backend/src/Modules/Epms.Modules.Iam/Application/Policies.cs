using System.Net;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

public sealed record SodPolicyDto(bool BlockSelfApproval, string? ChangedBy, DateTimeOffset? ChangedAt, string? Reason, bool CanEdit, long Version);
public sealed record SaveSodPolicyRequest(bool BlockSelfApproval, string? Reason, bool Confirm = false);

public sealed record SecurityPolicyDto(int PwMinLength, int PwHistory, int LockoutAttempts, int LockoutMinutes, bool MfaRequiredLocal,
    bool MfaRequiredExternal, bool BlockReusedPasswords, bool NotifyNewDevice, bool LocalAccountsEnabled, int SessionTimeoutMin,
    int MaxConcurrentSessions, IReadOnlyList<string> IpAllowlist, long Version, string? CallerIp, bool CallerIpAllowed);
public sealed record SaveSecurityPolicyRequest(int PwMinLength, int LockoutAttempts, bool MfaRequiredLocal, bool MfaRequiredExternal,
    bool BlockReusedPasswords, bool NotifyNewDevice, int SessionTimeoutMin, int MaxConcurrentSessions, string? IpAllowlist,
    bool LocalAccountsEnabled = true);

public sealed record IdpDto(Guid Id, string Kind, string DisplayName, string KeycloakAlias, string Status, bool WithScim, string? MetadataUrl,
    DateTimeOffset? CertExpiresAt, int Users, IReadOnlyList<GroupRoleMapping> GroupRoleMappings, long Version);
public sealed record GroupRoleMapping(string Group, Guid RoleId);
public sealed record SaveIdpRequest(string Kind, string DisplayName, string? MetadataUrl, string? MetadataXml, string? DiscoveryUrl,
    string? ClientId, string? ClientSecret, bool WithScim, IReadOnlyList<GroupRoleMapping>? GroupRoleMappings, string? KeycloakAlias = null);

/// <summary>SoD policy, security policy and identity providers (M01 §6, §7.3, §7.4).</summary>
public sealed class PolicyHandlers(
    IamDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, ICurrentUser me, IClock clock,
    IIdentityAdmin idpAdmin, ITenantCache tenantCache)
{
    internal static readonly string[] SecurityKeys = [IamPermissions.ConfigOrg, IamPermissions.SecurityManage];

    public async Task<SodPolicyDto> GetSodAsync(CancellationToken ct)
    {
        Guard.RequireAny(permissions, [IamPermissions.SodPolicyManage, IamPermissions.RolesManage, IamPermissions.ConfigOrg]);
        var p = await db.SodPolicies.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SodPolicy();
        return new SodPolicyDto(p.BlockSelfApproval, p.ChangedBy, p.ChangedAt, p.Reason, permissions.Has(IamPermissions.SodPolicyManage), p.Version);
    }

    public async Task<SodPolicyDto> SaveSodAsync(SaveSodPolicyRequest req, CancellationToken ct)
    {
        permissions.Require(IamPermissions.SodPolicyManage);
        if (!req.BlockSelfApproval && (string.IsNullOrWhiteSpace(req.Reason) || !req.Confirm))
            throw new EpmsProblemException(400, "reason_required");
        await uow.ExecuteAsync(async c =>
        {
            var p = await db.SodPolicies.FirstOrDefaultAsync(c);
            if (p is null) { p = new SodPolicy(); db.SodPolicies.Add(p); }
            if (p.BlockSelfApproval == req.BlockSelfApproval) return;
            var before = new { p.BlockSelfApproval };
            (p.BlockSelfApproval, p.ChangedBy, p.ChangedAt, p.Reason) = (req.BlockSelfApproval, me.UserId, clock.UtcNow, req.Reason?.Trim());
            p.Version++;
            audit.Record("iam.sod_policy.changed", "iam.sod_policy", "sod", before, new { p.BlockSelfApproval, p.Reason });
            outbox.Publish(new SecurityPolicyChanged("sod", ["blockSelfApproval"]));
        }, ct);
        return await GetSodAsync(ct);
    }

    public async Task<SecurityPolicyDto> GetSecurityAsync(IPAddress? caller, CancellationToken ct)
    {
        Guard.RequireAny(permissions, SecurityKeys);
        var p = await db.SecurityPolicies.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SecurityPolicy();
        return ToDto(p, caller);
    }

    public async Task<SecurityPolicyDto> SaveSecurityAsync(SaveSecurityPolicyRequest req, Func<long, bool> ifMatch, IPAddress? caller, CancellationToken ct)
    {
        Guard.RequireAny(permissions, SecurityKeys);
        var errors = new Dictionary<string, string[]>();
        // Field-level errors (FS-M01-3): the value is the allowed range, which the UI shows under the field.
        if (req.PwMinLength is < 8 or > 64) errors["pwMinLength"] = ["range:8:64"];
        if (req.LockoutAttempts is < 3 or > 20) errors["lockoutAttempts"] = ["range:3:20"];
        if (!SecurityPolicy.TimeoutChoices.Contains(req.SessionTimeoutMin)) errors["sessionTimeoutMin"] = ["choice:15,30,60,120"];
        if (req.MaxConcurrentSessions is < 1 or > 10) errors["maxConcurrentSessions"] = ["range:1:10"];
        var (blocks, bad) = CidrBlock.ParseList((req.IpAllowlist ?? "").Split('\n'));
        if (bad.Count > 0) errors["ipAllowlist"] = bad.Select(n => $"line {n}").ToArray();
        if (bad.Count > 0) throw new EpmsProblemException(400, "invalid_cidr", errors);
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (blocks.Count > 0 && !CidrBlock.Allowed(blocks, caller)) throw new EpmsProblemException(422, "ip_lockout");

        SecurityPolicy saved = null!;
        await uow.ExecuteAsync(async c =>
        {
            var p = await db.SecurityPolicies.FirstOrDefaultAsync(c);
            if (p is null) { p = new SecurityPolicy(); db.SecurityPolicies.Add(p); }
            if (!ifMatch(p.Version)) throw new PreconditionFailedException();
            var before = ToDto(p, null);
            (p.PwMinLength, p.LockoutAttempts, p.MfaRequiredLocal, p.MfaRequiredExternal, p.BlockReusedPasswords, p.NotifyNewDevice,
                p.SessionTimeoutMin, p.MaxConcurrentSessions, p.LocalAccountsEnabled) =
                (req.PwMinLength, req.LockoutAttempts, req.MfaRequiredLocal, req.MfaRequiredExternal, req.BlockReusedPasswords, req.NotifyNewDevice,
                    req.SessionTimeoutMin, req.MaxConcurrentSessions, req.LocalAccountsEnabled);
            p.IpAllowlist = blocks.Select(b => new IPNetwork(b.Network, b.PrefixLength)).ToList();
            (p.UpdatedBy, p.UpdatedAt) = (me.UserId, clock.UtcNow);
            p.Version++;
            var after = ToDto(p, null);
            var fields = Changed(before, after);
            if (fields.Count == 0) return;
            audit.Record("iam.security_policy.changed", "iam.security_policy", "security", before with { CallerIp = null }, after with { CallerIp = null });
            outbox.Publish(new SecurityPolicyChanged("security", fields));
            // Turning on MFA for local accounts asks this tenant's local users to enrol TOTP (SSO users keep their IdP's MFA).
            var enrol = fields.Contains("mfaRequiredLocal") && p.MfaRequiredLocal
                ? await db.Users.Where(u => u.AuthSource == AuthSource.Local && u.Status != UserStatus.Deactivated).Select(u => u.Email).ToListAsync(c)
                : [];
            // Inside the transaction: if Keycloak refuses, nothing is saved and the two never disagree.
            await idpAdmin.ApplySecurityPolicyAsync(p, enrol, c);
            saved = p;
        }, ct);
        if (saved is not null) await tenantCache.RemoveAsync(IamRequestGuard.AllowListKey, ct);
        return await GetSecurityAsync(caller, ct);
    }

    public async Task<IReadOnlyList<IdpDto>> ListIdpsAsync(CancellationToken ct)
    {
        Guard.RequireAny(permissions, SecurityKeys);
        var rows = await db.Idps.AsNoTracking().OrderBy(i => i.CreatedAt).ToListAsync(ct);
        var users = await db.Sessions.AsNoTracking().Where(s => s.IdpAlias != null).GroupBy(s => s.IdpAlias!)
            .Select(g => new { g.Key, N = g.Select(s => s.UserId).Distinct().Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        return rows.Select(i => ToDto(i, users.GetValueOrDefault(i.KeycloakAlias))).ToList();
    }

    public async Task<IdpDto> SaveIdpAsync(Guid? id, SaveIdpRequest req, CancellationToken ct)
    {
        Guard.RequireAny(permissions, SecurityKeys);
        var errors = new Dictionary<string, string[]>();
        if (req.Kind is not ("saml" or "oidc")) errors["kind"] = ["saml or oidc"];
        if (string.IsNullOrWhiteSpace(req.DisplayName)) errors["displayName"] = ["required"];
        if (req.Kind == "saml" && id is null && string.IsNullOrWhiteSpace(req.MetadataUrl) && string.IsNullOrWhiteSpace(req.MetadataXml)) errors["metadataUrl"] = ["required"];
        if (req.Kind == "oidc" && id is null && (string.IsNullOrWhiteSpace(req.DiscoveryUrl) || string.IsNullOrWhiteSpace(req.ClientId))) errors["discoveryUrl"] = ["required"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        IdpConnection row = null!;
        await uow.ExecuteAsync(async c =>
        {
            row = id is { } existing ? await db.Idps.FirstOrDefaultAsync(i => i.Id == existing, c) ?? throw new NotFoundException() : new IdpConnection
            {
                Id = Guid.CreateVersion7(), CreatedAt = clock.UtcNow,
                KeycloakAlias = req.KeycloakAlias ?? $"{req.Kind}-{Guid.NewGuid().ToString("N")[..8]}",
            };
            var before = id is null ? null : new { row.DisplayName, row.Status, row.GroupRoleMappings };
            (row.Kind, row.DisplayName, row.WithScim, row.UpdatedAt) = (req.Kind, req.DisplayName.Trim(), req.WithScim, clock.UtcNow);
            row.MetadataUrl = req.MetadataUrl ?? req.DiscoveryUrl ?? row.MetadataUrl;
            if (req.GroupRoleMappings is not null) row.GroupRoleMappings = JsonSerializer.Serialize(req.GroupRoleMappings);
            if (id is null) db.Idps.Add(row); else row.Version++;
            // Secrets go to Keycloak (backed by the vault) and are never stored or returned here (SDC-17).
            audit.Record(id is null ? "iam.idp.created" : "iam.idp.updated", "iam.idp", row.Id.ToString(), before,
                new { row.Kind, row.DisplayName, row.KeycloakAlias, row.Status, row.GroupRoleMappings });
            outbox.Publish(new SecurityPolicyChanged("idp", [row.KeycloakAlias]));
            await idpAdmin.UpsertIdentityProviderAsync(row, req, c);
        }, ct);
        return ToDto(row, 0);
    }

    public async Task<IdpDto> DisableIdpAsync(Guid id, SessionService sessions, CancellationToken ct)
    {
        Guard.RequireAny(permissions, SecurityKeys);
        IdpConnection row = null!;
        await uow.ExecuteAsync(async c =>
        {
            row = await db.Idps.FirstOrDefaultAsync(i => i.Id == id, c) ?? throw new NotFoundException();
            if (row.Status == "disabled") return;
            (row.Status, row.UpdatedAt) = ("disabled", clock.UtcNow);
            row.Version++;
            audit.Record("iam.idp.disabled", "iam.idp", row.Id.ToString(), new { Status = "active" }, new { row.Status });
            outbox.Publish(new SecurityPolicyChanged("idp", [row.KeycloakAlias]));
            await idpAdmin.SetIdentityProviderEnabledAsync(row.KeycloakAlias, false, c);
        }, ct);
        var live = await db.Sessions.Where(s => s.IdpAlias == row.KeycloakAlias && s.RevokedAt == null).Select(s => s.Id).ToListAsync(ct);
        if (live.Count > 0) await sessions.RevokeAsync(live, "idp_disabled", ct);
        return ToDto(row, 0);
    }

    private static IdpDto ToDto(IdpConnection i, int users) => new(i.Id, i.Kind, i.DisplayName, i.KeycloakAlias, i.Status, i.WithScim,
        i.MetadataUrl, i.CertExpiresAt, users, JsonSerializer.Deserialize<List<GroupRoleMapping>>(i.GroupRoleMappings) ?? [], i.Version);

    private static SecurityPolicyDto ToDto(SecurityPolicy p, IPAddress? caller)
    {
        var list = p.IpAllowlist.Select(n => n.ToString()).ToList();
        var blocks = list.Select(s => { CidrBlock.TryParse(s, out var b); return b!; }).ToList();
        return new SecurityPolicyDto(p.PwMinLength, p.PwHistory, p.LockoutAttempts, p.LockoutMinutes, p.MfaRequiredLocal, p.MfaRequiredExternal,
            p.BlockReusedPasswords, p.NotifyNewDevice, p.LocalAccountsEnabled, p.SessionTimeoutMin, p.MaxConcurrentSessions, list, p.Version,
            caller?.ToString(), CidrBlock.Allowed(blocks, caller));
    }

    private static List<string> Changed(SecurityPolicyDto a, SecurityPolicyDto b)
    {
        var f = new List<string>();
        if (a.PwMinLength != b.PwMinLength) f.Add("pwMinLength");
        if (a.LockoutAttempts != b.LockoutAttempts) f.Add("lockoutAttempts");
        if (a.MfaRequiredLocal != b.MfaRequiredLocal) f.Add("mfaRequiredLocal");
        if (a.MfaRequiredExternal != b.MfaRequiredExternal) f.Add("mfaRequiredExternal");
        if (a.BlockReusedPasswords != b.BlockReusedPasswords) f.Add("blockReusedPasswords");
        if (a.NotifyNewDevice != b.NotifyNewDevice) f.Add("notifyNewDevice");
        if (a.LocalAccountsEnabled != b.LocalAccountsEnabled) f.Add("localAccountsEnabled");
        if (a.SessionTimeoutMin != b.SessionTimeoutMin) f.Add("sessionTimeoutMin");
        if (a.MaxConcurrentSessions != b.MaxConcurrentSessions) f.Add("maxConcurrentSessions");
        if (!a.IpAllowlist.SequenceEqual(b.IpAllowlist)) f.Add("ipAllowlist");
        return f;
    }
}

/// <summary>
/// Pushes identity configuration to Keycloak (realm/Organization settings, identity providers). The Keycloak
/// implementation lives in Infrastructure; the no-op is used when Keycloak isn't configured (tests, dev headers).
/// </summary>
public interface IIdentityAdmin
{
    /// <summary>Realm password and lockout settings; <paramref name="enrolTotp"/> are local users who must set up TOTP at next sign-in.</summary>
    Task ApplySecurityPolicyAsync(SecurityPolicy policy, IReadOnlyList<string> enrolTotp, CancellationToken ct);
    Task UpsertIdentityProviderAsync(IdpConnection idp, SaveIdpRequest request, CancellationToken ct);
    Task SetIdentityProviderEnabledAsync(string alias, bool enabled, CancellationToken ct);
    /// <summary>Creates (or extends to this tenant) the local account of an invited user and e-mails the set-up link:
    /// set a password meeting the policy, verify the e-mail and, when the policy asks, enrol TOTP (M01-US-05, IAM-02).</summary>
    Task InviteAsync(InviteIdentity invite, CancellationToken ct);
    /// <summary>Removes the account's OTP credentials, asks for TOTP enrolment at the next sign-in and ends its sessions —
    /// only when the account belongs to this tenant alone. One realm serves every tenant, so a tenant admin must never be able
    /// to strip the second factor of an account another organization also uses (that would let a password holder re-enrol).</summary>
    Task<MfaResetResult> ResetMfaAsync(string email, CancellationToken ct);
}

public enum MfaResetResult
{
    /// <summary>OTP removed, enrolment required, sessions ended.</summary>
    Reset,
    /// <summary>No local account yet (the invitation wasn't accepted): nothing to reset.</summary>
    NoAccount,
    /// <summary>The account is also used by another organization (or none): refused, the platform operator handles it.</summary>
    SharedAccount,
}

/// <summary>What the identity provider needs to set up an invited local user.</summary>
public sealed record InviteIdentity(string Email, string FirstName, string LastName, string Locale, bool RequireTotp);

internal sealed class NoopIdentityAdmin : IIdentityAdmin
{
    public Task ApplySecurityPolicyAsync(SecurityPolicy policy, IReadOnlyList<string> enrolTotp, CancellationToken ct) => Task.CompletedTask;
    public Task UpsertIdentityProviderAsync(IdpConnection idp, SaveIdpRequest request, CancellationToken ct) => Task.CompletedTask;
    public Task SetIdentityProviderEnabledAsync(string alias, bool enabled, CancellationToken ct) => Task.CompletedTask;
    public Task InviteAsync(InviteIdentity invite, CancellationToken ct) => Task.CompletedTask;
    public Task<MfaResetResult> ResetMfaAsync(string email, CancellationToken ct) => Task.FromResult(MfaResetResult.NoAccount);
}
