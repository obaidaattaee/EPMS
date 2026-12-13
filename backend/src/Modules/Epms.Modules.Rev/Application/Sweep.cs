using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

public sealed record SweepResult(DateOnly Today, int Opened, int Reminders, int Escalations, int Skipped);

/// <summary>
/// The review sweep (REV-02, BR-08). Hourly per tenant; sends go out once the tenant-local hour reaches 08:00 (SDC-08). Milestones come from
/// the tenant's "review" reminder rule in M02 (offsets, escalation delay, calendar or working days), never from code. Each (cycle, stage,
/// recipient) is logged once in reminder_log in the same transaction as the notification, so reruns and crashes never send twice (SDC-07).
/// </summary>
internal sealed class SweepService(RevDbContext db, IUnitOfWork uow, ITenantCalendar calendar, IClock clock, IReminderPolicy policy,
    IDocumentCatalogue docs, IUserDirectory users, IOrgDirectory org, IOutbox outbox, RevNotifier notify)
{
    public const int SendHour = 8;
    private static readonly string[] Live = [DocumentStatuses.Published, DocumentStatuses.UnderRevision];

    public async Task<SweepResult> RunAsync(bool reminders, bool escalations, CancellationToken ct, int shiftDays = 0, bool ignoreHour = false)
    {
        await calendar.GetAsync(ct);
        var now = clock.UtcNow;
        var today = calendar.Today.AddDays(shiftDays);
        var sendToday = ignoreHour || shiftDays != 0 || TimeZoneInfo.ConvertTime(now, calendar.TimeZone).Hour >= SendHour;
        var rule = await policy.GetAsync(ReminderKinds.Review, ct);
        // The earliest reminder sets how far ahead cycles open.
        var lead = rule.Steps.Select(s => -s.OffsetDays).Append(0).Max();
        var horizon = today.AddDays(lead);
        var schedules = await db.Schedules.AsNoTracking().Where(s => s.NextReviewDate <= horizon).ToListAsync(ct);
        if (schedules.Count == 0) return new SweepResult(today, 0, 0, 0, 0);
        var documents = (await docs.GetManyAsync([.. schedules.Select(s => s.DocumentId)], ct)).Where(d => Live.Contains(d.Status)).ToDictionary(d => d.Id);
        var ids = documents.Keys.ToList();
        var open = await db.Cycles.AsNoTracking().Where(c => c.Status == CycleStatuses.Open && ids.Contains(c.DocumentId)).ToDictionaryAsync(c => c.DocumentId, ct);
        var openIds = open.Values.Select(c => c.Id).ToList();
        var handled = (await db.Reminders.AsNoTracking().Where(r => openIds.Contains(r.CycleId)).Select(r => new { r.CycleId, r.Stage }).ToListAsync(ct))
            .Select(r => (r.CycleId, r.Stage)).ToHashSet();
        var milestoneCache = new Dictionary<DateOnly, IReadOnlyList<ReviewMilestone>>();
        int opened = 0, sentReminders = 0, sentEscalations = 0, skipped = 0;
        foreach (var s in schedules)
        {
            if (!documents.TryGetValue(s.DocumentId, out var d)) continue;
            open.TryGetValue(s.DocumentId, out var cycle);
            var due = cycle?.DueDate ?? s.NextReviewDate;
            if (!milestoneCache.TryGetValue(due, out var milestones))
                milestoneCache[due] = milestones = (await policy.ScheduleAsync(ReminderKinds.Review, due, ct))
                    .Select(m => new ReviewMilestone(m.Date, m.Step.OffsetDays, m.Step.Action, m.Step.Target)).ToList();
            if (cycle is null && !ReviewRules.ShouldOpen(today, milestones, due)) continue;
            var cycleId = cycle?.Id;
            var (send, skip) = ReviewRules.Arrived(milestones, today, sendToday, m => cycleId is { } id && handled.Contains((id, m.Stage)));
            send = [.. send.Where(m => m.IsEscalation ? escalations : reminders)];
            skip = [.. skip.Where(m => m.IsEscalation ? escalations : reminders)];
            if (cycle is not null && send.Count == 0 && skip.Count == 0) continue;
            var (o, r, e, k) = await uow.ExecuteAsync(c => HandleAsync(s, d, cycle?.Id, send, skip, today, now, c), ct);
            opened += o; sentReminders += r; sentEscalations += e; skipped += k;
        }
        return new SweepResult(today, opened, sentReminders, sentEscalations, skipped);
    }

    private async Task<(int, int, int, int)> HandleAsync(ReviewSchedule s, DocumentInfo d, Guid? cycleId, IReadOnlyList<ReviewMilestone> send,
        IReadOnlyList<ReviewMilestone> skip, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        var opened = 0;
        ReviewCycle? cycle = cycleId is { } id ? await db.Cycles.FirstOrDefaultAsync(c => c.Id == id && c.Status == CycleStatuses.Open, ct) : null;
        if (cycle is null)
        {
            if (cycleId is not null) return (0, 0, 0, 0); // closed meanwhile
            if (await db.Cycles.AnyAsync(c => c.DocumentId == d.Id && c.Status == CycleStatuses.Open, ct)) return (0, 0, 0, 0);
            cycle = new ReviewCycle { Id = Guid.CreateVersion7(), DocumentId = d.Id, DueDate = s.NextReviewDate, OwnerIdAtOpen = d.OwnerId, OpenedAt = now };
            db.Cycles.Add(cycle);
            opened = 1;
        }
        var already = (await db.Reminders.Where(r => r.CycleId == cycle.Id).Select(r => r.Stage).ToListAsync(ct)).ToHashSet();
        int reminders = 0, escalations = 0, skipped = 0;
        foreach (var m in skip.Where(m => already.Add(m.Stage)))
        {
            db.Reminders.Add(Log(cycle.Id, m.Stage, d.OwnerId, m.IsEscalation ? ReminderKindsLog.Escalation : ReminderKindsLog.Reminder, today, now));
            skipped++;
        }
        foreach (var m in send.Where(m => !already.Contains(m.Stage)))
        {
            already.Add(m.Stage);
            if (m.IsEscalation)
            {
                var to = await EscalationTargetsAsync(d, ct);
                foreach (var u in to) db.Reminders.Add(Log(cycle.Id, m.Stage, u, ReminderKindsLog.Escalation, today, now));
                cycle.EscalatedTo = [.. to];
                var owner = await users.GetAsync(d.OwnerId, ct);
                var days = ReviewRules.DaysOverdue(cycle.DueDate, today);
                await notify.RaiseAsync("review.escalated", to, d.Code, $"review:{cycle.Id}", $"rev:{cycle.Id}:{m.Stage}",
                    lang => new() { ["owner.name"] = RevNotifier.Name(owner, lang), ["days_overdue"] = days.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct);
                outbox.Publish(new ReviewEscalated(d.Id, cycle.Id, to));
                escalations++;
            }
            else
            {
                db.Reminders.Add(Log(cycle.Id, m.Stage, d.OwnerId, ReminderKindsLog.Reminder, today, now));
                await RemindAsync(d, cycle, m.Stage, today, $"rev:{cycle.Id}:{m.Stage}", ct);
                outbox.Publish(new ReviewDue(d.Id, cycle.Id, m.Stage, d.OwnerId));
                reminders++;
            }
        }
        var next = ReviewRules.Advance(cycle.Stage, send.Concat(skip));
        if (next != cycle.Stage) { cycle.Stage = next; cycle.StageRank = ReviewStages.Rank(next); cycle.Version++; }
        await db.SaveChangesAsync(ct);
        return (opened, reminders, escalations, skipped);
    }

    /// <summary>The owner's reminder: "due on {date}" before or on the date, "{n} days overdue" after it.</summary>
    internal async Task RemindAsync(DocumentInfo d, ReviewCycle cycle, string stage, DateOnly today, string dedup, CancellationToken ct, Guid? to = null)
    {
        var recipient = to ?? d.OwnerId;
        var days = ReviewRules.DaysOverdue(cycle.DueDate, today);
        if (days > 0)
            await notify.RaiseAsync("review.overdue", [recipient], d.Code, $"review:{cycle.Id}", dedup,
                _ => new() { ["days_overdue"] = days.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct);
        else
            await notify.RaiseAsync("review.due", [recipient], d.Code, $"review:{cycle.Id}", dedup,
                lang => new() { ["due_date"] = calendar.Format(cycle.DueDate, lang) }, ct);
    }

    /// <summary>BR-08: the head of the owner's unit (walking up when the owner is the head); none → the policy administrators.</summary>
    internal async Task<IReadOnlyList<Guid>> EscalationTargetsAsync(DocumentInfo d, CancellationToken ct)
    {
        var owner = await users.GetAsync(d.OwnerId, ct);
        var unit = owner?.OrgUnitCode ?? d.DepartmentCode;
        var target = ReviewRules.EscalationTarget(d.OwnerId, await ChainAsync(org, unit, ct));
        if (target is { } head) return [head];
        return [.. (await users.ListByPermissionAsync(RevPermissions.RecordAny, ct)).Select(u => u.Id)];
    }

    internal static async Task<IReadOnlyList<(string Code, Guid? Head)>> ChainAsync(IOrgDirectory org, string? unitCode, CancellationToken ct)
    {
        if (unitCode is null || await org.GetUnitAsync(unitCode, ct) is not { } unit) return [];
        var chain = new List<(string, Guid?)> { (unit.Code, unit.HeadVacant ? null : unit.HeadUserId) };
        chain.AddRange((await org.AncestorsAsync(unitCode, ct)).Select(a => (a.Code, a.HeadVacant ? null : a.HeadUserId)));
        return chain;
    }

    private static ReminderLog Log(Guid cycleId, string stage, Guid recipient, string kind, DateOnly today, DateTimeOffset now) => new()
    {
        IdempotencyKey = $"{cycleId:N}:{stage}:{recipient:N}", CycleId = cycleId, Stage = stage, RecipientId = recipient, Kind = kind, OnDay = today, SentAt = now,
    };
}

internal sealed class RevReminderSweepJob(SweepService sweep) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => sweep.RunAsync(reminders: true, escalations: false, ct);
}

internal sealed class RevEscalationSweepJob(SweepService sweep) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => sweep.RunAsync(reminders: false, escalations: true, ct);
}
