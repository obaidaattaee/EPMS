using System.Text;
using System.Text.Json;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.Extensions.Options;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// Stands in for Keycloak: the authorization "code" is the base64url JSON of the identity the IdP would assert, so a
/// test can sign in as anyone. Everything after the token exchange (tenant check, JIT, sessions, cookies) is real.
/// </summary>
public sealed class FakeOidcClient(IHttpClientFactory http, IOptions<OidcOptions> options) : OidcClient(http, options)
{
    public static string Code(string subject, string? email, string org, string? idp = null, string? name = null, params string[] groups) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new OidcIdentity(subject, email, name, null, null, [org], idp, groups, null)))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public List<string> Revoked { get; } = [];

    public override Task<string> AuthorizeUrlAsync(string redirectUri, string state, string nonce, string challenge, string? idpHint,
        string? loginHint, string? uiLocale, CancellationToken ct, string? prompt = null) =>
        Task.FromResult($"https://idp.test/auth?state={state}&redirect_uri={Uri.EscapeDataString(redirectUri)}&code_challenge={challenge}&kc_idp_hint={idpHint}&ui_locales={uiLocale}&login_hint={Uri.EscapeDataString(loginHint ?? "")}&prompt={prompt}");

    public override Task<TokenSet> ExchangeAsync(string code, string redirectUri, string verifier, CancellationToken ct) =>
        code == "bad" ? throw new OidcException("idp_error") : Task.FromResult(new TokenSet(code, "access", "refresh-" + code[..Math.Min(8, code.Length)]));

    public override Task<OidcIdentity> ValidateAsync(string idToken, string nonce, CancellationToken ct)
    {
        var pad = idToken.Replace('-', '+').Replace('_', '/');
        pad += new string('=', (4 - pad.Length % 4) % 4);
        return Task.FromResult(JsonSerializer.Deserialize<OidcIdentity>(Convert.FromBase64String(pad))!);
    }

    public override Task RevokeAsync(string? refreshToken, CancellationToken ct)
    {
        if (refreshToken is not null) lock (Revoked) Revoked.Add(refreshToken);
        return Task.CompletedTask;
    }

    public override Task<string?> EndSessionUrlAsync(string? idTokenHint, string postLogoutRedirect, CancellationToken ct) =>
        Task.FromResult<string?>($"https://idp.test/logout?{(idTokenHint is null ? "client_id=epms" : "id_token_hint=x")}&post_logout_redirect_uri={Uri.EscapeDataString(postLogoutRedirect)}");
}
