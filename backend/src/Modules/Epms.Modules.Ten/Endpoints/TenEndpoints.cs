using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Ten.Application;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Epms.Modules.Ten.Endpoints;

public sealed record OperatorMeDto(Guid Id, string Name, string Email, IReadOnlyList<string> Permissions, string? CsrfToken);
public sealed record RegionDto(string Key, string NameEn, string NameAr, string CityEn, string CityAr, string NoteEn, string NoteAr);

internal static class TenEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        MapOperatorBff(app);
        MapOperator(app);
        MapTenant(app);
    }

    // ── Operator plane: /api/v1/operator/* (tenantless; operator realm session + MFA; platform keys) ─────────────────────────────
    private static void MapOperator(IEndpointRouteBuilder app)
    {
        var op = app.MapGroup("/api/v1/operator").WithTags("operator").WithMetadata(new TenantlessAttribute()).AddEndpointFilter<OperatorAuthFilter>();

        op.MapGet("/me", (OperatorContext c) =>
        {
            var o = c.Required;
            return Results.Ok(new OperatorMeDto(o.Id, o.Name, o.Email, o.Permissions.Order(StringComparer.Ordinal).ToList(), o.CsrfToken));
        }).WithName("GetOperatorMe");
        op.MapGet("/regions", (IOptions<TenOptions> o) => Results.Ok(Regions.Known.Where(r => o.Value.Regions.Contains(r.Key))
            .Select(r => new RegionDto(r.Key, r.NameEn, r.NameAr, r.CityEn, r.CityAr, r.NoteEn, r.NoteAr)))).WithName("ListOperatorRegions");

        var view = PlatformPermissions.TenantsView;
        var manage = PlatformPermissions.TenantsManage;
        op.MapGet("/stats", async (TenantQueries q, CancellationToken ct) => Results.Ok(await q.StatsAsync(ct)))
            .RequireOperatorPermission(view).WithName("GetPlatformStats");
        op.MapGet("/tenants", async (string? q, string? region, string? edition, string? status, string? cursor, int? limit, string? format,
            TenantQueries s, CancellationToken ct) => format == "csv"
                ? Results.File(System.Text.Encoding.UTF8.GetBytes(await s.UsageCsvAsync(ct)), "text/csv; charset=utf-8", "tenant-usage.csv")
                : Results.Ok(await s.ListAsync(q, region, edition, status, cursor, limit, ct)))
            .RequireOperatorPermission(view).WithName("ListTenants");
        op.MapPost("/tenants", async (CreateTenantRequest body, TenantCommands c, CancellationToken ct) =>
        {
            var p = await c.CreateAsync(body, ct);
            return Results.Accepted($"/api/v1/operator/tenants/{p.TenantId}/provisioning", p);
        }).RequireOperatorPermission(manage).WithName("CreateTenant");
        op.MapGet("/tenants/{id:guid}", async (Guid id, TenantQueries q, CancellationToken ct) => Results.Ok(await q.DetailAsync(id, ct)))
            .RequireOperatorPermission(view).WithName("GetTenant");
        op.MapGet("/tenants/{id:guid}/provisioning", async (Guid id, TenantQueries q, CancellationToken ct) => Results.Ok(await q.ProvisioningAsync(id, ct)))
            .RequireOperatorPermission(view).WithName("GetTenantProvisioning");
        op.MapPost("/tenants/{id:guid}/provisioning/retry", async (Guid id, TenantCommands c, TenantQueries q, CancellationToken ct) =>
        {
            await c.RetryProvisioningAsync(id, ct);
            return Results.Accepted(null, await q.ProvisioningAsync(id, ct));
        }).RequireOperatorPermission(manage).WithName("RetryTenantProvisioning");
        op.MapGet("/subdomains/{name}/availability", async (string name, TenantQueries q, CancellationToken ct) => Results.Ok(await q.AvailabilityAsync(name, ct)))
            .RequireOperatorPermission(view).WithName("CheckSubdomain");
        op.MapPatch("/tenants/{id:guid}/plan", async (Guid id, ChangePlanRequest body, TenantCommands c, CancellationToken ct) => Results.Ok(await c.ChangePlanAsync(id, body, ct)))
            .RequireOperatorPermission(manage).WithName("ChangeTenantPlan");
        op.MapPut("/tenants/{id:guid}/features/{key}", async (Guid id, string key, FeatureOverrideRequest body, TenantCommands c, CancellationToken ct) =>
            Results.Ok(await c.SetFeatureAsync(id, key, body, ct))).RequireOperatorPermission(manage).WithName("SetTenantFeature");
        op.MapPost("/tenants/{id:guid}/suspend", async (Guid id, ReasonRequest body, TenantCommands c, CancellationToken ct) => Results.Ok(await c.SuspendAsync(id, body, ct)))
            .RequireOperatorPermission(manage).WithName("SuspendTenant");
        op.MapPost("/tenants/{id:guid}/reactivate", async (Guid id, ReasonRequest body, TenantCommands c, CancellationToken ct) => Results.Ok(await c.ReactivateAsync(id, body, ct)))
            .RequireOperatorPermission(manage).WithName("ReactivateTenant");
        op.MapPost("/tenants/{id:guid}/terminate", async (Guid id, TerminateRequest body, TerminationService s, CancellationToken ct) =>
            Results.Accepted(null, await s.StartAsync(id, body, ct))).RequireOperatorPermission(manage).WithName("TerminateTenant");
        op.MapPost("/tenants/{id:guid}/termination/purge", async (Guid id, TerminationService s, CancellationToken ct) =>
            Results.Accepted(null, await s.PurgeNowAsync(id, ct))).RequireOperatorPermission(manage).WithName("PurgeTenantNow");
        op.MapGet("/tenants/{id:guid}/termination/{what}", async (Guid id, string what, TerminationService s, CancellationToken ct) =>
        {
            if (what is not ("export" or "certificate")) throw new NotFoundException();
            var (bytes, name, type) = await s.DownloadAsync(id, what, ct);
            return Results.File(bytes, type, name);
        }).RequireOperatorPermission(manage).WithName("DownloadTermination");
        op.MapPost("/tenants/{id:guid}/region-migration", async (Guid id, RegionMigrationRequest body, TenantCommands c, CancellationToken ct) =>
            Results.Ok(await c.RequestRegionMigrationAsync(id, body, ct))).RequireOperatorPermission(manage).WithName("RequestRegionMigration");
        op.MapPost("/region-migrations/{id:guid}/approve", async (Guid id, TenantCommands c, CancellationToken ct) =>
            Results.Ok(await c.ApproveRegionMigrationAsync(id, ct))).RequireOperatorPermission(manage).WithName("ApproveRegionMigration");

        op.MapGet("/plans", async (bool? includeInactive, PlanService s, CancellationToken ct) => Results.Ok(await s.ListAsync(includeInactive ?? false, ct)))
            .RequireOperatorPermission(view).WithName("ListPlans");
        op.MapPost("/plans", async (PlanInput body, PlanService s, CancellationToken ct) => Results.Ok(await s.CreateAsync(body, ct)))
            .RequireOperatorPermission(PlatformPermissions.PlansManage).WithName("CreatePlan");
        op.MapPut("/plans/{id:guid}", async (Guid id, PlanInput body, PlanService s, CancellationToken ct) => Results.Ok(await s.UpdateAsync(id, body, ct)))
            .RequireOperatorPermission(PlatformPermissions.PlansManage).WithName("UpdatePlan");

        op.MapGet("/access-requests", async (OperatorAccessService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct)))
            .RequireOperatorPermission(PlatformPermissions.AccessRequest).WithName("ListOperatorAccessRequests");
        op.MapPost("/access-requests", async (CreateAccessRequest body, OperatorAccessService s, CancellationToken ct) => Results.Ok(await s.CreateAsync(body, ct)))
            .RequireOperatorPermission(PlatformPermissions.AccessRequest).WithName("CreateOperatorAccessRequest");
        op.MapPost("/access-requests/{id:guid}/session", async (Guid id, OperatorAccessService s, CancellationToken ct) => Results.Ok(await s.SessionLinkAsync(id, ct)))
            .RequireOperatorPermission(PlatformPermissions.AccessRequest).WithName("OpenOperatorSession");

        op.MapGet("/health", async (HealthService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct)))
            .RequireOperatorPermission(PlatformPermissions.HealthView).WithName("GetPlatformHealth");
        op.MapPost("/health/incidents", async (CreateIncidentRequest body, HealthService s, CancellationToken ct) => Results.Ok(await s.AddIncidentAsync(body, ct)))
            .RequireOperatorPermission(PlatformPermissions.HealthView).RequireOperatorPermission(manage).WithName("AddIncident");
    }

    // ── Operator sign-in (separate realm, MFA, own cookie) ────────────────────────────────────────────────────────────────
    private sealed record LoginState(string Verifier, string Nonce, string ReturnUrl);

    private static void MapOperatorBff(IEndpointRouteBuilder app)
    {
        var bff = app.MapGroup("/operator-bff").WithTags("operator").ExcludeFromDescription().WithMetadata(new TenantlessAttribute());

        bff.MapGet("/login", async (string? returnUrl, string? lang, HttpContext http, OperatorOidcClient oidc, IConnectionMultiplexer redis,
            IOptions<TenOptions> ten, CancellationToken ct) =>
        {
            if (!ten.Value.OperatorConsoleEnabled) throw new NotFoundException();
            if (!oidc.Options.Enabled) throw new EpmsProblemException(503, "sso_not_configured");
            var state = OperatorOidcClient.RandomToken();
            var nonce = OperatorOidcClient.RandomToken();
            var (verifier, challenge) = OperatorOidcClient.Pkce();
            await redis.GetDatabase().StringSetAsync($"op:login:{state}", JsonSerializer.Serialize(new LoginState(verifier, nonce, SafeReturnUrl(returnUrl))),
                TimeSpan.FromMinutes(10));
            return Results.Redirect(await oidc.AuthorizeUrlAsync(Callback(http), state, nonce, challenge, lang is "en" or "ar" ? lang : RequestLanguage.Of(http), ct));
        }).WithName("OperatorLogin");

        bff.MapGet("/callback", async (string? code, string? state, string? error, HttpContext http, OperatorOidcClient oidc, IConnectionMultiplexer redis,
            OperatorDirectory directory, OperatorSessions sessions, OperatorAudit audit, CancellationToken ct) =>
        {
            if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state)) return Results.Redirect("/login?error=login_expired");
            var raw = await redis.GetDatabase().StringGetDeleteAsync($"op:login:{state}");
            if (raw.IsNullOrEmpty) return Results.Redirect("/login?error=login_expired");
            var st = JsonSerializer.Deserialize<LoginState>(raw.ToString())!;
            OperatorTokenIdentity id;
            string idToken;
            try
            {
                (idToken, _) = await oidc.ExchangeAsync(code, Callback(http), st.Verifier, ct);
                id = await oidc.ValidateAsync(idToken, st.Nonce, ct);
            }
            catch (OperatorOidcException e) { return Results.Redirect($"/login?error={e.Code}"); }
            var op = await directory.FindForLoginAsync(id.Subject, id.Email, ct);
            if (op is null)
            {
                await audit.PlatformAsync(null, "operator.login_failed", "operator", id.Subject, null, null, new { reason = "unknown_operator" }, ct);
                return Results.Redirect("/login?error=unknown_user");
            }
            if (!id.Mfa)
            {
                await audit.PlatformAsync(op, "operator.login_failed", "operator", op.Id.ToString(), null, null, new { reason = "mfa_required" }, ct);
                return Results.Redirect("/login?error=mfa_required");
            }
            var session = await sessions.StartAsync(op.Id, true, idToken);
            await audit.PlatformAsync(op, "operator.signed_in", "operator", op.Id.ToString(), null, null, new { mfa = true }, ct);
            http.Response.Cookies.Append(oidc.Options.CookieName, session.Id.ToString(), new CookieOptions
            {
                HttpOnly = true, Secure = oidc.Options.SecureCookies, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true,
            });
            return Results.LocalRedirect(SafeReturnUrl(st.ReturnUrl));
        }).WithName("OperatorCallback");

        bff.MapPost("/logout", async (HttpContext http, OperatorOidcClient oidc, OperatorSessions sessions) =>
        {
            if (Guid.TryParse(http.Request.Cookies[oidc.Options.CookieName], out var sid)) await sessions.EndAsync(sid);
            http.Response.Cookies.Delete(oidc.Options.CookieName, new CookieOptions { HttpOnly = true, Secure = oidc.Options.SecureCookies, SameSite = SameSiteMode.Strict, Path = "/" });
            return Results.Ok(new { logoutUrl = "/login?signedOut=1" });
        }).WithName("OperatorLogout");
    }

    private static string Callback(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}/operator-bff/callback";

    /// <summary>Operator console pages a sign-in may return to (anything else lands on "/").</summary>
    internal static readonly string[] ConsolePaths = ["/tenants", "/plans", "/access", "/health"];

    internal static string SafeReturnUrl(string? url) => LocalUrl.Safe(url, ConsolePaths);

    // ── Tenant plane ───────────────────────────────────────────────────────────────────────────────────────────────────
    private static void MapTenant(IEndpointRouteBuilder app)
    {
        var t = app.MapGroup("/api/v1/tenant").WithTags("ten").RequireUser();
        t.MapGet("/subscription", async (SubscriptionService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("GetSubscription");
        t.MapGet("/quota-status", async (SubscriptionService s, CancellationToken ct) => Results.Ok(await s.StatusAsync(ct))).WithName("GetQuotaStatus");
        t.MapGet("/onboarding", async (OnboardingService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("GetOnboarding");
        t.MapPut("/onboarding/{step}", async (string step, OnboardingUpdate body, OnboardingService s, CancellationToken ct) => Results.Ok(await s.UpdateAsync(step, body, ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("UpdateOnboardingStep");
        t.MapGet("/operator-access", async (TenantAccessService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct)))
            .RequirePermission(TenPermissions.OperatorAccessApprove).WithName("ListOperatorAccess");
        t.MapPost("/operator-access/{id:guid}/approve", async (Guid id, TenantAccessService s, CancellationToken ct) => Results.Ok(await s.ApproveAsync(id, ct)))
            .RequirePermission(TenPermissions.OperatorAccessApprove).WithName("ApproveOperatorAccess");
        t.MapPost("/operator-access/{id:guid}/deny", async (Guid id, TenantAccessService s, CancellationToken ct) => Results.Ok(await s.DenyAsync(id, ct)))
            .RequirePermission(TenPermissions.OperatorAccessApprove).WithName("DenyOperatorAccess");
        t.MapPost("/operator-access/{id:guid}/revoke", async (Guid id, TenantAccessService s, CancellationToken ct) => Results.Ok(await s.RevokeAsync(id, ct)))
            .RequirePermission(TenPermissions.OperatorAccessApprove).WithName("RevokeOperatorAccess");
        t.MapGet("/domains", async (DomainService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("GetDomains");
        t.MapPut("/custom-domain", async (CustomDomainRequest body, DomainService s, CancellationToken ct) => Results.Ok(await s.SetAsync(body, ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("SetCustomDomain");
        t.MapPost("/custom-domain/verify", async (DomainService s, CancellationToken ct) => Results.Ok(await s.VerifyAsync(ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("VerifyCustomDomain");
        t.MapDelete("/custom-domain", async (DomainService s, CancellationToken ct) => Results.Ok(await s.RemoveAsync(ct)))
            .RequirePermission(TenPermissions.ConfigOrg).WithName("RemoveCustomDomain");

        var me = app.MapGroup("/api/v1/me").WithTags("ten").RequireUser();
        me.MapGet("/tenants", async (TenantSwitchService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListMyTenants");
        me.MapPost("/switch-tenant", async (SwitchTenantRequest body, TenantSwitchService s, CancellationToken ct) => Results.Ok(await s.SwitchAsync(body, ct)))
            .WithName("SwitchTenant");

        app.MapGet("/bff/operator-session", async (string? token, HttpContext http, OperatorSessionStarter s, CancellationToken ct) =>
            Results.Redirect(await s.StartAsync(http, token, ct))).WithTags("bff").ExcludeFromDescription().WithName("OperatorTenantSession");
    }
}
