using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Domain;
using Epms.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Notifications.Application;

/// <summary>
/// The real <see cref="INotifier"/> (replaces M00's log notifier). It only writes an outbox message in the caller's transaction, so a rollback
/// sends nothing; the fan-out runs after commit (M07-US-10).
/// </summary>
internal sealed class NtfNotifier(IUnitOfWork uow, IOutbox outbox, ICurrentUser me) : INotifier
{
    public async Task RaiseAsync(NotificationRequest request, CancellationToken ct = default)
    {
        var def = NotificationEventCatalog.Find(request.EventKey) ?? throw new InvalidOperationException($"Unknown notification event '{request.EventKey}'.");
        if (request.RecipientUserIds.Count == 0) return;
        var evt = new NotificationRaised(def.Key, request.RecipientUserIds.Distinct().ToList(), request.Object?.Type, request.Object?.Id, request.Object?.Action,
            request.Placeholders ?? new Dictionary<string, string>(), request.DedupKey, Guid.TryParse(me.UserId, out var actor) ? actor : null);
        if (uow.InTransaction) outbox.Publish(evt);
        else await uow.ExecuteAsync(_ => { outbox.Publish(evt); return Task.CompletedTask; }, ct);
    }
}

/// <summary>Loads what rendering needs once per tenant scope: templates in force, tenant look, enabled channels.</summary>
internal sealed class RenderContext(NtfDbContext db, ITenantContext tenant, IBranding branding, DeepLinkBuilder links, IEnumerable<INotificationObjectSource> sources,
    ChannelRegistry channels)
{
    private TenantLook? _look;
    private readonly Dictionary<(string, string), TemplateText> _templates = [];

    public async Task<TenantLook> LookAsync(CancellationToken ct)
    {
        if (_look is not null) return _look;
        var b = await branding.GetAsync(ct);
        var t = tenant.Tenant!;
        return _look = new TenantLook(t.NameEn, t.NameAr, b.PrimaryColor, null);
    }

    /// <summary>The newest tenant version, else the platform default.</summary>
    public async Task<TemplateText> TemplateAsync(string eventKey, string channel, CancellationToken ct)
    {
        if (_templates.TryGetValue((eventKey, channel), out var cached)) return cached;
        var t = await db.Templates.AsNoTracking().Where(x => x.EventKey == eventKey && x.Channel == channel).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        return _templates[(eventKey, channel)] = t is null ? DefaultTemplates.For(eventKey, channel) : new TemplateText(t.SubjectEn, t.SubjectAr, t.BodyEn, t.BodyAr);
    }

    public INotificationObjectSource? Source(string? type) => type is null ? null : sources.FirstOrDefault(s => s.ObjectType == type);
    public string Link(string? type, string? id, string? action) => type is null || id is null ? links.Base() + "/notifications" : links.For(new NotificationObject(type, id, action));
    public string InboxLink() => links.Base() + "/notifications";
    public string DefaultLanguage => tenant.Tenant?.DefaultLanguage ?? "en";
    public Task<IReadOnlyList<string>> EnabledChannelsAsync(CancellationToken ct) => channels.EnabledAsync(tenant.TenantId, ct);
}

/// <summary>
/// Fan-out after commit: one in-app item per recipient (unique by dedup key, SDC-07) and one delivery per channel the recipient keeps on.
/// Immediate e-mails go to the send job in batches; digest e-mails wait in the day's batch.
/// </summary>
internal sealed class NotificationFanOut(NtfDbContext db, IUnitOfWork uow, IUserDirectory users, RenderContext render, IJobScheduler jobs, ITenantContext tenant,
    IClock clock, ICalendar calendar) : IIntegrationEventHandler<NotificationRaised>
{
    internal const int Chunk = 500;

    public async Task HandleAsync(NotificationRaised evt, CancellationToken ct)
    {
        if (NotificationEventCatalog.Find(evt.EventKey) is null) return;
        if (evt.RecipientUserIds.Count <= Chunk) { await ProcessAsync(evt, ct); return; }
        // Large audiences (a published policy to the whole company): one job per chunk, each in its own transaction, so memory stays bounded,
        // progress is committed as it goes and the workers share the load. The dedup key is fixed here so every chunk uses the same one.
        var tenantId = tenant.TenantId;
        var dedup = evt.DedupKey ?? $"evt:{evt.EventId:N}";
        var index = 0;
        foreach (var ids in evt.RecipientUserIds.Chunk(Chunk))
        {
            var part = evt with { RecipientUserIds = ids, DedupKey = dedup };
            var key = $"ntf.fanout:{evt.EventId:N}:{index++}";
            uow.AfterCommit(() => jobs.EnqueueForTenant<FanOutChunkJob>(tenantId, key, new FanOutChunkJob.Args(part)));
        }
    }

    /// <summary>Fans out to the recipients of <paramref name="evt"/> (in chunks of <see cref="Chunk"/>) in the current unit of work.</summary>
    internal async Task ProcessAsync(NotificationRaised evt, CancellationToken ct)
    {
        var def = NotificationEventCatalog.Find(evt.EventKey);
        if (def is null) return;
        var dedup = evt.DedupKey ?? $"evt:{evt.EventId:N}";
        var look = await render.LookAsync(ct);
        var source = render.Source(evt.ObjectType);
        // Objects without a source (exceptions, campaigns…): the raising module names them (FS-M07-2) instead of the generic sentence.
        var info = source is null ? MessageRenderer.CallerSubject(evt.Placeholders) : evt.ObjectId is null ? null : await source.GetAsync(evt.ObjectId, ct);
        var link = render.Link(evt.ObjectType, evt.ObjectId, evt.ObjectAction);
        var inapp = await render.TemplateAsync(def.Key, NotificationChannels.InApp, ct);
        var enabled = await render.EnabledChannelsAsync(ct);

        foreach (var ids in evt.RecipientUserIds.Chunk(Chunk))
        {
            var existing = (await db.Notifications.AsNoTracking().Where(n => ids.Contains(n.UserId) && n.DedupKey == dedup).Select(n => n.UserId).ToListAsync(ct)).ToHashSet();
            var todo = ids.Where(id => !existing.Contains(id)).ToList();
            if (todo.Count == 0) continue;
            var recipients = (await users.GetManyAsync(todo, ct)).Where(u => u.Status == "active").ToList();
            var prefs = (await db.Preferences.AsNoTracking().Where(p => todo.Contains(p.UserId)).ToListAsync(ct)).ToLookup(p => p.UserId);
            var visible = source is null || evt.ObjectId is null ? new HashSet<Guid>()
                : await source.WhoCanSeeTitleAsync(recipients.Select(u => u.Id).ToList(), evt.ObjectId, ct);
            var immediate = new List<Guid>();

            await uow.ExecuteAsync(async c =>
            {
                var now = clock.UtcNow;
                foreach (var u in recipients)
                {
                    var lang = RecipientLanguage.Resolve(u.PreferredLanguage, render.DefaultLanguage);
                    var canSee = source is null ? info is not null : visible.Contains(u.Id);
                    var recipient = new NotificationRecipient(u.Id, u.NameEn, u.Email, lang);
                    string Title(string l) => Placeholders.RenderText(l == "ar" ? inapp.SubjectAr : inapp.SubjectEn,
                        MessageRenderer.Values(def, recipient with { Name = l == "ar" ? u.NameAr ?? u.NameEn : u.NameEn }, l, look, link, info, canSee, evt.Placeholders)).Trim();
                    var userPrefs = prefs[u.Id].ToList();
                    var inAppChoice = PreferenceRules.Effective(def.Category, NotificationChannels.InApp, userPrefs, def.DefaultChannels);
                    var n = new Notification
                    {
                        Id = Guid.CreateVersion7(), UserId = u.Id, EventKey = def.Key, Category = def.Category, ObjectType = evt.ObjectType, ObjectId = evt.ObjectId,
                        TitleEn = Title("en"), TitleAr = Title("ar"), Icon = def.Icon, Tone = def.Tone, DeepLink = link, CreatedAt = now, DedupKey = dedup,
                        InApp = inAppChoice.Enabled, Data = System.Text.Json.JsonSerializer.Serialize(MessageRenderer.CallerValues(def, evt.Placeholders)),
                    };
                    db.Notifications.Add(n);
                    foreach (var channel in enabled.Where(ch => ch != NotificationChannels.InApp))
                    {
                        var choice = PreferenceRules.Effective(def.Category, channel, userPrefs, def.DefaultChannels);
                        if (!choice.Enabled) continue;
                        if (channel == NotificationChannels.Email && string.IsNullOrWhiteSpace(u.Email)) continue;
                        var frequency = PreferenceRules.FrequencyFor(channel, choice);
                        var d = new Delivery
                        {
                            Id = Guid.CreateVersion7(), NotificationId = n.Id, UserId = u.Id, EventKey = def.Key, Channel = channel, Language = lang,
                            Status = DeliveryStatuses.Queued, Frequency = frequency, CreatedAt = now, UpdatedAt = now,
                        };
                        if (frequency == Frequencies.Digest) d.DigestBatchId = await BatchAsync(u.Id, now, c);
                        else immediate.Add(d.Id);
                        db.Deliveries.Add(d);
                    }
                }
            }, ct);
            // The handler runs inside the event's transaction: enqueue only after commit, so the job sees the deliveries.
            var tenantId = tenant.TenantId;
            foreach (var batch in immediate.Chunk(50))
                uow.AfterCommit(() => jobs.EnqueueForTenant<SendDeliveriesJob>(tenantId, $"ntf.send:{batch[0]:N}:{batch.Length}", new SendArgs([.. batch])));
        }
    }

    private readonly Dictionary<(Guid, DateOnly), Guid> _batches = [];

    private async Task<Guid> BatchAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var day = DigestClock.SendDate(calendar.ToTenantTime(now), calendar.IsWorkingDay);
        if (_batches.TryGetValue((userId, day), out var cached)) return cached;
        // Atomic: two fan-outs for the same user (parallel events) must share one open batch, not race on the unique index.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ntf.digest_batch (id, tenant_id, user_id, scheduled_for) VALUES ({Guid.CreateVersion7()}, {tenant.TenantId}, {userId}, {day})
            ON CONFLICT (tenant_id, user_id, scheduled_for) WHERE sent_at IS NULL DO NOTHING
            """, ct);
        // FOR SHARE: the digest job's claim waits until this transaction commits, so it sees every delivery added here.
        var id = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM ntf.digest_batch
            WHERE tenant_id = {tenant.TenantId} AND user_id = {userId} AND scheduled_for = {day} AND sent_at IS NULL FOR SHARE
            """).FirstAsync(ct);
        return _batches[(userId, day)] = id;
    }
}

public sealed record SendArgs(List<Guid> DeliveryIds);

/// <summary>
/// Sends immediate deliveries (any channel but in-app) and records the outcome. Transient failures retry with back-off up to
/// <see cref="NtfOptions.MaxAttempts"/>; then the delivery is failed and <c>Ntf.Failed</c> is published (NTF-06).
/// </summary>
internal sealed class SendDeliveriesJob(NtfDbContext db, IUnitOfWork uow, IOutbox outbox, IUserDirectory users, RenderContext render, ChannelRegistry channels,
    IJobScheduler jobs, ITenantContext tenant, IClock clock, IOptions<NtfOptions> options, ILogger<SendDeliveriesJob> logger) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<SendArgs>();
        if (args is null) return;
        var deliveries = await db.Deliveries.Where(d => args.DeliveryIds.Contains(d.Id) && d.Status == DeliveryStatuses.Queued && d.Frequency == Frequencies.Immediate)
            .ToListAsync(ct);
        if (deliveries.Count == 0) return;
        var notifications = await db.Notifications.AsNoTracking().Where(n => deliveries.Select(d => d.NotificationId).Contains(n.Id)).ToDictionaryAsync(n => n.Id, ct);
        var people = (await users.GetManyAsync(deliveries.Select(d => d.UserId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var look = await render.LookAsync(ct);
        // NTF-04 is checked again at send time, once per object for the whole batch.
        var visibleByObject = new Dictionary<(string, string), IReadOnlySet<Guid>>();
        foreach (var g in deliveries.Where(d => notifications.ContainsKey(d.NotificationId)).GroupBy(d => notifications[d.NotificationId]).GroupBy(g => (g.Key.ObjectType, g.Key.ObjectId)))
        {
            if (g.Key.ObjectType is not { } type || g.Key.ObjectId is not { } id || render.Source(type) is not { } src) continue;
            visibleByObject[(type, id)] = await src.WhoCanSeeTitleAsync(g.SelectMany(x => x).Select(d => d.UserId).Distinct().ToList(), id, ct);
        }
        var retry = new List<Guid>();
        var failed = new List<NotificationFailed>();

        foreach (var d in deliveries)
        {
            if (!notifications.TryGetValue(d.NotificationId, out var n) || !people.TryGetValue(d.UserId, out var u) || channels.Get(d.Channel) is not { } channel) continue;
            var def = NotificationEventCatalog.Find(d.EventKey);
            if (def is null) continue;
            var recipient = new NotificationRecipient(u.Id, d.Language == "ar" ? u.NameAr ?? u.NameEn : u.NameEn, u.Email, d.Language);
            var canSee = render.Source(n.ObjectType) is null
                ? MessageRenderer.CallerSubject(Extra(n)) is not null
                : n.ObjectType is not null && n.ObjectId is not null && visibleByObject.TryGetValue((n.ObjectType, n.ObjectId), out var vis) && vis.Contains(d.UserId);
            var message = await RenderAsync(def, n, recipient, look, canSee, ct);
            var result = await channel.SendAsync(d.Id, message, recipient, ct);
            d.Attempts++;
            d.UpdatedAt = clock.UtcNow;
            if (result.Success)
            {
                d.Status = DeliveryStatuses.Sent;
                d.ProviderMessageId = result.ProviderMessageId;
                d.LastError = null;
            }
            else if (!result.Permanent && d.Attempts < options.Value.MaxAttempts)
            {
                d.LastError = result.Error;
                retry.Add(d.Id);
            }
            else
            {
                d.Status = DeliveryStatuses.Failed;
                d.LastError = result.Error;
                failed.Add(new NotificationFailed(d.Id, d.NotificationId, d.Channel));
                logger.LogWarning("Notification delivery failed after {Attempts} attempts on {Channel}", d.Attempts, d.Channel);
            }
        }
        await uow.ExecuteAsync(_ => { foreach (var f in failed) outbox.Publish(f); return Task.CompletedTask; }, ct);
        if (retry.Count > 0)
        {
            var attempt = deliveries.Where(d => retry.Contains(d.Id)).Max(d => d.Attempts);
            jobs.ScheduleForTenant<SendDeliveriesJob>(tenant.TenantId, $"ntf.retry:{retry[0]:N}:{attempt}", TimeSpan.FromSeconds(30 * Math.Pow(2, attempt - 1)),
                new SendArgs(retry));
        }
    }

    /// <summary>Re-renders from the stored notification: the object's title is checked again at send time (NTF-04).</summary>
    internal async Task<RenderedMessage> RenderAsync(NotificationEventDefinition def, Notification n, NotificationRecipient recipient, TenantLook look, bool canSee,
        CancellationToken ct)
    {
        var source = render.Source(n.ObjectType);
        var info = source is null ? MessageRenderer.CallerSubject(Extra(n)) : n.ObjectId is null ? null : await ObjectInfoAsync(source, n.ObjectId, ct);
        var template = await render.TemplateAsync(def.Key, NotificationChannels.Email, ct);
        var values = MessageRenderer.Values(def, recipient, recipient.Language, look, n.DeepLink, info, canSee, Extra(n));
        return MessageRenderer.Render(def, template, recipient.Language, values, look);
    }

    private readonly Dictionary<(string, string), NotificationObjectInfo?> _info = [];
    private async Task<NotificationObjectInfo?> ObjectInfoAsync(INotificationObjectSource source, string id, CancellationToken ct)
    {
        if (!_info.TryGetValue((source.ObjectType, id), out var info)) _info[(source.ObjectType, id)] = info = await source.GetAsync(id, ct);
        return info;
    }

    /// <summary>The caller's own placeholders (dates, versions, names), stored with the item; never document content.</summary>
    internal static IReadOnlyDictionary<string, string> Extra(Notification n) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(n.Data) ?? [];
}

/// <summary>One chunk of a large fan-out (see <see cref="NotificationFanOut.HandleAsync"/>), in its own unit of work. Re-runs are safe (dedup key).</summary>
internal sealed class FanOutChunkJob(NotificationFanOut fanOut, IUnitOfWork uow) : ITenantJob
{
    public sealed record Args(NotificationRaised Event);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        if (context.ArgsAs<Args>()?.Event is not { } evt) return;
        await uow.ExecuteAsync(c => fanOut.ProcessAsync(evt, c), ct);
    }
}

/// <summary>
/// The daily digest (NTF-03): hourly per tenant; at 08:00 tenant time on a working day it sends each user one e-mail listing their waiting
/// items. <c>force</c> (demo and tests) sends every waiting batch now.
/// </summary>
internal sealed class DigestJob(NtfDbContext db, IUnitOfWork uow, IUserDirectory users, RenderContext render, ChannelRegistry channels, IClock clock,
    ICalendar calendar) : ITenantJob
{
    public sealed record Args(bool Force);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct) => await SendDueAsync(context.ArgsAs<Args>()?.Force == true, ct);

    public async Task<int> SendDueAsync(bool force, CancellationToken ct)
    {
        var local = calendar.ToTenantTime(clock.UtcNow);
        var batches = (await db.DigestBatches.AsNoTracking().Where(b => b.SentAt == null).ToListAsync(ct))
            .Where(b => force || DigestClock.IsDue(b.ScheduledFor, local)).ToList();
        if (batches.Count == 0) return 0;
        var email = channels.Get(NotificationChannels.Email)!;
        var look = await render.LookAsync(ct);
        var people = (await users.GetManyAsync(batches.Select(b => b.UserId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var sent = 0;
        foreach (var batch in batches)
        {
            // Claim first (committed): a fan-out still adding to this batch holds a share lock, so the claim waits for it;
            // later items open a new batch. A batch another run already claimed is skipped.
            var now = clock.UtcNow;
            var claimed = await uow.ExecuteAsync(c => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE ntf.digest_batch SET sent_at = {now} WHERE id = {batch.Id} AND sent_at IS NULL", c), ct);
            if (claimed == 0) continue;
            var items = await db.Deliveries.Where(d => d.DigestBatchId == batch.Id && d.Status == DeliveryStatuses.Queued).ToListAsync(ct);
            if (items.Count == 0 || !people.TryGetValue(batch.UserId, out var u)) continue;
            var lang = items[0].Language;
            var notes = await db.Notifications.AsNoTracking().Where(n => items.Select(i => i.NotificationId).Contains(n.Id)).OrderBy(n => n.CreatedAt).ToListAsync(ct);
            var message = MessageRenderer.RenderDigest(lang, look, lang == "ar" ? u.NameAr ?? u.NameEn : u.NameEn,
                notes.Select(n => (lang == "ar" ? n.TitleAr : n.TitleEn, n.DeepLink)).ToList(), render.InboxLink());
            var result = await email.SendAsync(items[0].Id, message, new NotificationRecipient(u.Id, u.NameEn, u.Email, lang), ct);
            foreach (var d in items)
            {
                d.Attempts++;
                d.UpdatedAt = clock.UtcNow;
                d.Status = result.Success ? DeliveryStatuses.Sent : DeliveryStatuses.Failed;
                d.ProviderMessageId = result.ProviderMessageId;
                d.LastError = result.Error;
            }
            await uow.ExecuteAsync(_ => Task.CompletedTask, ct);
            if (result.Success) sent++;
        }
        return sent;
    }
}

/// <summary>
/// Delivery log retention (M07 §5, G-M07-1): delivery rows older than 13 months are deleted daily, in batches, except rows still queued.
/// The in-app notifications themselves are kept (the inbox is the user's record); only the per-channel attempts expire.
/// </summary>
internal sealed class DeliveryRetentionJob(NtfDbContext db, IUnitOfWork uow, IClock clock, ILogger<DeliveryRetentionJob> logger) : ITenantJob
{
    public const int RetentionMonths = 13;
    private const int Batch = 5_000;

    public async Task RunAsync(TenantJobContext context, CancellationToken ct) => await PurgeAsync(ct);

    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var cutoff = clock.UtcNow.AddMonths(-RetentionMonths);
        var total = 0;
        while (true)
        {
            var deleted = await uow.ExecuteAsync(c => db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM ntf.delivery WHERE id IN (
                    SELECT id FROM ntf.delivery WHERE created_at < {cutoff} AND status <> 'queued' ORDER BY created_at LIMIT {Batch})
                """, c), ct);
            total += deleted;
            if (deleted < Batch) break;
        }
        if (total > 0) logger.LogInformation("Deleted {Count} notification deliveries older than {Months} months", total, RetentionMonths);
        return total;
    }
}
