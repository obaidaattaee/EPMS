using System.Net;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Epms.Modules.Iam.Application;

public sealed record LoginProviderDto(string Alias, string DisplayName, string Kind);
public sealed record LoginOptionsDto(string Slug, string NameEn, string NameAr, string Region, bool SsoConfigured,
    IReadOnlyList<LoginProviderDto> Providers, bool LocalAccounts);

/// <summary>
/// Backend-for-frontend sign-in (M01 §6): OIDC authorization code + PKCE against Keycloak. Tokens never reach the
/// browser; it gets an opaque HttpOnly cookie whose session lives in Valkey.
/// </summary>
public sealed class BffService(OidcClient oidc, IConnectionMultiplexer redis, ITenantContext tenant, IamDbContext db, SessionService sessions,
    IUserProvisioning provisioning, IUnitOfWork uow, IAuditWriter audit, IamCache cache, TemplateData templates, IClock clock,
    ILogger<BffService> log)
{
    /// <summary>A pending sign-in. <c>LoginHint</c> is the e-mail typed on the sign-in page; <c>Reauth</c> marks a retry that
    /// forced the IdP to ask for credentials again (prompt=login).</summary>
    private sealed record LoginState(Guid TenantId, string ReturnUrl, string Verifier, string Nonce, string? LoginHint = null, bool Reauth = false);
    private static string StateKey(string state) => $"bff:login:{state}";

    public async Task<LoginOptionsDto> OptionsAsync(CancellationToken ct)
    {
        var t = tenant.Tenant!;
        var idps = await db.Idps.AsNoTracking().Where(i => i.Status == "active").OrderBy(i => i.CreatedAt)
            .Select(i => new LoginProviderDto(i.KeycloakAlias, i.DisplayName, i.Kind)).ToListAsync(ct);
        var local = await db.SecurityPolicies.AsNoTracking().Select(p => (bool?)p.LocalAccountsEnabled).FirstOrDefaultAsync(ct) ?? true;
        return new LoginOptionsDto(t.Slug, t.NameEn, t.NameAr, t.Region, oidc.Options.Enabled, idps, local);
    }

    public Task<string> BeginAsync(HttpContext http, string? returnUrl, string? idp, string? loginHint, CancellationToken ct, string? uiLang = null) =>
        BeginAsync(http, returnUrl, idp, loginHint, reauth: false, uiLang, ct);

    private async Task<string> BeginAsync(HttpContext http, string? returnUrl, string? idp, string? loginHint, bool reauth, string? uiLang, CancellationToken ct)
    {
        if (!oidc.Options.Enabled) throw new EpmsProblemException(503, "sso_not_configured");
        string? hint = null;
        if (!string.IsNullOrWhiteSpace(idp))
        {
            var active = await db.Idps.AsNoTracking().Where(i => i.Status == "active").Select(i => i.KeycloakAlias).ToListAsync(ct);
            // "sso" picks the tenant's only IdP; an explicit alias must belong to this tenant.
            hint = idp == "sso" ? (active.Count == 1 ? active[0] : null) : active.Contains(idp) ? idp : null;
        }
        var state = OidcClient.RandomToken();
        var nonce = OidcClient.RandomToken();
        var (verifier, challenge) = OidcClient.Pkce();
        await redis.GetDatabase().StringSetAsync(StateKey(state),
            JsonSerializer.Serialize(new LoginState(tenant.TenantId, SafeReturnUrl(returnUrl), verifier, nonce,
                string.IsNullOrWhiteSpace(loginHint) ? null : loginHint.Trim(), reauth)), TimeSpan.FromMinutes(10));
        // The language picked in the app wins over the browser's Accept-Language, so Keycloak continues in the same language.
        var lang = uiLang is "en" or "ar" ? uiLang : RequestLanguage.Of(http);
        return await oidc.AuthorizeUrlAsync(CallbackUri(http), state, nonce, challenge, hint, loginHint, lang, ct, reauth ? "login" : null);
    }

    /// <summary>Completes the login. Returns where to send the browser and, on success, the new session.</summary>
    public async Task<(string Redirect, BffSession? Session)> CallbackAsync(HttpContext http, string? code, string? state, string? error, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(error)) return (Fail("idp_error"), null);
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state)) return (Fail("login_expired"), null);
        var raw = await redis.GetDatabase().StringGetDeleteAsync(StateKey(state));
        if (raw.IsNullOrEmpty) return (Fail("login_expired"), null);
        var st = JsonSerializer.Deserialize<LoginState>(raw.ToString())!;
        if (st.TenantId != tenant.TenantId) return (Fail("tenant_mismatch"), null);

        OidcIdentity id;
        TokenSet tokens;
        try
        {
            tokens = await oidc.ExchangeAsync(code, CallbackUri(http), st.Verifier, ct);
            id = await oidc.ValidateAsync(tokens.IdToken, st.Nonce, ct);
        }
        catch (OidcException e)
        {
            log.LogWarning("OIDC callback failed: {Code} {Detail}", e.Code, e.Message);
            return (Fail(e.Code), null);
        }

        // FS-M01-5: the IdP may silently reuse its own sign-in for someone else (an IdP session that outlived a failed app
        // sign-out). When the person typed an e-mail and the IdP answered for a different account, never open that session:
        // start again and make the IdP ask for credentials (prompt=login). A retry accepts whoever then signs in.
        if (!st.Reauth && st.LoginHint is { } typed && typed.Contains('@') && !string.IsNullOrWhiteSpace(id.Email)
            && !string.Equals(typed, id.Email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            log.LogInformation("IdP answered for another account than the one typed; asking for credentials again");
            return (await BeginAsync(http, st.ReturnUrl, null, typed, reauth: true, null, ct), null);
        }

        var slug = tenant.Tenant!.Slug;
        if (!id.Organizations.Any(o => o.Equals(slug, StringComparison.OrdinalIgnoreCase)))
            return (await RefuseAsync("tenant_mismatch", null, id), null);

        var ip = http.Connection.RemoteIpAddress;
        var policy = await db.SecurityPolicies.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SecurityPolicy();
        var allow = policy.IpAllowlist.Select(n => new CidrBlock(n.BaseAddress, n.PrefixLength)).ToList();
        if (!CidrBlock.Allowed(allow, ip)) return (await RefuseAsync("ip_not_allowed", null, id), null);

        var user = await FindOrProvisionAsync(id, ct);
        if (user is null) return (await RefuseAsync("unknown_user", null, id), null);
        if (user.Status is UserStatus.Suspended or UserStatus.Deactivated) return (await RefuseAsync("account_inactive", user.Id, id), null);
        if (id.IdentityProvider is null && !policy.LocalAccountsEnabled) return (await RefuseAsync("account_inactive", user.Id, id), null);

        await uow.ExecuteAsync(async c =>
        {
            var u = await db.Users.FirstAsync(x => x.Id == user.Id, c);
            if (u.KeycloakSub != id.Subject) u.LinkSubject(id.Subject);
            if (u.Status == UserStatus.Invited)
            {
                u.Activate(clock.UtcNow);
                audit.Record("iam.user.activated", "iam.user", u.Id.ToString(), new { Status = UserStatus.Invited }, new { u.Status });
            }
        }, ct);
        await cache.BumpAsync(ct);

        // Session rotation: a session this browser already had (any user) ends before the new one starts, so a sign-in
        // never inherits or leaves behind an earlier session.
        if (http.Items[BffIdentitySource.SessionItem] is BffSession previous) await sessions.EndAsync(previous.Id, ct);

        var method = id.IdentityProvider is null ? "local" : "sso";
        var (session, _) = await sessions.StartAsync(user.Id, method, id.IdentityProvider, ip, http.Request.Headers.UserAgent.ToString(),
            tokens.IdToken, ct, tokens.RefreshToken);
        return (st.ReturnUrl, session);
    }

    /// <summary>
    /// Ends the app session first (that is what authenticates the browser), then best-effort revokes the refresh token and
    /// builds the IdP end-session URL. A browser whose app session already ended (expired, signed out elsewhere) still has the
    /// IdP session ended (client_id hint), so a sign-out never leaves an IdP session behind that a later sign-in would silently
    /// reuse (FS-M01-5). Without any session cookie (dev identities) there is nothing to end.
    /// </summary>
    public async Task<string?> LogoutAsync(HttpContext http, BffSession? s, CancellationToken ct)
    {
        if (s is not null)
        {
            await sessions.EndAsync(s.Id, ct);
            await oidc.RevokeAsync(s.RefreshToken, ct);
        }
        else if (string.IsNullOrEmpty(http.Request.Cookies[oidc.Options.CookieName])) return null;
        if (!oidc.Options.Enabled) return null;
        try
        {
            return await oidc.EndSessionUrlAsync(s?.IdToken, $"{http.Request.Scheme}://{http.Request.Host}/login?signedOut=1", ct);
        }
        catch (Exception e) when (e is HttpRequestException or OidcException or TaskCanceledException)
        {
            log.LogWarning("IdP end-session URL unavailable at sign-out: {Message}", e.Message);
            return null;
        }
    }

    private async Task<User?> FindOrProvisionAsync(OidcIdentity id, CancellationToken ct)
    {
        var bySub = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.KeycloakSub == id.Subject, ct);
        if (bySub is not null) return bySub;
        if (string.IsNullOrWhiteSpace(id.Email)) return null;
        var email = id.Email.Trim().ToLowerInvariant();
        var byEmail = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == email, ct);
        if (byEmail is not null) return byEmail;

        // Just-in-time provisioning only through an IdP that is active for this tenant (M01 §5.2).
        if (id.IdentityProvider is null) return null;
        var idp = await db.Idps.AsNoTracking().FirstOrDefaultAsync(i => i.KeycloakAlias == id.IdentityProvider && i.Status == "active", ct);
        if (idp is null) return null;
        var mappings = JsonSerializer.Deserialize<List<GroupRoleMapping>>(idp.GroupRoleMappings, JsonOptions) ?? [];
        var roleIds = mappings.Where(m => id.Groups.Any(g => g.TrimStart('/').Equals(m.Group.TrimStart('/'), StringComparison.OrdinalIgnoreCase)))
            .Select(m => m.RoleId).Distinct().ToList();
        var keys = roleIds.Count > 0 ? await db.Roles.Where(r => roleIds.Contains(r.Id)).Select(r => r.Key).ToListAsync(ct) : [templates.JitTemplate];
        var given = string.Join(' ', new[] { id.GivenName, id.FamilyName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var name = !string.IsNullOrWhiteSpace(id.Name) ? id.Name : given.Length > 0 ? given : email;
        var result = await uow.ExecuteAsync(c => provisioning.UpsertAsync(new ProvisionedUser(email, name, null, null, null, null, null, null,
            null, null, EmploymentTypes.Employee, AuthSource.Sso, keys), c), ct);
        return await db.Users.AsNoTracking().FirstAsync(u => u.Id == result.UserId, ct);
    }

    private async Task<string> RefuseAsync(string code, Guid? userId, OidcIdentity id)
    {
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("auth.login_failed", "iam.session", userId?.ToString() ?? "unknown", after: new { reason = code, idp = id.IdentityProvider });
            return Task.CompletedTask;
        });
        return Fail(code);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static string Fail(string code) => $"/login?error={Uri.EscapeDataString(code)}";
    private static string CallbackUri(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}/bff/callback";

    /// <summary>Only same-origin paths ("/x"), never "//host" or "/\host" (open-redirect guard).</summary>
    internal static string SafeReturnUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\')) ? url : "/";
}

/// <summary>Turns the session cookie into an identity claim before tenant resolution (kernel <see cref="IIdentitySource"/>).</summary>
internal sealed class BffIdentitySource(IConnectionMultiplexer redis, IOptions<OidcOptions> options, IClock clock) : IIdentitySource
{
    public const string SessionItem = "epms.session";
    public const string CsrfItem = "epms.csrf";

    public async ValueTask<IdentityResult> ClaimAsync(HttpContext ctx, CancellationToken ct)
    {
        var cookie = ctx.Request.Cookies[options.Value.CookieName];
        if (string.IsNullOrEmpty(cookie) || !Guid.TryParse(cookie, out var id)) return IdentityResult.None;
        var s = await SessionService.ReadAsync(redis, id);
        if (s is null)
        {
            Bff.ClearCookie(ctx, options.Value);
            if (!ctx.Request.Path.StartsWithSegments("/api")) return IdentityResult.None; // /bff/login etc. still work
            var gone = await redis.GetDatabase().StringGetAsync(SessionService.GoneKey(id));
            return IdentityResult.Refuse(401, gone == "signed_in_elsewhere" ? "signed_out_elsewhere"
                : gone is { IsNullOrEmpty: false } g && g.ToString().StartsWith("account_", StringComparison.Ordinal) ? "account_inactive" : "session_expired");
        }
        ctx.Items[SessionItem] = s;
        ctx.Items[CsrfItem] = s.CsrfToken;
        await SessionService.TouchAsync(redis, s, clock.UtcNow);
        return new IdentityResult(new IdentityClaim(new PrincipalRef(PrincipalRefKind.UserId, s.UserId.ToString()), s.TenantSlug,
            s.AuthMethod, s.Id.ToString()));
    }
}

/// <summary>IP allow-list on every tenant request, and CSRF on cookie-authenticated mutations (M01 §5.2).</summary>
internal sealed class IamRequestGuard(ITenantCache cache, IamDbContext db) : IRequestGuard
{
    public const string AllowListKey = "iam:ipallow";
    public const string CsrfHeader = "X-CSRF-Token";

    public async ValueTask<(int Status, string Code)?> CheckAsync(HttpContext ctx, ICurrentUser user, CancellationToken ct)
    {
        var path = ctx.Request.Path;
        if (!path.StartsWithSegments("/api") && !path.StartsWithSegments("/bff")) return null;

        var list = await cache.GetAsync(AllowListKey, ct);
        if (list is null)
        {
            var nets = await db.SecurityPolicies.AsNoTracking().Select(p => p.IpAllowlist).FirstOrDefaultAsync(ct) ?? [];
            list = string.Join(',', nets.Select(n => n.ToString()));
            await cache.SetAsync(AllowListKey, list, TimeSpan.FromSeconds(60), ct);
        }
        if (list.Length > 0)
        {
            var (blocks, _) = CidrBlock.ParseList(list.Split(','));
            if (!CidrBlock.Allowed(blocks, ctx.Connection.RemoteIpAddress)) return (403, "ip_not_allowed");
        }

        if (user.SessionId is not null && path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method)
            && !HttpMethods.IsHead(ctx.Request.Method) && !HttpMethods.IsOptions(ctx.Request.Method))
        {
            var expected = ctx.Items[BffIdentitySource.CsrfItem] as string;
            var sent = ctx.Request.Headers[CsrfHeader].ToString();
            if (expected is null || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(sent), System.Text.Encoding.ASCII.GetBytes(expected)))
                return (403, "csrf_failed");
        }
        return null;
    }
}

internal static class Bff
{
    public static void SetCookie(HttpContext ctx, OidcOptions o, BffSession s) => ctx.Response.Cookies.Append(o.CookieName, s.Id.ToString(), new CookieOptions
    {
        HttpOnly = true, Secure = o.SecureCookies, SameSite = SameSiteMode.Lax, Path = "/", IsEssential = true,
    });

    public static void ClearCookie(HttpContext ctx, OidcOptions o) =>
        ctx.Response.Cookies.Delete(o.CookieName, new CookieOptions { HttpOnly = true, Secure = o.SecureCookies, SameSite = SameSiteMode.Lax, Path = "/" });
}
