using System.Globalization;
using Epms.Kernel.Api;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Epms.Modules.Int.Application;

/// <summary>The scope registry (docs/14 IApiScopeRegistry).</summary>
internal sealed class ApiScopeRegistry : IApiScopeRegistry
{
    public IReadOnlyList<ApiScopeDefinition> All { get; } =
        ApiScopeCatalogue.All.Select(d => new ApiScopeDefinition(d.Key, d.Resource, d.Access, d.Grants)).ToList();

    public ApiScopeDefinition? Find(string key) => All.FirstOrDefault(d => d.Key == key);
}

/// <summary>
/// Bearer access tokens (<c>epat_…</c>) become an identity before tenant resolution. The token names its tenant, so a token used on another
/// tenant's host is refused by the kernel (403 tenant_mismatch). Other bearer tokens (SCIM) are left alone.
/// </summary>
internal sealed class ApiTokenIdentitySource(ApiTokenStore store, IClock clock) : IIdentitySource
{
    public const string ScopesItem = "epms.api.scopes";
    public const string ClientItem = "epms.api.client";
    public const string ClientPrefix = "apiclient:", DelegatedPrefix = "apiuser:";

    public async ValueTask<IdentityResult> ClaimAsync(HttpContext ctx, CancellationToken ct)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer " + Credentials.AccessTokenPrefix, StringComparison.Ordinal)) return IdentityResult.None;
        var token = await store.FindAsync(header["Bearer ".Length..].Trim());
        if (token is null || token.ExpiresAt <= clock.UtcNow) return IdentityResult.Refuse(401, "invalid_token");
        ctx.Items[ScopesItem] = token.Scopes;
        ctx.Items[ClientItem] = token.ClientRowId;
        var subject = token.UserId is { } u
            ? $"{DelegatedPrefix}{token.ClientRowId}:{token.Generation}:{u}"
            : $"{ClientPrefix}{token.ClientRowId}:{token.Generation}";
        return new IdentityResult(new IdentityClaim(new PrincipalRef(PrincipalRefKind.UserId, subject), token.Slug, "api"));
    }
}

/// <summary>
/// Wraps M01's principal resolver: API-client subjects resolve here (inside the tenant, so RLS applies), everything else goes to M01. A revoked
/// or rotated client (generation moved on) resolves to nothing, so its tokens are rejected at once (M20-US-04).
/// </summary>
internal sealed class ApiClientPrincipalResolver(IPrincipalResolver inner, IntDbContext db) : IPrincipalResolver
{
    public async Task<ResolvedPrincipal?> ResolveAsync(PrincipalRef subject, CancellationToken ct)
    {
        if (subject.Kind != PrincipalRefKind.UserId) return await inner.ResolveAsync(subject, ct);
        var value = subject.Value;
        var delegated = value.StartsWith(ApiTokenIdentitySource.DelegatedPrefix, StringComparison.Ordinal);
        if (!delegated && !value.StartsWith(ApiTokenIdentitySource.ClientPrefix, StringComparison.Ordinal)) return await inner.ResolveAsync(subject, ct);

        var parts = value[(delegated ? ApiTokenIdentitySource.DelegatedPrefix : ApiTokenIdentitySource.ClientPrefix).Length..].Split(':');
        if (parts.Length < 2 || !Guid.TryParse(parts[0], out var clientId) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var gen))
            return null;
        var client = await db.ApiClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clientId, ct);
        if (client is null || client.RevokedAt is not null || client.SecretGeneration != gen) return null;

        if (delegated)
        {
            // Delegated: the user's own permissions (SDC-05); the scope guard limits which endpoints the token reaches.
            return parts.Length == 3 && Guid.TryParse(parts[2], out var userId)
                ? await inner.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, userId.ToString()), ct)
                : null;
        }
        return new ResolvedPrincipal(client.Id.ToString(), client.Name, client.Name, "active", false, ApiScopeCatalogue.GrantsOf(client.Scopes), [], [],
            AuthSource: "api");
    }

    public Task<IReadOnlyDictionary<Guid, ResolvedPrincipal>> ResolveManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        inner.ResolveManyAsync(userIds, ct);
}

/// <summary>
/// API-03/04: a token reaches only endpoints that declare a scope it holds (403 insufficient_scope, or endpoint_not_public for screens-only
/// endpoints), and only while the tenant's plan has the public API (`api.public`). Counts calls per client for the "Calls (30 d)" column.
/// </summary>
internal sealed class ApiScopeGuard(IFeatureFlags flags, ApiUsage usage) : IRequestGuard
{
    public async ValueTask<(int Status, string Code)?> CheckAsync(HttpContext ctx, ICurrentUser user, CancellationToken ct)
    {
        if (user.AuthMethod != "api" || ctx.Items[ApiTokenIdentitySource.ScopesItem] is not string[] granted) return null;
        if (!await flags.IsEnabledAsync(IntFlags.ApiPublic, ct)) return (403, "api_not_in_plan");
        var endpoint = ctx.GetEndpoint();
        var required = endpoint?.Metadata.GetOrderedMetadata<ApiScopeAttribute>().Select(a => a.Scope).ToList() ?? [];
        if (required.Count == 0) return endpoint is null ? null : (403, "endpoint_not_public");
        if (!ApiScopeCatalogue.Allows(granted, required))
        {
            ctx.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", scope=\"{string.Join(' ', required)}\"";
            return (403, "insufficient_scope");
        }
        if (ctx.Items[ApiTokenIdentitySource.ClientItem] is Guid client) await usage.CountAsync(client, ct);
        return null;
    }
}

/// <summary>Calls per client per day in Valkey (35-day keys); the 30-day total adds the seeded/archived rows of int.api_client_usage.</summary>
internal sealed class ApiUsage(IConnectionMultiplexer redis, ITenantContext tenant, IntDbContext db, IClock clock, ILogger<ApiUsage> logger)
{
    private string Key(Guid client, DateOnly day) => $"t:{tenant.TenantId}:int:calls:{client}:{day:yyyyMMdd}";

    public async Task CountAsync(Guid client, CancellationToken ct)
    {
        try
        {
            var dbv = redis.GetDatabase();
            var key = Key(client, DateOnly.FromDateTime(clock.UtcNow.UtcDateTime));
            if (await dbv.StringIncrementAsync(key) == 1) await dbv.KeyExpireAsync(key, TimeSpan.FromDays(35));
            // last_used_at at most once a minute per client.
            if (await dbv.StringSetAsync($"t:{tenant.TenantId}:int:used:{client}", "1", TimeSpan.FromMinutes(1), When.NotExists))
                await db.ApiClients.Where(c => c.Id == client).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, clock.UtcNow), ct);
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            logger.LogWarning(e, "API usage counter unavailable");
        }
    }

    public async Task<IReadOnlyDictionary<Guid, long>> Calls30dAsync(IReadOnlyCollection<Guid> clients, CancellationToken ct)
    {
        var result = clients.ToDictionary(c => c, _ => 0L);
        if (clients.Count == 0) return result;
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var from = today.AddDays(-29);
        foreach (var row in await db.ApiUsage.AsNoTracking().Where(u => clients.Contains(u.ClientId) && u.Day >= from).ToListAsync(ct))
            result[row.ClientId] += row.Calls;
        try
        {
            var dbv = redis.GetDatabase();
            foreach (var c in clients)
            {
                var keys = Enumerable.Range(0, 30).Select(i => (RedisKey)Key(c, today.AddDays(-i))).ToArray();
                foreach (var v in await dbv.StringGetAsync(keys)) if (v.TryParse(out long n)) result[c] += n;
            }
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            logger.LogWarning(e, "API usage counter unavailable");
        }
        return result;
    }
}
