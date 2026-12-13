using Epms.Kernel.Audit;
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

public sealed record TransferRunResult(int Done, int Failed);

/// <summary>
/// REV-06, BR-12: when an owner leaves (deactivated) or moves to another unit, each document they own goes to the head of the document's
/// department, walking up when that head is the owner. The move is immediate; <c>due_by</c> (5 working days) is watched by the daily watchdog,
/// which alerts the policy administrators about failed transfers until someone resolves them.
/// </summary>
internal sealed class OwnershipService(RevDbContext db, IUnitOfWork uow, IDocumentCatalogue docs, IDocumentLifecycle lifecycle, IUserDirectory users,
    IOrgDirectory org, ITenantCalendar calendar, IClock clock, IAuditWriter audit, IOutbox outbox, RevNotifier notify)
{
    private static readonly string[] Movable = [DocumentStatuses.Draft, DocumentStatuses.InReview, DocumentStatuses.Approved, DocumentStatuses.Published,
        DocumentStatuses.UnderRevision, DocumentStatuses.Retired];

    public async Task<TransferRunResult> OnOwnerGoneAsync(Guid userId, string reason, CancellationToken ct)
    {
        var user = await users.GetAsync(userId, ct);
        var all = await docs.GetManyAsync([.. await docs.ListIdsAsync(ct)], ct);
        var owned = all.Where(d => d.OwnerId == userId && Movable.Contains(d.Status))
            // A mover keeps the documents of the unit they moved into.
            .Where(d => reason != TransferReasons.Mover || !string.Equals(d.DepartmentCode, user?.OrgUnitCode, StringComparison.OrdinalIgnoreCase)).ToList();
        if (owned.Count == 0) return new TransferRunResult(0, 0);
        await calendar.GetAsync(ct);
        var dueBy = await calendar.AddDaysAsync(calendar.Today, ReviewDefaults.TransferWorkingDays, true, ct);
        int done = 0, failed = 0;
        var moved = new Dictionary<Guid, List<Guid>>();
        foreach (var d in owned)
        {
            // Leaver: the head of their (old) unit; mover: the head of the document's unit.
            var unit = reason == TransferReasons.Leaver ? user?.OrgUnitCode ?? d.DepartmentCode : d.DepartmentCode;
            var to = ReviewRules.EscalationTarget(userId, await SweepService.ChainAsync(org, unit, ct));
            if (to is { } head && await users.GetAsync(head, ct) is not { Status: "active" }) to = null;
            var ok = await uow.ExecuteAsync(c => TransferAsync(d, userId, to, reason, dueBy, c), ct);
            if (ok) { done++; (moved.TryGetValue(to!.Value, out var l) ? l : moved[to.Value] = []).Add(d.Id); }
            else failed++;
        }
        if (moved.Count > 0)
            await uow.ExecuteAsync(c => { foreach (var (to, ids) in moved) outbox.Publish(new OwnershipTransferred(ids, userId, to, reason)); return Task.CompletedTask; }, ct);
        return new TransferRunResult(done, failed);
    }

    private async Task<bool> TransferAsync(DocumentInfo d, Guid from, Guid? to, string reason, DateOnly dueBy, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var row = await db.Transfers.FirstOrDefaultAsync(t => t.DocumentId == d.Id && t.FromUser == from && t.Status != TransferStatuses.Done, ct);
        if (row is null)
        {
            row = new OwnershipTransfer { Id = Guid.CreateVersion7(), DocumentId = d.Id, FromUser = from, Reason = reason, DueBy = dueBy, CreatedAt = now };
            db.Transfers.Add(row);
        }
        var previous = await users.GetAsync(from, ct);
        if (to is not { } head)
        {
            row.Status = TransferStatuses.Failed; row.Error = "no_department_head"; row.LastAlertOn = calendar.Today;
            await db.SaveChangesAsync(ct);
            await AlertAsync(d, previous, row.Id, ct);
            audit.Record("review.ownership_transfer_failed", "lib.document", d.Code, after: new { from, reason, error = row.Error });
            return false;
        }
        await lifecycle.TransferOwnerAsync(d.Id, head, reason, ct);
        row.ToUser = head; row.Status = TransferStatuses.Done; row.ExecutedAt = now; row.Error = null;
        await db.SaveChangesAsync(ct);
        var schedule = await db.Schedules.AsNoTracking().FirstOrDefaultAsync(s => s.DocumentId == d.Id, ct);
        var next = await users.GetAsync(head, ct);
        await notify.RaiseAsync("review.owner_assigned", [head], d.Code, null, $"rev:transfer:{row.Id}:to",
            lang => new() { ["previous_owner.name"] = RevNotifier.Name(previous, lang), ["due_date"] = schedule is null ? "" : calendar.Format(schedule.NextReviewDate, lang) }, ct);
        await notify.RaiseAsync("review.owner_released", [from], d.Code, null, $"rev:transfer:{row.Id}:from",
            lang => new() { ["new_owner.name"] = RevNotifier.Name(next, lang) }, ct);
        audit.Record("review.ownership_transferred", "lib.document", d.Code, new { owner = from }, new { owner = head, reason, transfer = row.Id });
        return true;
    }

    private async Task AlertAsync(DocumentInfo d, UserSummary? previous, Guid transferId, CancellationToken ct)
    {
        var admins = (await users.ListByPermissionAsync(RevPermissions.RecordAny, ct)).Select(u => u.Id).ToList();
        await notify.RaiseAsync("review.owner_unresolved", admins, d.Code, null, $"rev:transfer:{transferId}:{calendar.Today:yyyyMMdd}",
            lang => new() { ["previous_owner.name"] = RevNotifier.Name(previous, lang) }, ct);
    }

    /// <summary>Daily: failed transfers are retried (a head may have been appointed); still unresolved ones alert the admins again.</summary>
    public async Task<TransferRunResult> WatchdogAsync(CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var open = await db.Transfers.AsNoTracking().Where(t => t.Status != TransferStatuses.Done).ToListAsync(ct);
        int done = 0, failed = 0;
        foreach (var t in open)
        {
            var d = await docs.GetAsync(t.DocumentId, ct);
            if (d is null || d.OwnerId != t.FromUser)
            {
                // Someone already gave the document a new owner by hand.
                await uow.ExecuteAsync(async c =>
                {
                    var row = await db.Transfers.FirstAsync(x => x.Id == t.Id, c);
                    row.Status = TransferStatuses.Done; row.ToUser = d?.OwnerId; row.ExecutedAt = clock.UtcNow; row.Error = null;
                    await db.SaveChangesAsync(c);
                }, ct);
                done++;
                continue;
            }
            var user = await users.GetAsync(t.FromUser, ct);
            var unit = t.Reason == TransferReasons.Leaver ? user?.OrgUnitCode ?? d.DepartmentCode : d.DepartmentCode;
            var to = ReviewRules.EscalationTarget(t.FromUser, await SweepService.ChainAsync(org, unit, ct));
            if (to is { } head && await users.GetAsync(head, ct) is not { Status: "active" }) to = null;
            if (to is null && t.LastAlertOn == today) { failed++; continue; }
            var ok = await uow.ExecuteAsync(async c =>
            {
                var moved = await TransferAsync(d, t.FromUser, to, t.Reason, t.DueBy, c);
                if (moved) outbox.Publish(new OwnershipTransferred([d.Id], t.FromUser, to!.Value, t.Reason));
                return moved;
            }, ct);
            if (ok) done++; else failed++;
        }
        return new TransferRunResult(done, failed);
    }
}

internal sealed class RevOwnershipWatchdogJob(OwnershipService s) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => s.WatchdogAsync(ct);
}
