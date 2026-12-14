using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

public sealed record SweepResult(int Reminded, int Expired);

/// <summary>
/// The daily expiry sweep (08:00 tenant time, EXC-05/06): one reminder per configured offset per exception, to the requester and the document
/// owner, then Approved past expiry → Expired. Idempotent (SDC-07): the reminder log has one row per (exception, offset); a status already
/// moved is skipped. When an exception is first seen inside several offsets at once, only the nearest is sent and the others are logged.
/// </summary>
internal sealed class ExpirySweep(ExcDbContext db, IUnitOfWork uow, ITenantCalendar calendar, IClock clock, IDocumentCatalogue docs, IAuditWriter audit,
    IOutbox outbox, ExcNotifier notify, SettingsReader settings)
{
    public async Task<SweepResult> RunAsync(DateOnly? asOf, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = asOf ?? calendar.Today;
        var offsets = (await settings.GetAsync(ct)).ExpiryReminderDays.Where(d => d > 0).Distinct().OrderBy(d => d).ToArray();
        var reminded = 0;
        var expired = 0;
        var horizon = today.AddDays(offsets.DefaultIfEmpty(0).Max());
        var approved = await db.Exceptions.AsNoTracking().Where(e => e.Status == ExceptionStatuses.Approved && e.ExpiryDate <= horizon)
            .Select(e => e.Id).ToListAsync(ct);
        foreach (var id in approved)
        {
            // One unit of work per exception: a failure on one never blocks the others.
            var (r, x) = await uow.ExecuteAsync(c => OneAsync(id, today, offsets, c), ct);
            reminded += r;
            expired += x;
        }
        await uow.ExecuteAsync(c => SnapshotAsync(today, c), ct);
        return new SweepResult(reminded, expired);
    }

    private async Task<(int, int)> OneAsync(Guid id, DateOnly today, int[] offsets, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM exc.exception WHERE id = {0} FOR UPDATE", [id], ct);
        var e = await db.Exceptions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null || e.Status != ExceptionStatuses.Approved) return (0, 0);
        var now = clock.UtcNow;
        var doc = await docs.GetAsync(e.DocumentId, ct);
        var daysLeft = e.ExpiryDate.DayNumber - today.DayNumber;
        // The expiry date is the last valid day: the day after, it has expired.
        if (daysLeft < 0)
        {
            e.MoveTo(ExceptionStatuses.Expired, now);
            Timeline.Add(db, e, EventTypes.Expired, null, now, new { expiry = e.ExpiryDate });
            await db.SaveChangesAsync(ct);
            audit.Record("exception.expired", "exception", e.Code, new { status = ExceptionStatuses.Approved }, new { status = e.Status });
            outbox.Publish(new ExceptionExpired(e.Id, e.Code, e.DocumentId, e.ExpiryDate));
            await notify.RaiseAsync("exception.expired", [e.RequesterId, e.DocumentOwnerId], e, doc?.Title("en") ?? e.DocumentCode, doc?.TitleAr,
                $"exc:{e.Id:N}:expired", null, ct);
            return (0, 1);
        }
        var due = offsets.Where(o => daysLeft <= o).ToArray();
        if (due.Length == 0) return (0, 0);
        var logged = await db.Reminders.AsNoTracking().Where(r => r.ExceptionId == e.Id).Select(r => r.DaysBefore).ToListAsync(ct);
        var fresh = due.Where(o => !logged.Contains(o)).ToArray();
        if (fresh.Length == 0) return (0, 0);
        foreach (var o in fresh) db.Reminders.Add(new ReminderLog { ExceptionId = e.Id, DaysBefore = o, SentAt = now });
        var nearest = fresh.Min();
        Timeline.Add(db, e, EventTypes.Expiring, null, now, new { daysLeft, offset = nearest });
        await db.SaveChangesAsync(ct);
        outbox.Publish(new ExceptionExpiring(e.Id, e.Code, e.DocumentId, e.ExpiryDate, daysLeft));
        await notify.RaiseAsync("exception.expiring", [e.RequesterId, e.DocumentOwnerId], e, doc?.Title("en") ?? e.DocumentCode, doc?.TitleAr,
            $"exc:{e.Id:N}:expiring:{nearest}", lang => new() { ["expires_on"] = calendar.Format(e.ExpiryDate, lang) }, ct);
        return (1, 0);
    }

    /// <summary>Month-end counts for the KPI sparkline and M17 (the current month's row is refreshed each run).</summary>
    private async Task SnapshotAsync(DateOnly today, CancellationToken ct)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        var counts = await db.Exceptions.AsNoTracking().GroupBy(e => e.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        int N(string s) => counts.FirstOrDefault(x => x.Key == s)?.N ?? 0;
        var row = await db.Snapshots.FirstOrDefaultAsync(s => s.Month == month, ct);
        if (row is null) db.Snapshots.Add(row = new MonthlySnapshot { Month = month });
        row.Active = N(ExceptionStatuses.Approved); row.Pending = N(ExceptionStatuses.Pending); row.Expired = N(ExceptionStatuses.Expired);
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class ExcExpirySweepJob(ExpirySweep sweep) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => sweep.RunAsync(null, ct);
}

/// <summary>BR-22: a retired document's open exceptions close (pending workflows are cancelled). Redelivery finds nothing open (SDC-07).</summary>
internal sealed class RetiredHandler(ExcDbContext db, IUnitOfWork uow, ExceptionCommands commands) : IIntegrationEventHandler<DocumentRetired>
{
    public Task HandleAsync(DocumentRetired evt, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var open = await db.Exceptions.Where(e => e.DocumentId == evt.DocumentId && ExceptionStatuses.Open.Contains(e.Status)).ToListAsync(c);
            foreach (var e in open) await commands.CloseCoreAsync(e, CloseReasons.DocumentRetired, null, null, c);
        }, ct);
}
