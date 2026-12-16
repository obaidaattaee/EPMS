using System.Diagnostics;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Kernel.Tasks;

/// <summary>Task types of the unified My Tasks feed (M12 §2). M13, M14 and M16 add theirs.</summary>
public static class TaskTypes
{
    public const string Attest = "attest", Approve = "approve", Review = "review", Exception = "exc", Publish = "publish", InfoRequest = "info_request",
        Case = "case";
    /// <summary>Tab order on My Tasks.</summary>
    public static readonly string[] Order = [Attest, Approve, Review, Exception, Publish, InfoRequest, Case];
}

/// <summary>Task state shown in the Status column; <c>overdue</c> sorts first.</summary>
public static class TaskStatuses
{
    public const string Open = "open", DueSoon = "due_soon", Overdue = "overdue", Paused = "paused";
}

/// <summary>
/// One row of My Tasks (docs/14 <c>ITaskSource</c>). <paramref name="Key"/> is unique across sources (type + object id);
/// <paramref name="Href"/> is an app route; <paramref name="Cta"/> is read | review | decide | publish.
/// </summary>
public sealed record TaskItem(string Key, string Type, Guid ObjectId, string? Code, string TitleEn, string? TitleAr, string? SubEn, string? SubAr,
    DateTimeOffset? Due, string Status, string Icon, string Tone, string Href, string Cta);

/// <summary>
/// Who the feed is for. Sources run outside the request (one DI scope each, as the system), so they must use these values, never the current
/// user: the user id and the caller's effective permissions (SDC-23), plus the interface language.
/// </summary>
public sealed record TaskRequest(Guid UserId, IReadOnlyDictionary<string, IReadOnlySet<string>> Permissions, string Language, DateTimeOffset Now)
{
    public bool Has(string permission) => Permissions.ContainsKey(permission);
    public bool HasScope(string permission, string scope) => Permissions.TryGetValue(permission, out var s) && s.Contains(scope);
}

/// <summary>Extension point (docs/14, M12): each module feeds My Tasks. Return only the user's own tasks.</summary>
public interface ITaskSource
{
    /// <summary>One of <see cref="TaskTypes"/>; also the name reported in <c>partial</c> when the source fails or times out.</summary>
    string Type { get; }
    Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct);
}

/// <param name="Partial">Types of the sources that timed out or failed; the rest of the feed is still returned.</param>
public sealed record TaskFeedResult(IReadOnlyList<TaskItem> Items, IReadOnlyList<string> Partial);

/// <summary>Collects every registered <see cref="ITaskSource"/> in parallel with a per-source timeout (M12 §5).</summary>
public interface ITaskFeed
{
    Task<TaskFeedResult> CollectAsync(TaskRequest request, CancellationToken ct);
}

internal sealed class TaskFeed(IServiceProvider services, IServiceScopeFactory scopes, ITenantContext tenant, IConfiguration config, ILogger<TaskFeed> logger)
    : ITaskFeed
{
    private TimeSpan Timeout => TimeSpan.FromMilliseconds(config.GetValue("Portal:TaskSourceTimeoutMs", 300));

    public async Task<TaskFeedResult> CollectAsync(TaskRequest request, CancellationToken ct)
    {
        // Every source gets its own scope: modules share one database connection per scope, so they can't run in parallel inside the request's.
        var types = services.GetServices<ITaskSource>().Select(s => s.Type).ToList();
        var info = tenant.Tenant ?? throw new TenantMissingException();
        var timeout = Timeout;
        var runs = types.Select((type, i) => RunAsync(i, type, info, request, timeout, ct)).ToList();
        var results = await Task.WhenAll(runs);
        return new TaskFeedResult([.. results.SelectMany(r => r.Items)], [.. results.Where(r => r.Failed).Select(r => r.Type).Distinct()]);
    }

    private async Task<(string Type, IReadOnlyList<TaskItem> Items, bool Failed)> RunAsync(int index, string type, TenantInfo info, TaskRequest request,
        TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var sw = Stopwatch.StartNew();
        var scope = scopes.CreateAsyncScope();
        var detached = false;
        try
        {
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(info);
            scope.ServiceProvider.GetRequiredService<CurrentUser>().AsSystem($"tasks:{type}");
            var source = scope.ServiceProvider.GetServices<ITaskSource>().ElementAt(index);
            var work = source.GetTasksAsync(request, cts.Token);
            // A source that ignores the token still can't hold the page: the wait itself is bounded.
            var done = await Task.WhenAny(work, Task.Delay(timeout, ct));
            if (done != work)
            {
                // Its scope (and database connection) is released once the abandoned call ends, never under it.
                detached = true;
                _ = work.ContinueWith(async t => { _ = t.Exception; await scope.DisposeAsync(); }, TaskScheduler.Default);
                logger.LogWarning("Task source {Type} timed out after {Ms} ms", type, sw.ElapsedMilliseconds);
                return (type, [], true);
            }
            return (type, await work, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Task source {Type} timed out after {Ms} ms", type, sw.ElapsedMilliseconds);
            return (type, [], true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Task source {Type} failed", type);
            return (type, [], true);
        }
        finally
        {
            if (!detached) await scope.DisposeAsync();
        }
    }
}
