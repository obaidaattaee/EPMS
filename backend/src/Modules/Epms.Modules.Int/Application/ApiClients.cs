using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Flags;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Epms.Kernel.Security;
using StackExchange.Redis;

namespace Epms.Modules.Int.Application;

public sealed record PersonRef(Guid Id, string Name);

public sealed record ApiClientDto(Guid Id, string Name, string ClientId, string SecretLast4, IReadOnlyList<string> Scopes, IReadOnlyList<string> RedirectUris,
    DateTimeOffset CreatedAt, PersonRef? CreatedBy, DateTimeOffset? RotatedAt, DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt, long Calls30d);

public sealed record ApiClientSecret(ApiClientDto Client, string Secret);

public sealed record CreateApiClientRequest(string? Name, IReadOnlyList<string>? Scopes, IReadOnlyList<string>? RedirectUris);

public sealed record ApiScopeDto(string Key, string Resource, string Access);

/// <summary>
/// ADM-09 / API-02: OAuth clients. The secret is returned once on create and rotate; EPMS keeps its SHA-256 and the last 4 characters only.
/// Rotate and revoke end every token of the client at once (its generation moves on and its tokens are deleted from the token store).
/// </summary>
internal sealed class ApiClientService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, IUserDirectory users,
    ApiTokenStore tokens, ApiUsage usage)
{
    public static IReadOnlyList<ApiScopeDto> Scopes() => ApiScopeCatalogue.All.Select(d => new ApiScopeDto(d.Key, d.Resource, d.Access)).ToList();

    public async Task<IReadOnlyList<ApiClientDto>> ListAsync(CancellationToken ct)
    {
        access.RequireManage();
        var rows = await db.ApiClients.AsNoTracking().OrderBy(c => c.RevokedAt != null).ThenBy(c => c.CreatedAt).ToListAsync(ct);
        return await ToDtosAsync(rows, ct);
    }

    public async Task<ApiClientSecret> CreateAsync(CreateApiClientRequest body, CancellationToken ct)
    {
        access.RequireManage();
        var name = body.Name?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (name.Length is < 1 or > 120) errors["name"] = ["required"];
        var scopes = ApiScopeCatalogue.Normalise(body.Scopes);
        if (scopes is null) errors["scopes"] = ["invalid_scope"];
        else if (access.NotGrantable(scopes) is { Count: > 0 } denied)
            throw new EpmsProblemException(403, "scope_not_grantable", new Dictionary<string, string[]> { ["scopes"] = [.. denied] });
        var redirects = (body.RedirectUris ?? []).Select(u => u.Trim()).Where(u => u.Length > 0).Distinct().ToList();
        if (redirects.Any(u => !Uri.TryCreate(u, UriKind.Absolute, out var r) || (r.Scheme != Uri.UriSchemeHttps && r.Host != "localhost") || r.Fragment.Length > 0))
            errors["redirectUris"] = ["url_invalid"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var secret = Credentials.NewSecret(Credentials.ClientSecretPrefix);
        var client = new ApiClient
        {
            Id = Guid.CreateVersion7(), Name = name, ClientId = Credentials.NewClientId(), SecretHash = Credentials.Hash(secret),
            SecretLast4 = Credentials.Last4(secret), Scopes = [.. scopes!], RedirectUris = [.. redirects], CreatedBy = access.MeOrNull, CreatedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(async c =>
        {
            if (await db.ApiClients.AnyAsync(x => x.Name == name && x.RevokedAt == null, c)) throw new ConflictException("api_client_exists");
            db.ApiClients.Add(client);
            audit.Record("int.api_client.created", "int.api_client", client.Id.ToString(), after: new { client.Name, client.ClientId, client.Scopes, client.RedirectUris });
        }, ct);
        return new ApiClientSecret((await ToDtosAsync([client], ct))[0], secret);
    }

    public async Task<ApiClientSecret> RotateAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        var secret = Credentials.NewSecret(Credentials.ClientSecretPrefix);
        var client = await uow.ExecuteAsync(async c =>
        {
            var x = await db.ApiClients.FirstOrDefaultAsync(a => a.Id == id, c) ?? throw new NotFoundException("api_client_not_found");
            if (x.RevokedAt is not null) throw new ConflictException("api_client_revoked");
            // A new secret is a new credential: the admin rotating it must hold every grant the client carries.
            if (access.NotGrantable(x.Scopes) is { Count: > 0 } denied)
                throw new EpmsProblemException(403, "scope_not_grantable", new Dictionary<string, string[]> { ["scopes"] = [.. denied] });
            x.SecretHash = Credentials.Hash(secret);
            x.SecretLast4 = Credentials.Last4(secret);
            x.SecretGeneration++;
            x.RotatedAt = clock.UtcNow;
            audit.Record("int.api_client.rotated", "int.api_client", x.Id.ToString(), after: new { x.ClientId, generation = x.SecretGeneration });
            return x;
        }, ct);
        await tokens.RevokeClientAsync(client.Id, ct);
        return new ApiClientSecret((await ToDtosAsync([client], ct))[0], secret);
    }

    public async Task<ApiClientDto> RevokeAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        var client = await uow.ExecuteAsync(async c =>
        {
            var x = await db.ApiClients.FirstOrDefaultAsync(a => a.Id == id, c) ?? throw new NotFoundException("api_client_not_found");
            if (x.RevokedAt is not null) return x;
            x.RevokedAt = clock.UtcNow;
            x.SecretGeneration++;
            audit.Record("int.api_client.revoked", "int.api_client", x.Id.ToString(), after: new { x.ClientId });
            return x;
        }, ct);
        await tokens.RevokeClientAsync(client.Id, ct);
        return (await ToDtosAsync([client], ct))[0];
    }

    private async Task<IReadOnlyList<ApiClientDto>> ToDtosAsync(IReadOnlyList<ApiClient> rows, CancellationToken ct)
    {
        var creators = (await users.GetManyAsync(rows.Where(r => r.CreatedBy is not null).Select(r => r.CreatedBy!.Value).Distinct().ToList(), ct))
            .ToDictionary(u => u.Id);
        var calls = await usage.Calls30dAsync(rows.Select(r => r.Id).ToList(), ct);
        return rows.Select(r => new ApiClientDto(r.Id, r.Name, r.ClientId, r.SecretLast4, r.Scopes, r.RedirectUris, r.CreatedAt,
            r.CreatedBy is { } cb && creators.TryGetValue(cb, out var u) ? new PersonRef(u.Id, u.NameEn) : null,
            r.RotatedAt, r.RevokedAt, r.LastUsedAt, calls.GetValueOrDefault(r.Id))).ToList();
    }
}

/// <summary>An access token as kept in Valkey (keyed by its SHA-256; the token itself is never stored).</summary>
public sealed record StoredToken(Guid TenantId, string Slug, Guid ClientRowId, int Generation, Guid? UserId, string[] Scopes, DateTimeOffset ExpiresAt);

/// <summary>Opaque access tokens in Valkey with a TTL; a per-client set lets rotate/revoke delete them all at once.</summary>
internal sealed class ApiTokenStore(IConnectionMultiplexer redis)
{
    private static string TokenKey(string hashHex) => $"int:tok:{hashHex}";
    private static string ClientKey(Guid clientRowId) => $"int:client-tok:{clientRowId}";

    public async Task<string> IssueAsync(StoredToken token, TimeSpan ttl)
    {
        var value = Credentials.NewSecret(Credentials.AccessTokenPrefix);
        var hash = Convert.ToHexStringLower(Credentials.Hash(value));
        var db = redis.GetDatabase();
        await db.StringSetAsync(TokenKey(hash), JsonSerializer.Serialize(token), ttl);
        await db.SetAddAsync(ClientKey(token.ClientRowId), hash);
        await db.KeyExpireAsync(ClientKey(token.ClientRowId), ttl + TimeSpan.FromMinutes(5));
        return value;
    }

    public async Task<StoredToken?> FindAsync(string presented)
    {
        var raw = await redis.GetDatabase().StringGetAsync(TokenKey(Convert.ToHexStringLower(Credentials.Hash(presented))));
        return raw.IsNullOrEmpty ? null : JsonSerializer.Deserialize<StoredToken>(raw.ToString());
    }

    public async Task RevokeClientAsync(Guid clientRowId, CancellationToken ct)
    {
        var db = redis.GetDatabase();
        var members = await db.SetMembersAsync(ClientKey(clientRowId));
        foreach (var m in members) await db.KeyDeleteAsync(TokenKey(m.ToString()));
        await db.KeyDeleteAsync(ClientKey(clientRowId));
    }

    public async Task StoreCodeAsync(string code, AuthorizationCode value) =>
        await redis.GetDatabase().StringSetAsync($"int:code:{Convert.ToHexStringLower(Credentials.Hash(code))}", JsonSerializer.Serialize(value), TimeSpan.FromSeconds(60));

    /// <summary>Codes are single use: read and delete in one step.</summary>
    public async Task<AuthorizationCode?> TakeCodeAsync(string code)
    {
        var raw = await redis.GetDatabase().StringGetDeleteAsync($"int:code:{Convert.ToHexStringLower(Credentials.Hash(code))}");
        return raw.IsNullOrEmpty ? null : JsonSerializer.Deserialize<AuthorizationCode>(raw.ToString());
    }
}

public sealed record AuthorizationCode(Guid TenantId, Guid ClientRowId, Guid UserId, string[] Scopes, string RedirectUri, string Challenge);

/// <summary>OAuth 2.0 errors use the RFC 6749 body ({error, error_description}), not problem details.</summary>
public sealed class OAuthException(int status, string error, string? description = null) : Exception(error)
{
    public int Status { get; } = status;
    public string Error { get; } = error;
    public string? Description { get; } = description;
}

public sealed record TokenResponse(string AccessToken, string TokenType, int ExpiresIn, string Scope);

/// <summary>
/// The token endpoint (API-02): client credentials (system calls with the scopes' grants) and authorization code + PKCE (calls on behalf of the
/// signed-in user, who keeps their own permissions). Client authentication is the secret (HTTP Basic or form), compared as SHA-256 in constant time.
/// </summary>
internal sealed class TokenService(IntDbContext db, ITenantContext tenant, IFeatureFlags flags, ApiTokenStore store, IOptions<IntOptions> options,
    IClock clock)
{
    public async Task<TokenResponse> IssueAsync(IReadOnlyDictionary<string, string> form, string? basicAuth, CancellationToken ct)
    {
        if (!await flags.IsEnabledAsync(IntFlags.ApiPublic, ct)) throw new OAuthException(400, "unauthorized_client", "The public API is not in this plan.");
        var (clientId, secret) = ClientCredentials(form, basicAuth);
        var client = await db.ApiClients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientId == clientId, ct);
        if (client is null || client.RevokedAt is not null || secret is null || !Credentials.Matches(secret, client.SecretHash))
            throw new OAuthException(401, "invalid_client");

        var grant = form.GetValueOrDefault("grant_type");
        Guid? userId = null;
        string[] scopes;
        switch (grant)
        {
            case "client_credentials":
                scopes = RequestedScopes(form.GetValueOrDefault("scope"), client.Scopes);
                break;
            case "authorization_code":
                var code = await store.TakeCodeAsync(form.GetValueOrDefault("code") ?? "");
                if (code is null || code.TenantId != tenant.TenantId || code.ClientRowId != client.Id || code.RedirectUri != form.GetValueOrDefault("redirect_uri")
                    || !Credentials.PkceMatches(form.GetValueOrDefault("code_verifier") ?? "", code.Challenge))
                    throw new OAuthException(400, "invalid_grant");
                userId = code.UserId;
                scopes = code.Scopes.Intersect(client.Scopes).ToArray();
                break;
            default:
                throw new OAuthException(400, "unsupported_grant_type");
        }

        var ttl = TimeSpan.FromMinutes(Math.Clamp(options.Value.TokenMinutes, 5, 24 * 60));
        var token = await store.IssueAsync(new StoredToken(tenant.TenantId, tenant.Tenant!.Slug, client.Id, client.SecretGeneration, userId, scopes,
            clock.UtcNow + ttl), ttl);
        return new TokenResponse(token, "Bearer", (int)ttl.TotalSeconds, string.Join(' ', scopes));
    }

    private static string[] RequestedScopes(string? requested, string[] held)
    {
        if (string.IsNullOrWhiteSpace(requested)) return held;
        var asked = requested.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (asked.Any(s => !held.Contains(s))) throw new OAuthException(400, "invalid_scope");
        return asked;
    }

    private static (string? Id, string? Secret) ClientCredentials(IReadOnlyDictionary<string, string> form, string? basicAuth)
    {
        if (basicAuth is { Length: > 6 } b && b.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b[6..].Trim()));
                var colon = raw.IndexOf(':');
                if (colon > 0) return (Uri.UnescapeDataString(raw[..colon]), Uri.UnescapeDataString(raw[(colon + 1)..]));
            }
            catch (FormatException) { }
            throw new OAuthException(401, "invalid_client");
        }
        return (form.GetValueOrDefault("client_id"), form.GetValueOrDefault("client_secret"));
    }
}

public sealed record AuthorizeRequest(string? ResponseType, string? ClientId, string? RedirectUri, string? Scope, string? State, string? CodeChallenge,
    string? CodeChallengeMethod);

/// <summary>What the consent page shows: the client, the scopes and where the browser goes next. <see cref="ConsentToken"/> is the anti-CSRF token.</summary>
public sealed record ConsentView(string ClientName, string ClientId, IReadOnlyList<string> Scopes, string RedirectHost, string ConsentToken);

public sealed record PendingConsent(Guid TenantId, Guid UserId, string? SessionId, Guid ClientRowId, string[] Scopes, string RedirectUri, string Challenge,
    string? State);

/// <summary>Result of a consent step: a redirect (code or error) or the page to show.</summary>
public sealed record AuthorizeOutcome(string? Redirect, ConsentView? Consent);

/// <summary>
/// Authorization code + PKCE (user-delegated tokens), with explicit consent (security review, D-M20-5). GET validates the request (registered
/// client, exact redirect URI, PKCE S256, scopes the user holds) and shows a consent page; the code is issued only by POST with the single-use
/// consent token bound to the user and the browser session. The code lives 60 s and is single use. Every authorization is audited.
/// </summary>
internal sealed class AuthorizeService(IntDbContext db, ITenantContext tenant, IntAccess access, ICurrentUser me, IFeatureFlags flags, ApiTokenStore store,
    IAuditWriter audit, IUnitOfWork uow, IConnectionMultiplexer redis, Epms.Kernel.Notifications.INotifier notifier)
{
    private static string ConsentKey(string token) => $"int:consent:{Convert.ToHexStringLower(Credentials.Hash(token))}";

    private static string With(string redirect, string query) => $"{redirect}{(redirect.Contains('?') ? '&' : '?')}{query}";

    public async Task<AuthorizeOutcome> BeginAsync(AuthorizeRequest r, CancellationToken ct)
    {
        var user = access.Me;
        if (!await flags.IsEnabledAsync(IntFlags.ApiPublic, ct)) throw new EpmsProblemException(403, "api_not_in_plan");
        var client = await db.ApiClients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientId == r.ClientId && c.RevokedAt == null, ct)
                     ?? throw new EpmsProblemException(400, "invalid_client");
        // Never redirect to an unregistered URI (open redirect): errors before this point are shown, not redirected. Exact match only.
        if (r.RedirectUri is null || !client.RedirectUris.Contains(r.RedirectUri, StringComparer.Ordinal)) throw new EpmsProblemException(400, "invalid_redirect_uri");
        string Fail(string error) => With(r.RedirectUri, $"error={error}&state={Uri.EscapeDataString(r.State ?? "")}");
        if (r.ResponseType != "code") return new(Fail("unsupported_response_type"), null);
        if (r.CodeChallengeMethod != "S256" || string.IsNullOrEmpty(r.CodeChallenge) || r.CodeChallenge.Length is < 43 or > 128) return new(Fail("invalid_request"), null);
        var scopes = string.IsNullOrWhiteSpace(r.Scope) ? client.Scopes
            : r.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        // Only scopes the client has and the user could use themselves.
        if (scopes.Any(s => !client.Scopes.Contains(s)) || access.NotDelegable(scopes).Count > 0) return new(Fail("invalid_scope"), null);

        var token = Credentials.NewSecret("", 24);
        await redis.GetDatabase().StringSetAsync(ConsentKey(token), JsonSerializer.Serialize(new PendingConsent(tenant.TenantId, user, me.SessionId, client.Id, scopes,
            r.RedirectUri, r.CodeChallenge, r.State)), TimeSpan.FromMinutes(10));
        return new(null, new ConsentView(client.Name, client.ClientId, scopes, new Uri(r.RedirectUri).Host, token));
    }

    public async Task<string> DecideAsync(string? consentToken, bool approve, CancellationToken ct)
    {
        var user = access.Me;
        var raw = string.IsNullOrEmpty(consentToken) ? RedisValue.Null : await redis.GetDatabase().StringGetDeleteAsync(ConsentKey(consentToken));
        var p = raw.IsNullOrEmpty ? null : JsonSerializer.Deserialize<PendingConsent>(raw.ToString());
        // Single use, same tenant, same person and the same browser session that saw the page (anti-CSRF).
        if (p is null || p.TenantId != tenant.TenantId || p.UserId != user || p.SessionId != me.SessionId) throw new EpmsProblemException(400, "consent_invalid");
        var client = await db.ApiClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == p.ClientRowId && c.RevokedAt == null, ct)
                     ?? throw new EpmsProblemException(400, "invalid_client");
        if (!approve) return With(p.RedirectUri, $"error=access_denied&state={Uri.EscapeDataString(p.State ?? "")}");
        var code = Credentials.NewSecret("", 24);
        await store.StoreCodeAsync(code, new AuthorizationCode(tenant.TenantId, client.Id, user, p.Scopes, p.RedirectUri, p.Challenge));
        await uow.ExecuteAsync(async c =>
        {
            audit.Record("int.api_client.authorized", "int.api_client", client.Id.ToString(), after: new { client.ClientId, scopes = p.Scopes, user });
            await notifier.RaiseAsync(new Epms.Kernel.Notifications.NotificationRequest(IntNotifications.AppAuthorized, [user],
                new Epms.Kernel.Notifications.NotificationObject(IntNotifications.ProfileObject, user.ToString()),
                new Dictionary<string, string> { ["client.name"] = client.Name, ["scopes"] = string.Join(", ", p.Scopes) }), c);
        }, ct);
        return With(p.RedirectUri, $"code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(p.State ?? "")}");
    }

    /// <summary>The consent page (server-rendered, no script; every value HTML-encoded).</summary>
    public static string Page(ConsentView v, string lang)
    {
        static string E(string x) => System.Net.WebUtility.HtmlEncode(x);
        var ar = lang == "ar";
        var scopes = string.Join("", v.Scopes.Select(s => $"<li dir=\"ltr\"><code>{E(s)}</code></li>"));
        return $$"""
            <!doctype html><html lang="{{(ar ? "ar" : "en")}}" dir="{{(ar ? "rtl" : "ltr")}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{(ar ? "تفويض تطبيق" : "Authorize an app")}}</title>
            <style>body{font-family:Figtree,Almarai,system-ui,sans-serif;max-width:480px;margin:48px auto;padding:0 16px;color:#001e2b}
            .card{border:1px solid #d9e0e3;border-radius:16px;padding:24px}button{border-radius:999px;padding:10px 20px;border:1px solid #00684a;margin-inline-end:8px;font:inherit}
            .primary{background:#00ed64;color:#001e2b}.ghost{background:#fff}</style></head><body><div class="card">
            <h1>{{(ar ? "السماح لـ" : "Allow")}} <span dir="auto">{{E(v.ClientName)}}</span>{{(ar ? "؟" : "?")}}</h1>
            <p>{{(ar ? "سيتمكن هذا التطبيق من استخدام EPMS باسمك وبصلاحياتك، ضمن هذه النطاقات فقط:" : "This app will be able to use EPMS as you, with your permissions, for these scopes only:")}}</p>
            <ul>{{scopes}}</ul>
            <p>{{(ar ? "ستعود بعد ذلك إلى" : "You will then return to")}} <strong dir="ltr">{{E(v.RedirectHost)}}</strong>.</p>
            <form method="post" action="/oauth/authorize"><input type="hidden" name="consent" value="{{E(v.ConsentToken)}}">
            <button class="primary" type="submit" name="decision" value="approve">{{(ar ? "سماح" : "Allow")}}</button>
            <button class="ghost" type="submit" name="decision" value="deny">{{(ar ? "رفض" : "Deny")}}</button></form></div></body></html>
            """;
    }
}
