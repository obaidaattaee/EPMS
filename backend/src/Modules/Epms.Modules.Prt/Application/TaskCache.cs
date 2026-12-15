using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Tasks;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Prt.Application;

/// <summary>
/// The cached My Tasks feed (M12 §5, G-M12-4): Valkey key <c>t:{tenant}:tasks:{user}:{generation}:{language}:{permissions}</c>, TTL 60 s, so
/// badge refreshes and home loads don't re-run the fan-out over every module. A feed with failed or timed-out sources is never cached.
/// Any successful change in the tenant moves the generation on (<see cref="TaskCacheInvalidation"/>), so the person who acted — and
/// anyone their action gave a task — sees it on the next load; changes made by background jobs show within the TTL.
/// The cache is an optimisation only: when Valkey is unavailable the feed is collected directly.
/// </summary>
internal sealed class CachedTaskFeed(ITaskFeed feed, ITenantCache cache, ILogger<CachedTaskFeed> logger)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan GenerationTtl = TimeSpan.FromHours(1);
    public const string GenerationKey = "tasks:gen";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TaskFeedResult> CollectAsync(TaskRequest request, CancellationToken ct)
    {
        string? key = null;
        try
        {
            var generation = await cache.GetAsync(GenerationKey, ct) ?? "0";
            key = $"tasks:{request.UserId:N}:{generation}:{request.Language}:{PermissionsHash(request)}";
            if (await cache.GetAsync(key, ct) is { } hit && JsonSerializer.Deserialize<TaskFeedResult>(hit, Json) is { } cached) return cached;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Task feed cache unavailable; collecting directly");
            key = null;
        }

        var result = await feed.CollectAsync(request, ct);
        if (key is not null && result.Partial.Count == 0)
        {
            try { await cache.SetAsync(key, JsonSerializer.Serialize(result, Json), Ttl, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Task feed cache write failed"); }
        }
        return result;
    }

    /// <summary>Moves the tenant's generation on: every cached feed of the tenant is stale from now.</summary>
    public static Task InvalidateTenantAsync(ITenantCache cache, CancellationToken ct) =>
        cache.SetAsync(GenerationKey, Guid.NewGuid().ToString("N"), GenerationTtl, ct);

    /// <summary>A role change gives a different feed (sources filter by permission), so permissions are part of the key.</summary>
    internal static string PermissionsHash(TaskRequest r)
    {
        var text = string.Join(';', r.Permissions.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Key}={string.Join(',', p.Value.Order(StringComparer.Ordinal))}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}

/// <summary>After every successful API change (POST/PUT/PATCH/DELETE) in a tenant, the cached task feeds of that tenant are invalidated.</summary>
internal sealed class TaskCacheInvalidation : IStartupFilter
{
    public static bool Invalidates(string method, PathString path, int status) =>
        status < 400 && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/v1/kernel/files");

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (ctx, call) =>
        {
            // Before the response leaves: a client that refetches My Tasks right after its change must not get the old feed.
            ctx.Response.OnStarting(async () =>
            {
                if (!Invalidates(ctx.Request.Method, ctx.Request.Path, ctx.Response.StatusCode)) return;
                if (ctx.RequestServices.GetService<ITenantContext>() is not { HasTenant: true }) return;
                try { await CachedTaskFeed.InvalidateTenantAsync(ctx.RequestServices.GetRequiredService<ITenantCache>(), CancellationToken.None); }
                catch (Exception ex)
                {
                    ctx.RequestServices.GetRequiredService<ILogger<TaskCacheInvalidation>>().LogWarning(ex, "Task feed cache invalidation failed");
                }
            });
            await call(ctx);
        });
        next(app);
    };
}
