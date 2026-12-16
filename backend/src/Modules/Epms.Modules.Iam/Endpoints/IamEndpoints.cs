using Epms.Kernel;
using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Iam.Endpoints;

public sealed record PermissionCatalogueDto(IReadOnlyList<CatalogueGroup> Groups, IReadOnlyList<CataloguePermission> Permissions,
    IReadOnlyDictionary<string, string[]> ScopeLabels);

/// <summary>M01 §6. Thin endpoints: bind → handler (which authorizes by permission key) → result.</summary>
internal static class IamEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("iam").RequireUser();

        // ── Me ──
        api.MapGet("/me", async (HttpContext http, MeHandlers h, IWebHostEnvironment env, IOptions<KernelOptions> opt, CancellationToken ct) =>
            Results.Ok(await h.GetAsync(http.Items["epms.csrf"] as string, env.IsDevelopment() && opt.Value.DevAuth, ct))).WithName("GetMe");
        api.MapPatch("/me/preferences", async (UpdatePreferencesRequest body, MeHandlers h, CancellationToken ct) =>
            Results.Ok(await h.UpdatePreferencesAsync(body, ct))).WithName("UpdateMyPreferences");
        api.MapGet("/me/sessions", async (SessionService s, CancellationToken ct) => Results.Ok(await s.ListMineAsync(ct))).WithName("ListMySessions");
        api.MapDelete("/me/sessions/{id:guid}", async (Guid id, SessionService s, CancellationToken ct) =>
        {
            await s.RevokeMineAsync(id, ct);
            return Results.NoContent();
        }).WithName("RevokeMySession");

        var iam = api.MapGroup("/iam");

        // ── Users ──
        iam.MapGet("/users", async (string? q, string? orgUnit, string? status, string? source, Guid? role, string? cursor, int? limit,
            UserHandlers h, CancellationToken ct) => Results.Ok(await h.ListAsync(q, orgUnit, status, source, role, cursor, limit, ct))).WithName("ListUsers").RequireApiScope("directory.read");
        iam.MapGet("/users/stats", async (UserHandlers h, CancellationToken ct) => Results.Ok(await h.StatsAsync(ct))).WithName("GetUserStats");
        iam.MapGet("/users/lookup", async (string? q, MeHandlers h, IUserDirectory d, CancellationToken ct) =>
            Results.Ok(await h.LookupAsync(q, d, ct))).WithName("LookupUsers");
        iam.MapGet("/org-units", async (UserHandlers h, CancellationToken ct) => Results.Ok(await h.UnitsAsync(ct))).WithName("ListUserOrgUnits");
        iam.MapGet("/users/{id:guid}", async (Guid id, HttpContext http, UserHandlers h, CancellationToken ct) =>
        {
            var u = await h.GetAsync(id, ct);
            ETags.Set(http, u.Version);
            return Results.Ok(u);
        }).WithName("GetUser");
        iam.MapGet("/users/{id:guid}/effective-permissions", async (Guid id, UserHandlers h, CancellationToken ct) =>
            Results.Ok(await h.EffectiveAsync(id, ct))).WithName("GetEffectivePermissions");
        iam.MapPost("/users/invitations", async (InviteUserRequest body, UserHandlers h, CancellationToken ct) =>
        {
            var u = await h.InviteAsync(body, ct);
            return Results.Created($"/api/v1/iam/users/{u.Id}", u);
        }).WithName("InviteUser");
        iam.MapPatch("/users/{id:guid}", async (Guid id, UpdateUserRequest body, UserHandlers h, CancellationToken ct) =>
            Results.Ok(await h.UpdateAsync(id, body, ct))).WithName("UpdateUser");
        iam.MapPost("/users/{id:guid}/suspend", async (Guid id, UserHandlers h, CancellationToken ct) => Results.Ok(await h.SuspendAsync(id, ct))).WithName("SuspendUser");
        iam.MapPost("/users/{id:guid}/reactivate", async (Guid id, UserHandlers h, CancellationToken ct) => Results.Ok(await h.ReactivateAsync(id, ct))).WithName("ReactivateUser");
        iam.MapPost("/users/{id:guid}/reset-mfa", async (Guid id, UserHandlers h, CancellationToken ct) =>
        {
            await h.ResetMfaAsync(id, ct);
            return Results.NoContent();
        }).WithName("ResetUserMfa");

        // ── Roles ──
        iam.MapGet("/roles", async (RoleHandlers h, CancellationToken ct) => Results.Ok(await h.ListAsync(ct))).WithName("ListRoles");
        iam.MapGet("/roles/{id:guid}", async (Guid id, HttpContext http, RoleHandlers h, CancellationToken ct) =>
        {
            var r = await h.GetAsync(id, ct);
            ETags.Set(http, r.Version);
            return Results.Ok(r);
        }).WithName("GetRole");
        iam.MapGet("/role-templates", (RoleHandlers h) => Results.Ok(h.Templates())).WithName("ListRoleTemplates");
        iam.MapPost("/roles", async (SaveRoleRequest body, RoleHandlers h, CancellationToken ct) =>
        {
            var r = await h.CreateAsync(body, ct);
            return Results.Created($"/api/v1/iam/roles/{r.Id}", r);
        }).WithName("CreateRole");
        iam.MapPost("/roles/{id:guid}/preview", async (Guid id, Dictionary<string, string> grants, RoleHandlers h, CancellationToken ct) =>
            Results.Ok(await h.PreviewAsync(id, grants, ct))).WithName("PreviewRoleChange");
        iam.MapPut("/roles/{id:guid}", async (Guid id, SaveRoleRequest body, RoleHandlers h, CancellationToken ct) =>
            Results.Ok(await h.UpdateAsync(id, body, ct))).WithName("UpdateRole");
        iam.MapPost("/roles/{id:guid}/reset-to-template", async (Guid id, RoleHandlers h, CancellationToken ct) =>
            Results.Ok(await h.ResetToTemplateAsync(id, ct))).WithName("ResetRoleToTemplate");
        iam.MapDelete("/roles/{id:guid}", async (Guid id, RoleHandlers h, CancellationToken ct) =>
        {
            await h.DeleteAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteRole");

        iam.MapGet("/permissions", (IPermissionCatalogue c, IPermissionService p) =>
        {
            Guard.RequireAny(p, [IamPermissions.ConfigOrg, IamPermissions.RolesManage, IamPermissions.UsersManage]);
            var labels = ((PermissionCatalogue)c).ScopeLabels.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.En, kv.Value.Ar });
            return Results.Ok(new PermissionCatalogueDto(c.Groups, c.Permissions, labels));
        }).WithName("GetPermissionCatalogue");

        // ── Policies ──
        iam.MapGet("/sod-policy", async (PolicyHandlers h, CancellationToken ct) => Results.Ok(await h.GetSodAsync(ct))).WithName("GetSodPolicy");
        iam.MapPut("/sod-policy", async (SaveSodPolicyRequest body, PolicyHandlers h, CancellationToken ct) =>
            Results.Ok(await h.SaveSodAsync(body, ct))).WithName("SaveSodPolicy");
        iam.MapGet("/security-policy", async (HttpContext http, PolicyHandlers h, CancellationToken ct) =>
        {
            var p = await h.GetSecurityAsync(http.Connection.RemoteIpAddress, ct);
            ETags.Set(http, p.Version);
            return Results.Ok(p);
        }).WithName("GetSecurityPolicy");
        iam.MapPut("/security-policy", async (SaveSecurityPolicyRequest body, HttpContext http, PolicyHandlers h, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(http.Request.Headers.IfMatch)) throw new EpmsProblemException(428, "precondition_required");
            var p = await h.SaveSecurityAsync(body, v =>
            {
                try { ETags.RequireMatch(http, v); return true; }
                catch (PreconditionFailedException) { return false; }
            }, http.Connection.RemoteIpAddress, ct);
            ETags.Set(http, p.Version);
            return Results.Ok(p);
        }).WithName("SaveSecurityPolicy");

        // ── Identity providers ──
        iam.MapGet("/idps", async (PolicyHandlers h, CancellationToken ct) => Results.Ok(await h.ListIdpsAsync(ct))).WithName("ListIdps");
        iam.MapPost("/idps", async (SaveIdpRequest body, PolicyHandlers h, CancellationToken ct) =>
        {
            var i = await h.SaveIdpAsync(null, body, ct);
            return Results.Created($"/api/v1/iam/idps/{i.Id}", i);
        }).WithName("CreateIdp");
        iam.MapPut("/idps/{id:guid}", async (Guid id, SaveIdpRequest body, PolicyHandlers h, CancellationToken ct) =>
            Results.Ok(await h.SaveIdpAsync(id, body, ct))).WithName("UpdateIdp");
        iam.MapPost("/idps/{id:guid}/disable", async (Guid id, PolicyHandlers h, SessionService s, CancellationToken ct) =>
            Results.Ok(await h.DisableIdpAsync(id, s, ct))).WithName("DisableIdp");
    }
}
