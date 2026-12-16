using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using StackExchange.Redis;

namespace Epms.Kernel.Api;

/// <summary>List response: { items, nextCursor, total? } (API-04).</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor, long? Total = null);

/// <summary>Opaque cursors (base64url JSON). Limit defaults to 50 and is capped at 200.</summary>
public static class Cursor
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    public static int Limit(int? limit) => Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

    public static string Encode<T>(T value)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value);
        return Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static T? Decode<T>(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return default;
        try
        {
            var s = cursor.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            return JsonSerializer.Deserialize<T>(Convert.FromBase64String(s));
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            throw new EpmsProblemException(400, "invalid_cursor");
        }
    }
}

/// <summary>ETag / If-Match optimistic concurrency (API-05).</summary>
public static class ETags
{
    public static string For(long version) => $"\"v{version}\"";

    public static void Set(HttpContext ctx, long version) => ctx.Response.Headers.ETag = For(version);

    /// <summary>Throws 428 when If-Match is missing and 412 when it doesn't match the current version.</summary>
    public static void RequireMatch(HttpContext ctx, long currentVersion)
    {
        var ifMatch = ctx.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new EpmsProblemException(428, "precondition_required");
        var tags = ifMatch.Split(',').Select(t => t.Trim().Replace("W/", ""));
        if (!tags.Contains(For(currentVersion)) && !tags.Contains("*")) throw new PreconditionFailedException();
    }
}

/// <summary>Cache keys always carry the tenant id (SDC-01).</summary>
public interface ITenantCache
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default);
    Task RemoveAsync(string key, CancellationToken ct = default);
    string KeyFor(string key);
}

internal sealed class ValkeyTenantCache(IConnectionMultiplexer redis, ITenantContext tenant) : ITenantCache
{
    public string KeyFor(string key) => $"t:{tenant.TenantId}:{key}";
    public async Task<string?> GetAsync(string key, CancellationToken ct = default) => await redis.GetDatabase().StringGetAsync(KeyFor(key));
    public Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default) =>
        redis.GetDatabase().StringSetAsync(KeyFor(key), value, ttl);
    public Task RemoveAsync(string key, CancellationToken ct = default) => redis.GetDatabase().KeyDeleteAsync(KeyFor(key));
}

internal static class TenantlessPaths
{
    public static bool Match(PathString p) =>
        p.StartsWithSegments("/health") || p.StartsWithSegments("/openapi") || p.StartsWithSegments("/docs") ||
        p.StartsWithSegments("/scalar") || p.StartsWithSegments("/hangfire") || p == "/" || p.StartsWithSegments("/favicon.ico") ||
        // Provider webhooks (M07): signed, and the payload names its tenant.
        p.StartsWithSegments("/hooks") ||
        // Operator plane (M19): platform staff, no tenant; its own identity, MFA and audit (doc 12 §3.5).
        p.StartsWithSegments("/api/v1/operator") || p.StartsWithSegments("/operator-bff");
}

/// <summary>
/// ARC-01: binds the request to exactly one tenant (subdomain → tenant) before business logic, and rejects a
/// token whose organization claim is a different tenant (403 tenant_mismatch) before anything is queried.
/// </summary>
internal sealed class TenantResolutionMiddleware(RequestDelegate next, IOptions<KernelOptions> options)
{
    public async Task InvokeAsync(HttpContext ctx, ITenantContext tenantContext, ITenantDirectoryReader directory, ICurrentUser user)
    {
        if (TenantlessPaths.Match(ctx.Request.Path)) { await next(ctx); return; }
        var lang = RequestLanguage.Of(ctx);
        var slug = TenantHostParser.SlugFromHost(ctx.Request.Host.Value, options.Value.BaseDomains);
        TenantInfo? tenant;
        if (slug is not null) tenant = await directory.FindBySlugAsync(slug, ctx.RequestAborted);
        else
        {
            // TEN-07: a verified customer-owned domain maps to its tenant; anything else needs a tenant subdomain.
            var host = TenantHostParser.HostName(ctx.Request.Host.Value);
            tenant = host is null ? null : await directory.FindByCustomDomainAsync(host, ctx.RequestAborted);
            if (tenant is null) { await ProblemExceptionHandler.WriteAsync(ctx, 400, "tenant_required", lang); return; }
        }
        if (tenant is null || tenant.Status is TenantStatuses.Purged) { await ProblemExceptionHandler.WriteAsync(ctx, 404, "tenant_not_found", lang); return; }
        if (user.Organization is { } org && !string.Equals(org, tenant.Slug, StringComparison.OrdinalIgnoreCase))
        {
            await ProblemExceptionHandler.WriteAsync(ctx, 403, "tenant_mismatch", lang);
            return;
        }
        // Suspended, terminating or still provisioning: no tenant data is served (M19 §5); data is untouched.
        if (!TenantStatuses.Usable(tenant.Status)) { await ProblemExceptionHandler.WriteAsync(ctx, 403, "tenant_suspended", lang); return; }

        tenantContext.Set(tenant);
        Activity.Current?.SetTag("tenant.id", tenant.Id.ToString());
        // Per-tenant and per-module request metrics (http.server.request.duration).
        if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMetricsTagsFeature>() is { } metrics)
        {
            metrics.Tags.Add(new("tenant.id", tenant.Id.ToString()));
            metrics.Tags.Add(new("module", ctx.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(2) ?? "-"));
        }
        await next(ctx);
    }
}

/// <summary>Per tenant + client fixed-window limit in Valkey (600/min default). Over-limit → 429 + Retry-After.</summary>
internal sealed class RateLimitMiddleware(RequestDelegate next, IOptions<KernelOptions> options, ILogger<RateLimitMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext ctx, ITenantContext tenant, ICurrentUser user, IConnectionMultiplexer redis)
    {
        if (!tenant.HasTenant || !ctx.Request.Path.StartsWithSegments("/api")) { await next(ctx); return; }
        var limit = options.Value.RateLimitPerMinute;
        var now = DateTimeOffset.UtcNow;
        var window = now.ToUnixTimeSeconds() / 60;
        // Private paths (speak-up) have no IP any more: they count by a keyed fingerprint of it.
        var client = ctx.Items[PrivatePaths.FingerprintItem] as string ?? user.UserId ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon";
        var key = $"t:{tenant.TenantId}:rl:{client}:{window}";
        long count;
        try
        {
            var db = redis.GetDatabase();
            count = await db.StringIncrementAsync(key);
            if (count == 1) await db.KeyExpireAsync(key, TimeSpan.FromSeconds(70));
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            logger.LogWarning(e, "Rate limiter unavailable; allowing request");
            await next(ctx);
            return;
        }

        ctx.Response.Headers["X-RateLimit-Limit"] = limit.ToString();
        ctx.Response.Headers["X-RateLimit-Remaining"] = Math.Max(0, limit - count).ToString();
        if (count > limit)
        {
            var retry = 60 - now.ToUnixTimeSeconds() % 60;
            ctx.Response.Headers.RetryAfter = retry.ToString();
            await ProblemExceptionHandler.WriteAsync(ctx, 429, "rate_limited", RequestLanguage.Of(ctx));
            return;
        }
        await next(ctx);
    }
}

/// <summary>
/// Idempotency-Key on POST (API-05): same key + same body → the stored response is replayed;
/// same key + different body → 409. Keys live 24 h (purged by a recurring job).
/// </summary>
internal sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, ITenantContext tenant, DbSession session)
    {
        var key = ctx.Request.Headers["Idempotency-Key"].ToString();
        // Private paths (speak-up) never go through the store: a stored response would keep the reporter's case key in clear for a day.
        if (!HttpMethods.IsPost(ctx.Request.Method) || string.IsNullOrWhiteSpace(key) || !tenant.HasTenant || PrivatePaths.Match(ctx.Request.Path))
        {
            await next(ctx);
            return;
        }
        if (key.Length > 200) { await ProblemExceptionHandler.WriteAsync(ctx, 400, "validation_failed", RequestLanguage.Of(ctx)); return; }

        ctx.Request.EnableBuffering();
        using var body = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(body, ctx.RequestAborted);
        ctx.Request.Body.Position = 0;
        var hash = SHA256.HashData([.. Encoding.UTF8.GetBytes($"{ctx.Request.Method} {ctx.Request.Path}\n"), .. body.ToArray()]);

        var conn = await session.OpenAsync(ctx.RequestAborted);
        await using (var reserve = new NpgsqlCommand("""
            INSERT INTO kernel.idempotency_key (tenant_id, key, request_hash) VALUES ($1, $2, $3)
            ON CONFLICT (tenant_id, key) DO NOTHING
            """, conn))
        {
            reserve.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
            reserve.Parameters.Add(new NpgsqlParameter { Value = key });
            reserve.Parameters.Add(new NpgsqlParameter { Value = hash });
            if (await reserve.ExecuteNonQueryAsync(ctx.RequestAborted) == 0)
            {
                await ReplayAsync(ctx, conn, key, hash);
                return;
            }
        }

        var original = ctx.Response.Body;
        await using var buffer = new MemoryStream();
        ctx.Response.Body = buffer;
        var stored = false;
        try
        {
            await next(ctx);
            buffer.Position = 0;
            if (ctx.Response.StatusCode < 500)
            {
                await using var save = new NpgsqlCommand("""
                    UPDATE kernel.idempotency_key SET response_status = $3, response_body = $4, response_type = $5
                    WHERE tenant_id = $1 AND key = $2
                    """, conn);
                save.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
                save.Parameters.Add(new NpgsqlParameter { Value = key });
                save.Parameters.Add(new NpgsqlParameter { Value = ctx.Response.StatusCode });
                save.Parameters.Add(new NpgsqlParameter { Value = Encoding.UTF8.GetString(buffer.ToArray()), NpgsqlDbType = NpgsqlDbType.Text });
                save.Parameters.Add(new NpgsqlParameter { Value = (object?)ctx.Response.ContentType ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
                await save.ExecuteNonQueryAsync(CancellationToken.None);
                stored = true;
            }
            await buffer.CopyToAsync(original);
        }
        finally
        {
            ctx.Response.Body = original;
            if (!stored)
            {
                // Release the key so the client can retry after a server error.
                await using var del = new NpgsqlCommand("DELETE FROM kernel.idempotency_key WHERE tenant_id = $1 AND key = $2", conn);
                del.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
                del.Parameters.Add(new NpgsqlParameter { Value = key });
                await del.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
    }

    private static async Task ReplayAsync(HttpContext ctx, NpgsqlConnection conn, string key, byte[] hash)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT request_hash, response_status, response_body, response_type FROM kernel.idempotency_key
            WHERE key = $1
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = key });
        await using var r = await cmd.ExecuteReaderAsync(ctx.RequestAborted);
        var lang = RequestLanguage.Of(ctx);
        if (!await r.ReadAsync(ctx.RequestAborted) || !CryptographicOperations.FixedTimeEquals((byte[])r[0], hash))
        {
            await r.DisposeAsync();
            await ProblemExceptionHandler.WriteAsync(ctx, 409, "idempotency_key_reused", lang);
            return;
        }
        if (r.IsDBNull(1))
        {
            await r.DisposeAsync();
            await ProblemExceptionHandler.WriteAsync(ctx, 409, "conflict", lang, detail: "The original request is still in progress.");
            return;
        }
        var (status, body, type) = (r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3));
        await r.DisposeAsync();
        ctx.Response.StatusCode = status;
        if (type is not null) ctx.Response.ContentType = type;
        ctx.Response.Headers["Idempotent-Replayed"] = "true";
        await ctx.Response.WriteAsync(body, ctx.RequestAborted);
    }
}
