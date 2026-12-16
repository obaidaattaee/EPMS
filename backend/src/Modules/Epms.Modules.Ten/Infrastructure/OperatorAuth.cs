using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel;
using Epms.Kernel.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Epms.Modules.Ten.Infrastructure;

/// <summary>The operator realm (separate from tenants', doc 12 §3.5). Section Epms:OperatorOidc.</summary>
public sealed class OperatorOidcOptions
{
    public const string Section = "Epms:OperatorOidc";
    public string? Authority { get; set; }
    public string ClientId { get; set; } = "epms-operator-console";
    public string? ClientSecret { get; set; }
    public string Scope { get; set; } = "openid profile email";
    public bool SecureCookies { get; set; } = true;
    /// <summary>acr values that prove a second factor (Keycloak LoA mapping); amr "otp"/"mfa" or the realm's mfa claim also count.</summary>
    public List<string> MfaAcrValues { get; set; } = ["mfa", "2", "gold"];
    /// <summary>Idle timeout of an operator session (sliding).</summary>
    public int IdleMinutes { get; set; } = 30;
    public bool Enabled => !string.IsNullOrWhiteSpace(Authority) && !string.IsNullOrWhiteSpace(ClientSecret);
    public string CookieName => SecureCookies ? "__Host-epms-op" : "epms_op";
}

public sealed record OperatorTokenIdentity(string Subject, string? Email, string? Name, bool Mfa);

public sealed class OperatorOidcException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Authorization code + PKCE client for the operator realm (the BFF keeps tokens server-side, as for tenants).</summary>
public class OperatorOidcClient(IHttpClientFactory http, IOptions<OperatorOidcOptions> options)
{
    private JsonElement? _disco;
    private JsonWebKeySet? _keys;
    public OperatorOidcOptions Options => options.Value;
    private HttpClient Client() => http.CreateClient("oidc");

    private async Task<JsonElement> DiscoAsync(CancellationToken ct)
    {
        if (_disco is { } d) return d;
        using var res = await Client().GetAsync(Options.Authority!.TrimEnd('/') + "/.well-known/openid-configuration", ct);
        if (!res.IsSuccessStatusCode) throw new OperatorOidcException("idp_unavailable");
        _disco = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct)).RootElement.Clone();
        return _disco.Value;
    }

    public static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string RandomToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(24));

    public virtual async Task<string> AuthorizeUrlAsync(string redirectUri, string state, string nonce, string challenge, string? lang, CancellationToken ct)
    {
        var q = new Dictionary<string, string?>
        {
            ["client_id"] = Options.ClientId, ["response_type"] = "code", ["scope"] = Options.Scope, ["redirect_uri"] = redirectUri,
            ["state"] = state, ["nonce"] = nonce, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            ["acr_values"] = Options.MfaAcrValues.FirstOrDefault(), ["ui_locales"] = lang,
        };
        var endpoint = (await DiscoAsync(ct)).GetProperty("authorization_endpoint").GetString();
        return endpoint + "?" + string.Join('&', q.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value!)}"));
    }

    public virtual async Task<(string IdToken, string? RefreshToken)> ExchangeAsync(string code, string redirectUri, string verifier, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, (await DiscoAsync(ct)).GetProperty("token_endpoint").GetString())
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri, ["code_verifier"] = verifier,
            }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(Options.ClientId)}:{Uri.EscapeDataString(Options.ClientSecret!)}")));
        using var res = await Client().SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new OperatorOidcException("idp_error");
        var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct)).RootElement;
        return (json.GetProperty("id_token").GetString()!, json.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null);
    }

    public virtual async Task<OperatorTokenIdentity> ValidateAsync(string idToken, string nonce, CancellationToken ct)
    {
        var disco = await DiscoAsync(ct);
        _keys ??= new JsonWebKeySet(await Client().GetStringAsync(disco.GetProperty("jwks_uri").GetString(), ct));
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = disco.GetProperty("issuer").GetString(), ValidAudience = Options.ClientId,
            IssuerSigningKeys = _keys.GetSigningKeys(), ClockSkew = TimeSpan.FromMinutes(1),
        });
        if (!result.IsValid) { _keys = null; throw new OperatorOidcException("idp_error"); }
        var t = (JsonWebToken)result.SecurityToken;
        if (!t.TryGetPayloadValue<string>("nonce", out var n) || n != nonce) throw new OperatorOidcException("idp_error");
        return new OperatorTokenIdentity(t.Subject, Claim(t, "email"), Claim(t, "name"), MfaFromToken(t, Options));
    }

    internal static bool MfaFromToken(JsonWebToken t, OperatorOidcOptions o)
    {
        if (t.TryGetPayloadValue<string>("acr", out var acr) && o.MfaAcrValues.Contains(acr, StringComparer.OrdinalIgnoreCase)) return true;
        if (t.TryGetPayloadValue<string[]>("amr", out var amr) && amr.Any(a => a is "otp" or "mfa" or "hwk" or "webauthn")) return true;
        // The operator realm's flow requires OTP on every sign-in and stamps epms_mfa=true (deploy/keycloak/realms/epms-operator-realm.json).
        return t.TryGetPayloadValue<string>("epms_mfa", out var m) && m == "true" || t.TryGetPayloadValue<bool>("epms_mfa", out var mb) && mb;
    }

    private static string? Claim(JsonWebToken t, string name) => t.TryGetPayloadValue<string>(name, out var v) ? v : null;
}

/// <summary>An operator session (Valkey). Tokens never reach the browser.</summary>
public sealed record OperatorSession(Guid Id, Guid OperatorId, bool Mfa, string CsrfToken, DateTimeOffset StartedAt, string? IdToken);

public sealed class OperatorSessions(IConnectionMultiplexer redis, IOptions<OperatorOidcOptions> options)
{
    private static string Key(Guid id) => $"op:session:{id}";
    private TimeSpan Idle => TimeSpan.FromMinutes(Math.Max(5, options.Value.IdleMinutes));

    public async Task<OperatorSession> StartAsync(Guid operatorId, bool mfa, string? idToken)
    {
        var s = new OperatorSession(Guid.NewGuid(), operatorId, mfa, OperatorOidcClient.RandomToken(), DateTimeOffset.UtcNow, idToken);
        await redis.GetDatabase().StringSetAsync(Key(s.Id), JsonSerializer.Serialize(s), Idle);
        return s;
    }

    public async Task<OperatorSession?> ReadAndTouchAsync(Guid id)
    {
        var db = redis.GetDatabase();
        var raw = await db.StringGetAsync(Key(id));
        if (raw.IsNullOrEmpty) return null;
        await db.KeyExpireAsync(Key(id), Idle);
        return JsonSerializer.Deserialize<OperatorSession>(raw.ToString());
    }

    public Task EndAsync(Guid id) => redis.GetDatabase().KeyDeleteAsync(Key(id));
}

/// <summary>The signed-in operator of an operator-plane request.</summary>
public sealed record OperatorPrincipal(Guid Id, string Handle, string Name, string Email, IReadOnlySet<string> Permissions, bool Mfa, string? CsrfToken,
    Guid? SessionId)
{
    public string ActorId => "operator:" + Handle;
}

/// <summary>Per-request operator context, filled by <see cref="OperatorAuthFilter"/>.</summary>
public sealed class OperatorContext
{
    public OperatorPrincipal? Operator { get; set; }
    public OperatorPrincipal Required => Operator ?? throw new EpmsProblemException(401, "operator_unauthenticated");
}

/// <summary>
/// Operator-plane gate (doc 12 §3.5): an operator session (or, in Development with DevAuth, X-Dev-Operator) with a second factor. Tenant
/// identities (BFF cookies, X-Dev-User) are ignored here, so a tenant user can never call /operator/*. Cookie mutations need the CSRF header.
/// </summary>
public sealed class OperatorAuthFilter : IEndpointFilter
{
    public const string CsrfHeader = "X-CSRF-Token";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var sp = http.RequestServices;
        var opts = sp.GetRequiredService<IOptions<TenOptions>>().Value;
        if (!opts.OperatorConsoleEnabled) throw new NotFoundException();
        var op = await ResolveAsync(http, sp);
        if (op is null) throw new EpmsProblemException(401, "operator_unauthenticated");
        if (!op.Mfa) throw new EpmsProblemException(403, "mfa_required");
        if (op.SessionId is not null && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
        {
            var sent = http.Request.Headers[CsrfHeader].ToString();
            if (op.CsrfToken is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sent), Encoding.ASCII.GetBytes(op.CsrfToken)))
                throw new EpmsProblemException(403, "csrf_failed");
        }
        sp.GetRequiredService<OperatorContext>().Operator = op;
        return await next(ctx);
    }

    internal static async Task<OperatorPrincipal?> ResolveAsync(HttpContext http, IServiceProvider sp)
    {
        var env = sp.GetRequiredService<IWebHostEnvironment>();
        var kernel = sp.GetRequiredService<IOptions<KernelOptions>>().Value;
        var directory = sp.GetRequiredService<OperatorDirectory>();
        var handle = http.Request.Headers["X-Dev-Operator"].ToString();
        if (env.IsDevelopment() && kernel.DevAuth && !string.IsNullOrWhiteSpace(handle))
        {
            var dev = await directory.FindByHandleAsync(handle.Trim().ToLowerInvariant(), http.RequestAborted);
            if (dev is null) return null;
            var mfa = !string.Equals(http.Request.Headers["X-Dev-Operator-Mfa"].ToString(), "false", StringComparison.OrdinalIgnoreCase);
            return dev with { Mfa = mfa };
        }
        var oidc = sp.GetRequiredService<IOptions<OperatorOidcOptions>>().Value;
        var cookie = http.Request.Cookies[oidc.CookieName];
        if (string.IsNullOrEmpty(cookie) || !Guid.TryParse(cookie, out var sid)) return null;
        var session = await sp.GetRequiredService<OperatorSessions>().ReadAndTouchAsync(sid);
        if (session is null) return null;
        var op = await directory.FindByIdAsync(session.OperatorId, http.RequestAborted);
        return op is null ? null : op with { Mfa = session.Mfa, CsrfToken = session.CsrfToken, SessionId = session.Id };
    }
}

public static class OperatorEndpointExtensions
{
    /// <summary>Operator-plane permission (platform keys only, never role names).</summary>
    public static TBuilder RequireOperatorPermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var op = ctx.HttpContext.RequestServices.GetRequiredService<OperatorContext>().Required;
            if (!op.Permissions.Contains(permission)) throw new ForbiddenException();
            return await next(ctx);
        });
        return builder;
    }
}

/// <summary>ten.operator lookups (platform plane).</summary>
public sealed class OperatorDirectory(PlatformDb db)
{
    private const string Cols = "id, handle, name, email, permissions FROM ten.operator WHERE status = 'active'";

    public Task<OperatorPrincipal?> FindByHandleAsync(string handle, CancellationToken ct) => OneAsync($"SELECT {Cols} AND handle = $1", ct, handle);
    public Task<OperatorPrincipal?> FindByIdAsync(Guid id, CancellationToken ct) => OneAsync($"SELECT {Cols} AND id = $1", ct, id);

    /// <summary>Signed in through the operator realm: by subject, else by e-mail (linking the subject on first sign-in).</summary>
    public async Task<OperatorPrincipal?> FindForLoginAsync(string subject, string? email, CancellationToken ct)
    {
        var bySub = await OneAsync($"SELECT {Cols} AND keycloak_sub = $1", ct, subject);
        if (bySub is not null || string.IsNullOrWhiteSpace(email)) return bySub;
        var byEmail = await OneAsync($"SELECT {Cols} AND lower(email) = lower($1) AND keycloak_sub IS NULL", ct, email.Trim());
        if (byEmail is null) return null;
        await using var conn = await db.OpenAsync(ct);
        await Sql.ExecAsync(conn, null, "UPDATE ten.operator SET keycloak_sub = $2 WHERE id = $1 AND keycloak_sub IS NULL", ct, byEmail.Id, subject);
        return byEmail;
    }

    private async Task<OperatorPrincipal?> OneAsync(string sql, CancellationToken ct, params object?[] args)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await Sql.ListAsync(conn, null, sql, r => new OperatorPrincipal(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3),
            new HashSet<string>(r.GetFieldValue<string[]>(4), StringComparer.Ordinal), false, null, null), ct, args);
        return rows.FirstOrDefault();
    }
}
