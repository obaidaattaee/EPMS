using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Kernel.Events;

/// <summary>Names an integration event: "&lt;Module&gt;.&lt;Entity&gt;&lt;PastTense&gt;" (doc 12 §3.6, doc 14).</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class IntegrationEventAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Base for integration events. Payload holds IDs and minimal fields, never document content.</summary>
public abstract record IntegrationEvent
{
    public Guid EventId { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;

    public static string NameOf(Type t) =>
        t.GetCustomAttribute<IntegrationEventAttribute>()?.Name
        ?? throw new InvalidOperationException($"{t.Name} needs [IntegrationEvent(\"Module.EntityVerbed\")].");
}

/// <summary>Handlers must be idempotent; the kernel adds inbox de-duplication on top (SDC-07).</summary>
public interface IIntegrationEventHandler<in TEvent> where TEvent : IntegrationEvent
{
    Task HandleAsync(TEvent evt, CancellationToken ct);
}

/// <summary>Publishes an integration event in the same transaction as the business change.</summary>
public interface IOutbox
{
    void Publish<TEvent>(TEvent evt) where TEvent : IntegrationEvent;
}

/// <summary>Maps event names to CLR types and handler types. Filled at startup from module registrations.</summary>
public sealed class EventRegistry
{
    private readonly Dictionary<string, Type> _events = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Type>> _handlers = new(StringComparer.Ordinal);

    public void AddHandler(Type eventType, Type handlerType)
    {
        var name = IntegrationEvent.NameOf(eventType);
        _events[name] = eventType;
        if (!_handlers.TryGetValue(name, out var list)) _handlers[name] = list = [];
        if (!list.Contains(handlerType)) list.Add(handlerType);
    }

    public IEnumerable<Type> AllHandlerTypes => _handlers.Values.SelectMany(h => h).Distinct();

    public Type? EventType(string name) => _events.GetValueOrDefault(name);
    public IReadOnlyList<Type> HandlersFor(string name) => _handlers.TryGetValue(name, out var l) ? l : [];
    public Type? Handler(string handlerName) =>
        _handlers.Values.SelectMany(h => h).FirstOrDefault(h => h.FullName == handlerName);
}

internal sealed class Outbox(DbSession session, ITenantContext tenant) : IOutbox, IPreCommitHook, IRollbackAware
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly List<(Guid Id, string Type, string Payload, DateTimeOffset At)> _pending = [];
    public int Order => 200;

    public void Publish<TEvent>(TEvent evt) where TEvent : IntegrationEvent
    {
        if (session.Transaction is null)
            throw new InvalidOperationException("Integration events must be published inside a unit of work.");
        _ = tenant.TenantId;
        _pending.Add((evt.EventId, IntegrationEvent.NameOf(typeof(TEvent)), JsonSerializer.Serialize(evt, Json), evt.OccurredAt));
    }

    public async Task BeforeCommitAsync(NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        foreach (var m in _pending)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO kernel.outbox_message (id, tenant_id, type, payload, trace_parent, occurred_at)
                VALUES ($1, $2, $3, $4::jsonb, $5, $6)
                """, connection, tx);
            cmd.Parameters.Add(new NpgsqlParameter { Value = m.Id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = m.Type });
            cmd.Parameters.Add(new NpgsqlParameter { Value = m.Payload, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)Activity.Current?.Id ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = m.At });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        _pending.Clear();
    }

    public void OnRollback() => _pending.Clear();
}

/// <summary>Creates a DI scope bound to one tenant, for workers and jobs.</summary>
public interface ITenantScopeFactory
{
    Task<AsyncServiceScope> CreateAsync(Guid tenantId, string actor, CancellationToken ct);
}

internal sealed class TenantScopeFactory(IServiceScopeFactory scopes, ITenantDirectoryReader directory) : ITenantScopeFactory
{
    public async Task<AsyncServiceScope> CreateAsync(Guid tenantId, string actor, CancellationToken ct)
    {
        var tenant = await directory.FindByIdAsync(tenantId, ct) ?? throw new InvalidOperationException($"Tenant {tenantId} not found.");
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
        scope.ServiceProvider.GetRequiredService<Security.CurrentUser>().AsSystem(actor);
        return scope;
    }
}

/// <summary>
/// Worker loop: per tenant, claims pending outbox rows (SKIP LOCKED), enqueues one Hangfire job per handler,
/// marks the row processed. A crash between enqueue and mark re-enqueues; inbox de-dup absorbs the duplicate.
/// </summary>
internal sealed class OutboxDispatcher(
    ITenantScopeFactory scopes, ITenantDirectoryReader directory, EventRegistry registry,
    IBackgroundJobClient jobs, ILogger<OutboxDispatcher> logger) : BackgroundService
{
    internal static readonly ActivitySource Source = new("Epms.Outbox");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var total = 0;
                foreach (var t in await directory.ListActiveAsync(stoppingToken))
                    total += await DispatchTenantAsync(t.Id, stoppingToken);
                if (total == 0) await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatch failed");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    internal async Task<int> DispatchTenantAsync(Guid tenantId, CancellationToken ct)
    {
        await using var scope = await scopes.CreateAsync(tenantId, "outbox", ct);
        var session = scope.ServiceProvider.GetRequiredService<DbSession>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        return await uow.ExecuteAsync(async c =>
        {
            var rows = new List<(Guid Id, string Type, string? TraceParent, double LagSeconds)>();
            await using (var cmd = new NpgsqlCommand("""
                SELECT id, type, trace_parent, extract(epoch FROM now() - occurred_at)::float8 FROM kernel.outbox_message
                WHERE processed_at IS NULL ORDER BY occurred_at LIMIT 100 FOR UPDATE SKIP LOCKED
                """, session.Connection, session.Transaction))
            await using (var r = await cmd.ExecuteReaderAsync(c))
                while (await r.ReadAsync(c)) rows.Add((r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDouble(3)));

            foreach (var (id, type, traceParent, lag) in rows)
            {
                using var activity = Source.StartActivity($"outbox dispatch {type}", ActivityKind.Producer,
                    traceParent ?? default(string));
                activity?.SetTag("tenant.id", tenantId.ToString());
                activity?.SetTag("module", type.Split('.')[0].ToLowerInvariant());
                Telemetry.KernelMetrics.OutboxLag.Record(Math.Max(0, lag),
                    new KeyValuePair<string, object?>("tenant.id", tenantId.ToString()),
                    new KeyValuePair<string, object?>("module", type.Split('.')[0].ToLowerInvariant()));
                foreach (var handler in registry.HandlersFor(type))
                    jobs.Create(Job.FromExpression<EventHandlerJob>(j => j.RunAsync(tenantId, id, handler.FullName!, CancellationToken.None)),
                        new EnqueuedState());
                await using var mark = new NpgsqlCommand(
                    "UPDATE kernel.outbox_message SET processed_at = now(), attempts = attempts + 1 WHERE id = $1",
                    session.Connection, session.Transaction);
                mark.Parameters.Add(new NpgsqlParameter { Value = id });
                await mark.ExecuteNonQueryAsync(c);
            }
            return rows.Count;
        }, ct);
    }
}

/// <summary>
/// Runs one handler for one message, exactly once in effect: inbox_dedup insert + handler effects share a transaction.
/// Hangfire retries failures with exponential backoff (10 attempts); after that the job stays Failed (parked)
/// in the Hangfire dashboard and raises an alert via the failed-jobs metric.
/// </summary>
public sealed class EventHandlerJob(ITenantScopeFactory scopes, EventRegistry registry, ILogger<EventHandlerJob> logger)
{
    [AutomaticRetry(Attempts = 10, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    public async Task RunAsync(Guid tenantId, Guid messageId, string handlerName, CancellationToken ct)
    {
        await using var scope = await scopes.CreateAsync(tenantId, "event-handler", ct);
        var sp = scope.ServiceProvider;
        var session = sp.GetRequiredService<DbSession>();
        var uow = sp.GetRequiredService<IUnitOfWork>();

        await uow.ExecuteAsync(async c =>
        {
            string type, payload;
            string? traceParent;
            await using (var load = new NpgsqlCommand("SELECT type, payload::text, trace_parent FROM kernel.outbox_message WHERE id = $1",
                             session.Connection, session.Transaction))
            {
                load.Parameters.Add(new NpgsqlParameter { Value = messageId });
                await using var r = await load.ExecuteReaderAsync(c);
                if (!await r.ReadAsync(c)) { logger.LogWarning("Outbox message {MessageId} not found", messageId); return; }
                (type, payload, traceParent) = (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
            }

            await using (var dedup = new NpgsqlCommand(
                             "INSERT INTO kernel.inbox_dedup (handler, message_id) VALUES ($1, $2) ON CONFLICT DO NOTHING",
                             session.Connection, session.Transaction))
            {
                dedup.Parameters.Add(new NpgsqlParameter { Value = handlerName });
                dedup.Parameters.Add(new NpgsqlParameter { Value = messageId });
                if (await dedup.ExecuteNonQueryAsync(c) == 0) return; // already handled
            }

            var eventType = registry.EventType(type) ?? throw new InvalidOperationException($"Unknown event {type}");
            var handlerType = registry.Handler(handlerName) ?? throw new InvalidOperationException($"Unknown handler {handlerName}");
            var evt = JsonSerializer.Deserialize(payload, eventType, Outbox.Json)!;
            var handler = sp.GetRequiredService(handlerType);
            // Continue the trace of the request that published the event (HTTP → handler → SQL → outbox → worker).
            using var activity = OutboxDispatcher.Source.StartActivity($"handle {type}", ActivityKind.Consumer,
                traceParent ?? default(string));
            activity?.SetTag("tenant.id", tenantId.ToString());
            activity?.SetTag("module", handlerType.Namespace?.Split('.').ElementAtOrDefault(2)?.ToLowerInvariant());
            var method = handlerType.GetMethod("HandleAsync", [eventType, typeof(CancellationToken)])!;
            await (Task)method.Invoke(handler, [evt, c])!;
        }, ct);
    }
}

/// <summary>A background job that runs inside one tenant's scope.</summary>
public interface ITenantJob
{
    Task RunAsync(TenantJobContext context, CancellationToken ct);
}

public sealed record TenantJobContext(Guid TenantId, string IdempotencyKey, string? Args)
{
    public T? ArgsAs<T>() => Args is null ? default : JsonSerializer.Deserialize<T>(Args, Outbox.Json);
}

/// <summary>Hangfire wrapper (ARC-02): idempotency keys, per-tenant fan-out, tenant time zone.</summary>
public interface IJobScheduler
{
    /// <summary>Enqueues a job for one tenant. A completed key never runs again.</summary>
    string EnqueueForTenant<TJob>(Guid tenantId, string idempotencyKey, object? args = null) where TJob : ITenantJob;

    /// <summary>Like <see cref="EnqueueForTenant{TJob}"/>, but runs after a delay (trailing debounce: put the time window in the key).</summary>
    string ScheduleForTenant<TJob>(Guid tenantId, string idempotencyKey, TimeSpan delay, object? args = null) where TJob : ITenantJob;

    /// <summary>Registers a recurring job that runs once per active tenant, on the cron in that tenant's time zone.</summary>
    void RecurringPerTenant<TJob>(string jobId, string cron) where TJob : ITenantJob;
}

internal sealed class RecurringJobRegistry
{
    public List<(string JobId, string Cron, Type JobType)> Items { get; } = [];
}

internal sealed class JobScheduler(IBackgroundJobClient client, RecurringJobRegistry recurring) : IJobScheduler
{
    public string EnqueueForTenant<TJob>(Guid tenantId, string idempotencyKey, object? args = null) where TJob : ITenantJob
    {
        var json = args is null ? null : JsonSerializer.Serialize(args, Outbox.Json);
        var typeName = typeof(TJob).AssemblyQualifiedName!;
        return client.Create(Job.FromExpression<TenantJobRunner>(r => r.RunAsync(typeName, tenantId, idempotencyKey, json, CancellationToken.None)),
            new EnqueuedState());
    }

    public string ScheduleForTenant<TJob>(Guid tenantId, string idempotencyKey, TimeSpan delay, object? args = null) where TJob : ITenantJob
    {
        var json = args is null ? null : JsonSerializer.Serialize(args, Outbox.Json);
        var typeName = typeof(TJob).AssemblyQualifiedName!;
        return client.Create(Job.FromExpression<TenantJobRunner>(r => r.RunAsync(typeName, tenantId, idempotencyKey, json, CancellationToken.None)),
            new ScheduledState(delay));
    }

    public void RecurringPerTenant<TJob>(string jobId, string cron) where TJob : ITenantJob
    {
        if (recurring.Items.All(i => i.JobId != jobId)) recurring.Items.Add((jobId, cron, typeof(TJob)));
    }
}

public sealed class TenantJobRunner(ITenantScopeFactory scopes, IClock clock, ILogger<TenantJobRunner> logger)
{
    internal static readonly ActivitySource Source = new("Epms.Jobs");

    [AutomaticRetry(Attempts = 10, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    public async Task RunAsync(string jobTypeName, Guid tenantId, string idempotencyKey, string? args, CancellationToken ct)
    {
        var jobType = Type.GetType(jobTypeName, throwOnError: true)!;
        var handlerName = "job:" + jobType.FullName;
        var dedupId = DeterministicGuid(idempotencyKey);
        await using var scope = await scopes.CreateAsync(tenantId, jobType.Name, ct);
        var session = scope.ServiceProvider.GetRequiredService<DbSession>();
        var conn = await session.OpenAsync(ct);

        await using (var check = new NpgsqlCommand("SELECT 1 FROM kernel.inbox_dedup WHERE handler = $1 AND message_id = $2", conn))
        {
            check.Parameters.Add(new NpgsqlParameter { Value = handlerName });
            check.Parameters.Add(new NpgsqlParameter { Value = dedupId });
            if (await check.ExecuteScalarAsync(ct) is not null)
            {
                logger.LogInformation("Job {Job} with key already completed; skipping", jobType.Name);
                return;
            }
        }

        using var activity = Source.StartActivity($"job {jobType.Name}");
        activity?.SetTag("tenant.id", tenantId.ToString());
        activity?.SetTag("module", jobType.Namespace?.Split('.').ElementAtOrDefault(2)?.ToLowerInvariant() ?? "kernel");
        var job = (ITenantJob)ActivatorUtilities.CreateInstance(scope.ServiceProvider, jobType);
        await job.RunAsync(new TenantJobContext(tenantId, idempotencyKey, args), ct);

        await using var done = new NpgsqlCommand(
            "INSERT INTO kernel.inbox_dedup (handler, message_id) VALUES ($1, $2) ON CONFLICT DO NOTHING", conn);
        done.Parameters.Add(new NpgsqlParameter { Value = handlerName });
        done.Parameters.Add(new NpgsqlParameter { Value = dedupId });
        await done.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Entry point for per-tenant recurring jobs; the key is the job id + the tenant-local minute.</summary>
    [AutomaticRetry(Attempts = 3)]
    public async Task RunRecurringAsync(string jobTypeName, Guid tenantId, string jobId, string timeZone, CancellationToken ct)
    {
        // M19: a suspended (or terminating) tenant's recurring jobs are skipped, not queued: after reactivation the next run continues and
        // missed reminders never fire in bulk (SDC-07).
        await using (var probe = await scopes.CreateAsync(tenantId, "recurring-probe", ct))
            if (probe.ServiceProvider.GetRequiredService<ITenantContext>().Tenant is { } t && !TenantStatuses.Usable(t.Status))
            {
                logger.LogInformation("Recurring job {Job} skipped: tenant is {Status}", jobId, t.Status);
                return;
            }
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var z) ? z : TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(clock.UtcNow, tz);
        await RunAsync(jobTypeName, tenantId, $"{jobId}:{local:yyyy-MM-ddTHH:mm}", null, ct);
    }

    internal static Guid DeterministicGuid(string key)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>Keeps one Hangfire recurring job per (definition × active tenant), in the tenant's time zone.</summary>
internal sealed class RecurringJobReconciler(
    RecurringJobRegistry registry, ITenantDirectoryReader directory, IRecurringJobManager manager,
    ILogger<RecurringJobReconciler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var t in await directory.ListActiveAsync(stoppingToken))
                foreach (var (jobId, cron, type) in registry.Items)
                {
                    var tz = TimeZoneInfo.TryFindSystemTimeZoneById(t.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
                    var typeName = type.AssemblyQualifiedName!;
                    var (tenantId, tzId) = (t.Id, t.TimeZone);
                    manager.AddOrUpdate($"{jobId}:{t.Slug}",
                        Job.FromExpression<TenantJobRunner>(r => r.RunRecurringAsync(typeName, tenantId, jobId, tzId, CancellationToken.None)),
                        cron, new RecurringJobOptions { TimeZone = tz });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Recurring job reconciliation failed");
            }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
