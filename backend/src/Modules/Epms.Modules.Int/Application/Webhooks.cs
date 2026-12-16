using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Epms.Modules.Int.Application;

public sealed record WebhookDto(Guid Id, string Url, IReadOnlyList<string> Events, bool Active, DateTimeOffset CreatedAt, int Delivered14d, int Failed14d,
    double? SuccessRate, DateTimeOffset? LastDeliveryAt);

public sealed record WebhookSecretDto(WebhookDto Webhook, string Secret);

public sealed record WebhookList(IReadOnlyList<WebhookDto> Items, IReadOnlyList<string> Catalogue);

public sealed record WebhookRequest(string? Url, IReadOnlyList<string>? Events, bool? Active);

public sealed record DeliveryDto(Guid Id, Guid EventId, string EventType, int Attempt, string Status, int? HttpStatus, int? LatencyMs, DateTimeOffset CreatedAt,
    DateTimeOffset? DeliveredAt, DateTimeOffset? NextAttemptAt, string? LastError);

public sealed record DayStat(string Date, int Delivered, int Failed);

/// <summary>API-06 management: subscriptions (HTTPS, SSRF-guarded, secret shown once), deliveries, replay, test and the 14-day chart.</summary>
internal sealed class WebhookService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, SecretBox secrets,
    IOutboundHttp outbound, DbSession session, ITenantContext tenant, WebhookQueue queue)
{
    public async Task<WebhookList> ListAsync(CancellationToken ct)
    {
        access.RequireManage();
        var subs = await db.Webhooks.AsNoTracking().Where(w => w.DeletedAt == null).OrderBy(w => w.CreatedAt).ToListAsync(ct);
        var stats = await StatsBySubscriptionAsync(ct);
        return new WebhookList(subs.Select(s => ToDto(s, stats)).ToList(), WebhookCatalogue.Events);
    }

    public async Task<WebhookSecretDto> CreateAsync(WebhookRequest body, CancellationToken ct)
    {
        access.RequireManage();
        var (url, events) = await ValidateAsync(body.Url, body.Events, ct);
        var secret = Credentials.NewSecret(Credentials.WebhookSecretPrefix);
        var now = clock.UtcNow;
        var sub = new WebhookSubscription
        {
            Id = Guid.CreateVersion7(), Url = url, Events = events, SecretEnc = await secrets.SealOneAsync(secret, ct), Active = body.Active ?? true,
            CreatedBy = access.MeOrNull, CreatedAt = now, UpdatedAt = now,
        };
        await uow.ExecuteAsync(_ =>
        {
            db.Webhooks.Add(sub);
            audit.Record("int.webhook.created", "int.webhook", sub.Id.ToString(), after: new { sub.Url, sub.Events, sub.Active });
            return Task.CompletedTask;
        }, ct);
        return new WebhookSecretDto(ToDto(sub, new Dictionary<Guid, SubStats>()), secret);
    }

    public async Task<WebhookDto> PatchAsync(Guid id, WebhookRequest body, CancellationToken ct)
    {
        access.RequireManage();
        var sub = await uow.ExecuteAsync(async c =>
        {
            var s = await Find(id, c);
            var before = new { s.Url, s.Events, s.Active };
            if (body.Url is not null || body.Events is not null)
            {
                var (url, events) = await ValidateAsync(body.Url ?? s.Url, body.Events ?? s.Events, c);
                (s.Url, s.Events) = (url, events);
            }
            if (body.Active is { } a) s.Active = a;
            s.UpdatedAt = clock.UtcNow;
            audit.Record("int.webhook.updated", "int.webhook", s.Id.ToString(), before, new { s.Url, s.Events, s.Active });
            return s;
        }, ct);
        return ToDto(sub, await StatsBySubscriptionAsync(ct));
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        await uow.ExecuteAsync(async c =>
        {
            var s = await Find(id, c);
            s.DeletedAt = clock.UtcNow;
            s.Active = false;
            // Pending retries stop: nothing is sent to a deleted subscription.
            await db.Deliveries.Where(d => d.SubscriptionId == id && (d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Failed))
                .ExecuteUpdateAsync(x => x.SetProperty(d => d.Status, DeliveryStatus.Dead).SetProperty(d => d.NextAttemptAt, (DateTimeOffset?)null)
                    .SetProperty(d => d.LastError, "subscription_deleted"), c);
            audit.Record("int.webhook.deleted", "int.webhook", s.Id.ToString(), before: new { s.Url, s.Events });
        }, ct);
    }

    public async Task<WebhookSecretDto> RotateSecretAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        var secret = Credentials.NewSecret(Credentials.WebhookSecretPrefix);
        var sub = await uow.ExecuteAsync(async c =>
        {
            var s = await Find(id, c);
            s.SecretEnc = await secrets.SealOneAsync(secret, c);
            s.UpdatedAt = clock.UtcNow;
            audit.Record("int.webhook.secret_rotated", "int.webhook", s.Id.ToString());
            return s;
        }, ct);
        return new WebhookSecretDto(ToDto(sub, await StatsBySubscriptionAsync(ct)), secret);
    }

    public async Task<Page<DeliveryDto>> DeliveriesAsync(Guid id, string? status, string? cursor, int? limit, CancellationToken ct)
    {
        access.RequireManage();
        await Find(id, ct);
        var take = Cursor.Limit(limit);
        var after = Cursor.Decode<DeliveryCursor>(cursor);
        var q = db.Deliveries.AsNoTracking().Where(d => d.SubscriptionId == id);
        if (!string.IsNullOrEmpty(status)) q = q.Where(d => d.Status == status);
        if (after is not null) q = q.Where(d => d.CreatedAt < after.At || (d.CreatedAt == after.At && d.Id.CompareTo(after.Id) < 0));
        var rows = await q.OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id).Take(take + 1).ToListAsync(ct);
        var next = rows.Count > take ? Cursor.Encode(new DeliveryCursor(rows[take - 1].CreatedAt, rows[take - 1].Id)) : null;
        return new Page<DeliveryDto>(rows.Take(take).Select(ToDto).ToList(), next);
    }

    private sealed record DeliveryCursor(DateTimeOffset At, Guid Id);

    /// <summary>Re-queues failed and dead deliveries (since a time): a new window and attempt number, the same event id (receivers dedupe).</summary>
    public async Task<int> ReplayAsync(Guid id, string? status, DateTimeOffset? since, CancellationToken ct)
    {
        access.RequireManage();
        var statuses = status switch
        {
            null or "" or "failed" => new[] { DeliveryStatus.Failed, DeliveryStatus.Dead },
            DeliveryStatus.Dead => [DeliveryStatus.Dead],
            DeliveryStatus.Delivered => [DeliveryStatus.Delivered],
            _ => throw new ValidationFailedException(new Dictionary<string, string[]> { ["status"] = ["invalid"] }),
        };
        var ids = await uow.ExecuteAsync(async c =>
        {
            var s = await Find(id, c);
            if (!s.Active) throw new ConflictException("webhook_inactive");
            var q = db.Deliveries.Where(d => d.SubscriptionId == id && statuses.Contains(d.Status));
            if (since is { } from) q = q.Where(d => d.CreatedAt >= from);
            var rows = await q.OrderBy(d => d.CreatedAt).Take(10_000).ToListAsync(c);
            foreach (var d in rows) Requeue(d);
            audit.Record("int.webhook.replayed", "int.webhook", s.Id.ToString(), after: new { count = rows.Count, statuses, since });
            return rows.Select(d => (d.Id, d.Attempt)).ToList();
        }, ct);
        foreach (var (deliveryId, attempt) in ids) queue.Enqueue(deliveryId, attempt);
        return ids.Count;
    }

    public async Task<DeliveryDto> ReplayOneAsync(Guid deliveryId, CancellationToken ct)
    {
        access.RequireManage();
        var d = await uow.ExecuteAsync(async c =>
        {
            var row = await db.Deliveries.FirstOrDefaultAsync(x => x.Id == deliveryId, c) ?? throw new NotFoundException("delivery_not_found");
            var s = await Find(row.SubscriptionId, c);
            if (!s.Active) throw new ConflictException("webhook_inactive");
            Requeue(row);
            audit.Record("int.webhook.replayed", "int.webhook", s.Id.ToString(), after: new { delivery = row.Id, row.EventId });
            return row;
        }, ct);
        queue.Enqueue(d.Id, d.Attempt);
        return ToDto(d);
    }

    /// <summary>Sends a <c>webhook.test</c> event now (same signing and retry rules).</summary>
    public async Task<DeliveryDto> TestAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        var s = await Find(id, ct);
        var d = await uow.ExecuteAsync(async c =>
        {
            var row = WebhookFanout.NewDelivery(s.Id, Guid.CreateVersion7(), WebhookCatalogue.Ping, clock.UtcNow, tenant.Tenant!.Slug,
                new JsonObject { ["message"] = "Test delivery from EPMS" }, clock.UtcNow);
            db.Deliveries.Add(row);
            await Task.CompletedTask;
            return row;
        }, ct);
        queue.Enqueue(d.Id, d.Attempt);
        return ToDto(d);
    }

    public async Task<IReadOnlyList<DayStat>> StatsAsync(int? days, CancellationToken ct)
    {
        access.RequireManage();
        var n = Math.Clamp(days ?? 14, 1, 90);
        var tz = tenant.Tenant?.TimeZone ?? "UTC";
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT (a.at AT TIME ZONE $1)::date AS day,
                   count(*) FILTER (WHERE a.http_status BETWEEN 200 AND 299),
                   count(*) FILTER (WHERE a.http_status IS NULL OR a.http_status NOT BETWEEN 200 AND 299)
            FROM int.webhook_attempt a
            WHERE a.at >= $2
            GROUP BY 1
            """, conn, session.Transaction);
        var todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var z) ? z : TimeZoneInfo.Utc).DateTime);
        var first = todayLocal.AddDays(1 - n);
        cmd.Parameters.Add(new NpgsqlParameter { Value = tz });
        cmd.Parameters.Add(new NpgsqlParameter { Value = clock.UtcNow.AddDays(-n - 1) });
        var found = new Dictionary<DateOnly, (int, int)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) found[DateOnly.FromDateTime(r.GetDateTime(0))] = ((int)r.GetInt64(1), (int)r.GetInt64(2));
        return Enumerable.Range(0, n).Select(i => first.AddDays(i))
            .Select(d => new DayStat(d.ToString("yyyy-MM-dd"), found.GetValueOrDefault(d).Item1, found.GetValueOrDefault(d).Item2)).ToList();
    }

    private void Requeue(WebhookDelivery d)
    {
        d.Status = DeliveryStatus.Pending;
        d.NextAttemptAt = clock.UtcNow;
        d.WindowStartedAt = clock.UtcNow;
        d.LastError = null;
        d.UpdatedAt = clock.UtcNow;
    }

    private async Task<WebhookSubscription> Find(Guid id, CancellationToken ct) =>
        await db.Webhooks.FirstOrDefaultAsync(w => w.Id == id && w.DeletedAt == null, ct) ?? throw new NotFoundException("webhook_not_found");

    private async Task<(string Url, string[] Events)> ValidateAsync(string? url, IReadOnlyList<string>? events, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (await outbound.CheckUrlAsync(url, ct) is { } code) errors["url"] = [code];
        var list = (events ?? []).Select(e => e.Trim()).Where(e => e.Length > 0).Distinct().ToArray();
        if (list.Length == 0 || list.Any(e => !WebhookCatalogue.IsValidPattern(e))) errors["events"] = ["invalid_event"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        return (url!.Trim(), list);
    }

    private sealed record SubStats(int Delivered, int Failed, int Final, DateTimeOffset? Last);

    private async Task<IReadOnlyDictionary<Guid, SubStats>> StatsBySubscriptionAsync(CancellationToken ct)
    {
        var since = clock.UtcNow.AddDays(-14);
        var rows = await db.Deliveries.AsNoTracking().Where(d => d.CreatedAt >= since)
            .GroupBy(d => d.SubscriptionId)
            .Select(g => new
            {
                g.Key,
                Delivered = g.Count(d => d.Status == DeliveryStatus.Delivered),
                Failed = g.Count(d => d.Status == DeliveryStatus.Failed || d.Status == DeliveryStatus.Dead),
                Last = g.Max(d => (DateTimeOffset?)d.DeliveredAt),
            }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Key, r => new SubStats(r.Delivered, r.Failed, r.Delivered + r.Failed, r.Last));
    }

    private static WebhookDto ToDto(WebhookSubscription s, IReadOnlyDictionary<Guid, SubStats> stats)
    {
        var st = stats.GetValueOrDefault(s.Id);
        double? rate = st is { Final: > 0 } ? Math.Round(100.0 * st.Delivered / st.Final, 1) : null;
        return new WebhookDto(s.Id, s.Url, s.Events, s.Active, s.CreatedAt, st?.Delivered ?? 0, st?.Failed ?? 0, rate, st?.Last);
    }

    internal static DeliveryDto ToDto(WebhookDelivery d) =>
        new(d.Id, d.EventId, d.EventType, d.Attempt, d.Status, d.HttpStatus, d.LatencyMs, d.CreatedAt, d.DeliveredAt, d.NextAttemptAt, d.LastError);
}

/// <summary>Queues delivery jobs after the surrounding transaction commits (a rollback sends nothing).</summary>
internal sealed class WebhookQueue(IJobScheduler jobs, ITenantContext tenant, IUnitOfWork uow)
{
    public void Enqueue(Guid deliveryId, int attempt) =>
        uow.AfterCommit(() => jobs.EnqueueForTenant<WebhookDeliverJob>(tenant.TenantId, $"wh:{deliveryId}:{attempt}:{Guid.NewGuid():N}",
            new WebhookDeliverJob.Args(deliveryId)));

    public void Schedule(Guid deliveryId, int attempt, TimeSpan delay) =>
        uow.AfterCommit(() => jobs.ScheduleForTenant<WebhookDeliverJob>(tenant.TenantId, $"wh:{deliveryId}:{attempt}", delay,
            new WebhookDeliverJob.Args(deliveryId)));
}

/// <summary>
/// Turns a catalogue event into one delivery per matching active subscription (SDC-07: the (subscription, event) pair is unique, so a redelivered
/// integration event adds nothing). Payloads carry ids and minimal fields only, never document content (SDC-13).
/// </summary>
internal sealed class WebhookFanout(IntDbContext db, IClock clock, ITenantContext tenant, WebhookQueue queue)
{
    public async Task PublishAsync(string eventType, Guid eventId, DateTimeOffset occurredAt, JsonObject data, CancellationToken ct)
    {
        var subs = await db.Webhooks.AsNoTracking().Where(w => w.Active && w.DeletedAt == null).ToListAsync(ct);
        var matching = subs.Where(s => s.Events.Any(p => WebhookCatalogue.Matches(p, eventType))).Select(s => s.Id).ToList();
        if (matching.Count == 0) return;
        var existing = await db.Deliveries.AsNoTracking().Where(d => d.EventId == eventId && matching.Contains(d.SubscriptionId))
            .Select(d => d.SubscriptionId).ToListAsync(ct);
        foreach (var subId in matching.Except(existing))
        {
            var d = NewDelivery(subId, eventId, eventType, occurredAt, tenant.Tenant!.Slug, (JsonObject)data.DeepClone(), clock.UtcNow);
            db.Deliveries.Add(d);
            queue.Enqueue(d.Id, d.Attempt);
        }
    }

    public static WebhookDelivery NewDelivery(Guid subscriptionId, Guid eventId, string eventType, DateTimeOffset occurredAt, string tenantSlug, JsonObject data,
        DateTimeOffset now)
    {
        var envelope = new JsonObject
        {
            ["id"] = eventId, ["type"] = eventType, ["occurredAt"] = occurredAt.ToUniversalTime().ToString("O"), ["tenant"] = tenantSlug, ["data"] = data,
        };
        var payload = envelope.ToJsonString();
        return new WebhookDelivery
        {
            Id = Guid.CreateVersion7(), SubscriptionId = subscriptionId, EventId = eventId, EventType = eventType, OccurredAt = occurredAt, Payload = payload,
            PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload)), Attempt = 0, Status = DeliveryStatus.Pending, NextAttemptAt = now,
            WindowStartedAt = now, CreatedAt = now, UpdatedAt = now,
        };
    }
}

/// <summary>
/// Sends one delivery: claims it (attempt + 1, so two workers never send the same attempt), signs the exact body with the subscription secret,
/// POSTs through the outbound guard (no redirects, SSRF checks at connect time), records the attempt and schedules the next retry or marks it dead
/// after the 24-hour window. Response bodies are never stored; secrets are never logged.
/// </summary>
internal sealed class WebhookDeliverJob(IntDbContext db, IUnitOfWork uow, IClock clock, SecretBox secrets, IOutboundHttp outbound, WebhookQueue queue,
    ILogger<WebhookDeliverJob> logger) : ITenantJob
{
    public sealed record Args(Guid DeliveryId);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<Args>() ?? throw new InvalidOperationException("Missing args.");
        await DeliverAsync(args.DeliveryId, ct);
    }

    internal async Task DeliverAsync(Guid deliveryId, CancellationToken ct)
    {
        var d = await db.Deliveries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deliveryId, ct);
        if (d is null || d.Status is DeliveryStatus.Delivered or DeliveryStatus.Dead) return;
        if (d.NextAttemptAt is { } due && due > clock.UtcNow.AddSeconds(5)) return; // not due yet: its scheduled job or the sweep sends it
        var sub = await db.Webhooks.AsNoTracking().FirstOrDefaultAsync(w => w.Id == d.SubscriptionId, ct);
        if (sub is null || !sub.Active || sub.DeletedAt is not null) return;

        var attempt = d.Attempt + 1;
        var claimed = await db.Deliveries
            .Where(x => x.Id == d.Id && x.Attempt == d.Attempt && (x.Status == DeliveryStatus.Pending || x.Status == DeliveryStatus.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Attempt, attempt).SetProperty(x => x.UpdatedAt, clock.UtcNow), ct);
        if (claimed == 0) return;

        int? status = null;
        string? error = null;
        var sw = Stopwatch.StartNew();
        try
        {
            var secret = await secrets.OpenOneAsync(sub.SecretEnc, ct);
            using var http = await outbound.ClientAsync(ct, TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Post, sub.Url) { Content = new StringContent(d.Payload, Encoding.UTF8, "application/json") };
            req.Headers.TryAddWithoutValidation(WebhookSignature.Header, WebhookSignature.Sign(secret, clock.UtcNow.ToUnixTimeSeconds(), d.Payload));
            req.Headers.TryAddWithoutValidation(WebhookSignature.EventIdHeader, d.EventId.ToString());
            req.Headers.TryAddWithoutValidation(WebhookSignature.AttemptHeader, attempt.ToString(System.Globalization.CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation("EPMS-Event-Type", d.EventType);
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            status = (int)res.StatusCode;
            if (status is < 200 or > 299) error = $"http_{status}";
        }
        catch (OutboundBlockedException e) { error = e.Code; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { error = "timeout"; }
        catch (HttpRequestException e) { error = e.HttpRequestError == HttpRequestError.Unknown ? "connection_failed" : e.HttpRequestError.ToString(); }
        sw.Stop();
        var latency = (int)Math.Min(sw.ElapsedMilliseconds, int.MaxValue);

        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Deliveries.FirstAsync(x => x.Id == d.Id, c);
            var now = clock.UtcNow;
            db.Attempts.Add(new WebhookAttempt { Id = Guid.CreateVersion7(), DeliveryId = row.Id, Attempt = attempt, At = now, HttpStatus = status, LatencyMs = latency, Error = error });
            (row.HttpStatus, row.LatencyMs, row.UpdatedAt) = (status, latency, now);
            if (error is null)
            {
                (row.Status, row.DeliveredAt, row.NextAttemptAt, row.LastError) = (DeliveryStatus.Delivered, now, null, null);
                return;
            }
            row.LastError = error;
            var inWindow = await db.Attempts.CountAsync(a => a.DeliveryId == row.Id && a.At >= row.WindowStartedAt, c) + 1;
            var next = WebhookBackoff.Next(row.WindowStartedAt, inWindow, now);
            if (next is null) (row.Status, row.NextAttemptAt) = (DeliveryStatus.Dead, null);
            else
            {
                (row.Status, row.NextAttemptAt) = (DeliveryStatus.Failed, next);
                queue.Schedule(row.Id, attempt, next.Value - now);
            }
        }, ct);
        if (error is not null) logger.LogInformation("Webhook delivery {Delivery} attempt {Attempt} failed: {Error}", d.Id, attempt, error);
    }
}

/// <summary>Every 5 minutes: sends deliveries whose retry time has passed (a lost scheduled job never strands a delivery).</summary>
internal sealed class WebhookSweepJob(IntDbContext db, IClock clock, WebhookQueue queue, IUnitOfWork uow) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var due = await db.Deliveries.AsNoTracking()
            .Where(d => (d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Failed) && d.NextAttemptAt != null && d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt).Take(500).Select(d => new { d.Id, d.Attempt }).ToListAsync(ct);
        await uow.ExecuteAsync(_ =>
        {
            foreach (var d in due) queue.Enqueue(d.Id, d.Attempt);
            return Task.CompletedTask;
        }, ct);
    }
}
