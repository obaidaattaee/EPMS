using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

public sealed record SweepResult(int Open, int MarkedOverdue, int Reminders, int Escalations, int Periodic, int Cases);

/// <summary>
/// The attestation sweep, hourly per tenant; sends go out from 08:00 tenant time (ATT-06, BR-07). For each open request the milestones of the
/// tenant's attestation rule set that have arrived are sent once each: the reminder_log row (att:{id}:{kind}:{seq}) is the idempotency key, so a
/// rerun on the same day sends nothing twice. It also flags overdue requests, opens ATT-13 cases past the threshold and creates periodic requests.
/// </summary>
internal sealed class AttSweepJob(AttDbContext db, IUnitOfWork uow, ITenantCalendar calendar, IClock clock, IReminderPolicy policy, IUserDirectory users,
    IOrgDirectory org, IDocumentCatalogue docs, IOutbox outbox, AttNotifier notify, DisciplinaryService disciplinary, IPublicationReader publications,
    AssignmentService assignments) : ITenantJob
{
    public const int SendHour = 8;

    public Task RunAsync(TenantJobContext context, CancellationToken ct) => SweepAsync(ct);

    public async Task<SweepResult> SweepAsync(CancellationToken ct, bool ignoreHour = false)
    {
        await calendar.GetAsync(ct);
        var tz = calendar.TimeZone;
        var now = clock.UtcNow;
        var today = calendar.Today;
        var sendToday = ignoreHour || TimeZoneInfo.ConvertTime(now, tz).Hour >= SendHour;
        var rules = await policy.GetAsync(ReminderKinds.Attestation, ct);
        var steps = rules.Steps.Select(s => new AttSchedule.Step(s.OffsetDays, s.Action, s.Target)).ToList();

        // 1. Overdue flag (stored for querying; SRS §6.4).
        var overdueIds = await db.Attestations.Where(a => (a.Status == AttStatuses.Assigned || a.Status == AttStatuses.InProgress) && a.DueAt < now)
            .Select(a => a.Id).ToListAsync(ct);
        foreach (var chunk in overdueIds.Chunk(1000))
        {
            var ids = chunk.ToList();
            await uow.ExecuteAsync(async c =>
            {
                await db.Attestations.Where(a => ids.Contains(a.Id) && (a.Status == AttStatuses.Assigned || a.Status == AttStatuses.InProgress))
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AttStatuses.Overdue).SetProperty(a => a.Version, a => a.Version + 1), c);
                outbox.Publish(new AttOverdue(ids));
            }, ct);
        }

        // 2. Milestones that have arrived (earliest is due − 3 days, so only requests due within the horizon matter).
        var horizon = AttDates.EndOfDay(today.AddDays(Math.Max(0, -steps.DefaultIfEmpty(new AttSchedule.Step(0, "remind", "assignee")).Min(s => s.OffsetDays))), tz);
        var open = await db.Attestations.AsNoTracking().Where(a => AttStatuses.Open.Contains(a.Status) && a.DueAt <= horizon)
            .Select(a => new { a.Id, a.DueAt, a.UserId, a.DocumentId }).ToListAsync(ct);
        var sent = new HashSet<(Guid, string, int)>();
        foreach (var chunk in open.Select(o => o.Id).Chunk(5000))
            foreach (var r in await db.Reminders.AsNoTracking().Where(r => chunk.Contains(r.AttestationId)).Select(r => new { r.AttestationId, r.Kind, r.Seq }).ToListAsync(ct))
                sent.Add((r.AttestationId, r.Kind, r.Seq));
        var due = new List<(Guid Id, AttMilestone M)>();
        foreach (var a in open)
            foreach (var m in AttSchedule.Milestones(AttDates.LocalDay(a.DueAt, tz), steps, rules.RepeatEveryDays, calendar.IsWorkingDay))
                if ((m.SendOn < today || (m.SendOn == today && sendToday)) && !sent.Contains((a.Id, m.Kind, m.Seq)))
                    due.Add((a.Id, m));
        int reminders = 0, escalations = 0;
        var docMap = new Dictionary<Guid, DocumentInfo?>();
        foreach (var group in due.GroupBy(d => d.Id))
        {
            // Only the latest milestone of each kind family is sent; older missed ones are logged so they never fire later.
            var (r, e) = await uow.ExecuteAsync(c => HandleAsync(group.Key, group.Select(g => g.M).ToList(), docMap, today, tz, c), ct);
            reminders += r; escalations += e;
        }

        // 3. ATT-13: requests overdue by the type's threshold.
        var cases = 0;
        var overdueRows = await db.Attestations.AsNoTracking().Where(a => a.Status == AttStatuses.Overdue).ToListAsync(ct);
        foreach (var byDoc in overdueRows.GroupBy(a => a.DocumentId))
        {
            var d = await DocAsync(byDoc.Key, docMap, ct);
            if (d is null || await disciplinary.SettingAsync(d.TypeCode, ct) is not { } s) continue;
            foreach (var a in byDoc.Where(a => AttDates.DaysOverdue(a.DueAt, today, tz) >= s.ThresholdDays))
                if (!await db.DisciplinaryCases.AnyAsync(x => x.AttestationId == a.Id && x.Trigger == DisciplinaryService.Overdue, ct))
                {
                    await uow.ExecuteAsync(c => disciplinary.RaiseAsync(a, d, DisciplinaryService.Overdue, c), ct);
                    cases++;
                }
        }

        // 4. Periodic re-requests (frequency every N months after the last completion).
        var periodic = await PeriodicAsync(now, tz, ct);
        return new SweepResult(open.Count, overdueIds.Count, reminders, escalations, periodic, cases);
    }

    private async Task<DocumentInfo?> DocAsync(Guid id, Dictionary<Guid, DocumentInfo?> cache, CancellationToken ct)
    {
        if (!cache.TryGetValue(id, out var d)) cache[id] = d = await docs.GetAsync(id, ct);
        return d;
    }

    private async Task<(int, int)> HandleAsync(Guid id, IReadOnlyList<AttMilestone> milestones, Dictionary<Guid, DocumentInfo?> cache, DateOnly today,
        TimeZoneInfo tz, CancellationToken ct)
    {
        var a = await db.Attestations.FirstAsync(x => x.Id == id, ct);
        if (!a.IsOpen) return (0, 0);
        var d = await DocAsync(a.DocumentId, cache, ct);
        if (d is null) return (0, 0);
        var now = clock.UtcNow;
        var person = await users.GetAsync(a.UserId, ct);
        int reminders = 0, escalations = 0;
        var latestReminder = milestones.Where(m => m.Kind is ReminderKindsAtt.BeforeDue or ReminderKindsAtt.Due or ReminderKindsAtt.OverdueRepeat).MaxBy(m => m.Day);
        foreach (var m in milestones.OrderBy(m => m.Day))
        {
            Guid? recipient = a.UserId;
            var send = true;
            if (m.Kind is ReminderKindsAtt.EscManager) recipient = person?.ManagerId;
            else if (m.Kind is ReminderKindsAtt.EscHead) recipient = person?.OrgUnitCode is { } unit ? await org.HeadOfUnitAsync(unit, ct) : null;
            else send = m == latestReminder;
            db.Reminders.Add(new ReminderLog { AttestationId = a.Id, Kind = m.Kind, Seq = m.Seq, SentAt = now, RecipientId = send ? recipient : null });
            if (!send || recipient is not { } to || to == a.UserId && m.Kind is ReminderKindsAtt.EscManager or ReminderKindsAtt.EscHead) continue;
            if (m.Kind is ReminderKindsAtt.EscManager or ReminderKindsAtt.EscHead)
            {
                var level = m.Kind == ReminderKindsAtt.EscManager ? 1 : 2;
                a.EscalationLevel = Math.Max(a.EscalationLevel, level);
                var days = AttDates.DaysOverdue(a.DueAt, today, tz).ToString();
                await notify.RaiseAsync("attestation.overdue_escalation", [to], d.Code, $"att:{a.Id:N}:{m.Kind}",
                    lang => new Dictionary<string, string> { ["employee.name"] = person?.DisplayName(lang) ?? "", ["days_overdue"] = days }, ct);
                outbox.Publish(new AttEscalated(a.Id, a.UserId, a.DocumentId, level, to));
                escalations++;
            }
            else
            {
                var left = (AttDates.LocalDay(a.DueAt, tz).DayNumber - today.DayNumber).ToString();
                var en = await notify.DateAsync(a.DueAt, "en", ct);
                var ar = await notify.DateAsync(a.DueAt, "ar", ct);
                await notify.RaiseAsync("attestation.reminder", [to], d.Code, $"att:{a.Id:N}:{m.Kind}:{m.Seq}",
                    lang => new Dictionary<string, string> { ["due_date"] = lang == "ar" ? ar : en, ["days_left"] = left }, ct);
                a.RemindersSent++; a.LastRemindedAt = now;
                reminders++;
            }
        }
        await db.SaveChangesAsync(ct);
        return (reminders, escalations);
    }

    private async Task<int> PeriodicAsync(DateTimeOffset now, TimeZoneInfo tz, CancellationToken ct)
    {
        var created = 0;
        var completedDocs = await db.Attestations.AsNoTracking().Where(a => a.Status == AttStatuses.Completed).Select(a => a.DocumentId).Distinct().ToListAsync(ct);
        foreach (var docId in completedDocs)
        {
            var p = await publications.CurrentAsync(docId, null, ct);
            if (p is null || !p.Attestation.Required || p.Attestation.Frequency != AttestationFrequencies.EveryNMonths || p.Attestation.FrequencyMonths is not { } months)
                continue;
            var cutoff = now.AddMonths(-months);
            var rows = await db.Attestations.AsNoTracking().Where(a => a.DocumentId == docId && (a.Status == AttStatuses.Completed || AttStatuses.Open.Contains(a.Status)))
                .Select(a => new { a.UserId, a.Status, a.CompletedAt }).ToListAsync(ct);
            var members = (await publications.MembersAsync(p.Id, ct)).ToHashSet();
            var targets = rows.GroupBy(r => r.UserId)
                .Where(g => members.Contains(g.Key) && g.All(r => r.Status == AttStatuses.Completed) && g.Max(r => r.CompletedAt) <= cutoff)
                .Select(g => g.Key).ToList();
            if (targets.Count == 0) continue;
            var d = await docs.GetAsync(docId, ct);
            if (d is null) continue;
            var dueAt = AttDates.DueAt(now, p.Attestation.DueDays, tz);
            var inserted = await uow.ExecuteAsync(c => assignments.InsertAsync(targets.Select(u => new AssignmentService.NewRequest(u, dueAt)).ToList(), d,
                p.VersionId, p.VersionLabel, p.Id, null, AttSources.Periodic, now, c), ct);
            await assignments.AnnounceAsync(inserted, d, p.Id, AttSources.Periodic, dueAt, $"att:periodic:{p.Id:N}:{now:yyyyMMdd}", ct);
            created += inserted.Count;
        }
        return created;
    }
}
