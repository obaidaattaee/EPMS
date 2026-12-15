using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Epms.Modules.Iam.Infrastructure;

/// <summary>
/// Keycloak OIDC client for the BFF (config section Epms:Oidc). <see cref="Authority"/> is the realm URL the API
/// can reach; Keycloak runs with a fixed frontend hostname so the issuer is the same for browser and back channel.
/// </summary>
public sealed class OidcOptions
{
    public const string Section = "Epms:Oidc";
    public string? Authority { get; set; }
    public string ClientId { get; set; } = "epms-bff";
    public string? ClientSecret { get; set; }
    public string Scope { get; set; } = "openid profile email";
    /// <summary>Cookies are Secure and named with the __Host- prefix unless this is false (plain-HTTP local dev only).</summary>
    public bool SecureCookies { get; set; } = true;
    public bool Enabled => !string.IsNullOrWhiteSpace(Authority) && !string.IsNullOrWhiteSpace(ClientSecret);
    public string CookieName => SecureCookies ? "__Host-epms" : "epms_sid";
}

public sealed record TokenSet(string IdToken, string? AccessToken, string? RefreshToken);

public sealed record OidcIdentity(string Subject, string? Email, string? Name, string? GivenName, string? FamilyName,
    IReadOnlyList<string> Organizations, string? IdentityProvider, IReadOnlyList<string> Groups, string? Locale);

public sealed class OidcException(string code, string? detail = null) : Exception(detail ?? code)
{
    public string Code { get; } = code;
}

public class OidcClient(IHttpClientFactory http, IOptions<OidcOptions> options)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private JsonElement? _discovery;
    private DateTimeOffset _discoveredAt;
    private JsonWebKeySet? _keys;

    public OidcOptions Options => options.Value;

    private HttpClient Client() => http.CreateClient("oidc");

    protected virtual async Task<JsonElement> DiscoveryAsync(CancellationToken ct)
    {
        if (_discovery is { } d && DateTimeOffset.UtcNow - _discoveredAt < TimeSpan.FromHours(1)) return d;
        await _gate.WaitAsync(ct);
        try
        {
            var url = Options.Authority!.TrimEnd('/') + "/.well-known/openid-configuration";
            using var res = await Client().GetAsync(url, ct);
            if (!res.IsSuccessStatusCode) throw new OidcException("idp_unavailable", $"discovery {(int)res.StatusCode}");
            _discovery = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct)).RootElement.Clone();
            _discoveredAt = DateTimeOffset.UtcNow;
            _keys = null;
            return _discovery.Value;
        }
        finally { _gate.Release(); }
    }

    private async Task<string> EndpointAsync(string name, CancellationToken ct) =>
        (await DiscoveryAsync(ct)).TryGetProperty(name, out var v) ? v.GetString()! : throw new OidcException("idp_unavailable", name);

    public static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string RandomToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(24));

    public virtual async Task<string> AuthorizeUrlAsync(string redirectUri, string state, string nonce, string challenge, string? idpHint,
        string? loginHint, string? uiLocale, CancellationToken ct, string? prompt = null)
    {
        var q = new Dictionary<string, string?>
        {
            ["client_id"] = Options.ClientId, ["response_type"] = "code", ["scope"] = Options.Scope, ["redirect_uri"] = redirectUri,
            ["state"] = state, ["nonce"] = nonce, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            ["kc_idp_hint"] = idpHint, ["login_hint"] = loginHint, ["ui_locales"] = uiLocale,
            ["prompt"] = prompt,
        };
        var query = string.Join('&', q.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value!)}"));
        return $"{await EndpointAsync("authorization_endpoint", ct)}?{query}";
    }

    public virtual async Task<TokenSet> ExchangeAsync(string code, string redirectUri, string verifier, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, await EndpointAsync("token_endpoint", ct))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri, ["code_verifier"] = verifier,
            }),
        };
        req.Headers.Authorization = Basic();
        using var res = await Client().SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new OidcException("idp_error", $"token {(int)res.StatusCode}");
        var json = JsonDocument.Parse(body).RootElement;
        return new TokenSet(json.GetProperty("id_token").GetString()!, Str(json, "access_token"), Str(json, "refresh_token"));
    }

    public virtual async Task<OidcIdentity> ValidateAsync(string idToken, string nonce, CancellationToken ct)
    {
        var disco = await DiscoveryAsync(ct);
        _keys ??= new JsonWebKeySet(await Client().GetStringAsync(disco.GetProperty("jwks_uri").GetString(), ct));
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = disco.GetProperty("issuer").GetString(),
            ValidAudience = Options.ClientId,
            IssuerSigningKeys = _keys.GetSigningKeys(),
            ClockSkew = TimeSpan.FromMinutes(1),
        });
        if (!result.IsValid) { _keys = null; throw new OidcException("idp_error", "id_token invalid"); }
        var t = (JsonWebToken)result.SecurityToken;
        if (!t.TryGetPayloadValue<string>("nonce", out var n) || n != nonce) throw new OidcException("idp_error", "nonce");
        return new OidcIdentity(t.Subject, Claim(t, "email"), Claim(t, "name"), Claim(t, "given_name"), Claim(t, "family_name"),
            List(t, "organization"), Claim(t, "identity_provider"),
            // Keycloak groups, plus the groups the company IdP sent (kept on the brokered user as idp_groups).
            [.. List(t, "groups").Union(List(t, "idp_groups"), StringComparer.OrdinalIgnoreCase)], Claim(t, "locale"));
    }

    public virtual async Task RevokeAsync(string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken)) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, await EndpointAsync("revocation_endpoint", ct))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken, ["token_type_hint"] = "refresh_token" }),
            };
            req.Headers.Authorization = Basic();
            using var _ = await Client().SendAsync(req, ct);
        }
        catch (Exception e) when (e is HttpRequestException or OidcException or TaskCanceledException) { /* the session is gone either way */ }
    }

    public virtual async Task<string?> EndSessionUrlAsync(string? idTokenHint, string postLogoutRedirect, CancellationToken ct)
    {
        var disco = await DiscoveryAsync(ct);
        if (!disco.TryGetProperty("end_session_endpoint", out var e)) return null;
        var hint = string.IsNullOrEmpty(idTokenHint) ? $"client_id={Uri.EscapeDataString(Options.ClientId)}" : $"id_token_hint={Uri.EscapeDataString(idTokenHint)}";
        return $"{e.GetString()}?{hint}&post_logout_redirect_uri={Uri.EscapeDataString(postLogoutRedirect)}";
    }

    private AuthenticationHeaderValue Basic() => new("Basic",
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(Options.ClientId)}:{Uri.EscapeDataString(Options.ClientSecret!)}")));

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
    private static string? Claim(JsonWebToken t, string name) => t.TryGetPayloadValue<string>(name, out var v) ? v : null;

    /// <summary>Reads a claim that may be a string, an array of strings, or (Keycloak Organizations) an object keyed by alias.</summary>
    private static IReadOnlyList<string> List(JsonWebToken t, string name)
    {
        if (!t.TryGetPayloadValue<JsonElement>(name, out var v)) return t.TryGetPayloadValue<string>(name, out var s) ? [s] : [];
        return v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList(),
            JsonValueKind.Object => v.EnumerateObject().Select(p => p.Name).ToList(),
            JsonValueKind.String => [v.GetString()!],
            _ => [],
        };
    }
}
