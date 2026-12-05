using Epms.Kernel.Security;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Iam.Endpoints;

/// <summary>/bff/* : sign-in launcher, OIDC callback, logout, and the public login-page options.</summary>
internal static class BffEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var bff = app.MapGroup("/bff").WithTags("bff").ExcludeFromDescription();

        bff.MapGet("/login-options", async (BffService s, CancellationToken ct) => Results.Ok(await s.OptionsAsync(ct))).WithName("GetLoginOptions");

        bff.MapGet("/login", async (string? returnUrl, string? idp, string? loginHint, string? lang, HttpContext http, BffService s, CancellationToken ct) =>
            Results.Redirect(await s.BeginAsync(http, returnUrl, idp, loginHint, ct, lang))).WithName("BffLogin");

        bff.MapGet("/callback", async (string? code, string? state, string? error, HttpContext http, BffService s, IOptions<OidcOptions> o, CancellationToken ct) =>
        {
            var (redirect, session) = await s.CallbackAsync(http, code, state, error, ct);
            if (session is not null) Bff.SetCookie(http, o.Value, session);
            return Results.Redirect(redirect);
        }).WithName("BffCallback");

        bff.MapPost("/logout", async (HttpContext http, BffService s, IOptions<OidcOptions> o, CancellationToken ct) =>
        {
            var url = await s.LogoutAsync(http, http.Items[BffIdentitySource.SessionItem] as BffSession, ct);
            Bff.ClearCookie(http, o.Value);
            return Results.Ok(new { logoutUrl = url ?? "/login?signedOut=1" });
        }).WithName("BffLogout");
    }
}
