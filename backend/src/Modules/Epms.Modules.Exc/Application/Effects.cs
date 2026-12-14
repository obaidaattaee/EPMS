using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Lib.Contracts;

namespace Epms.Modules.Exc.Application;

/// <summary>Status effects shared by commands and the workflow subject (no engine dependency, so the subject can use them without a cycle).</summary>
internal sealed class ExceptionEffects(ExcDbContext db, IDocumentCatalogue docs, IClock clock, IAuditWriter audit, IOutbox outbox, ExcNotifier notify)
{
    public async Task CloseAsync(ExceptionRecord e, string reason, string? note, Guid? actor, CancellationToken ct)
    {
        var before = e.Status;
        var now = clock.UtcNow;
        e.MoveTo(ExceptionStatuses.Closed, now);
        e.ClosedReason = reason;
        e.CloseNote = note;
        Timeline.Add(db, e, EventTypes.Closed, actor, now, new { reason, note });
        await db.SaveChangesAsync(ct);
        audit.Record("exception.closed", "exception", e.Code, new { status = before }, new { status = e.Status, reason, note });
        outbox.Publish(new ExceptionClosed(e.Id, e.Code, e.DocumentId, reason));
    }

    /// <summary>Requester and document owner hear about decisions and revokes.</summary>
    public async Task NotifyDecidedAsync(ExceptionRecord e, string decision, CancellationToken ct)
    {
        var doc = await docs.GetAsync(e.DocumentId, ct);
        await notify.RaiseAsync("exception.decided", [e.RequesterId, e.DocumentOwnerId], e, doc?.Title("en") ?? e.DocumentCode, doc?.TitleAr,
            $"exc:{e.Id:N}:{decision}", lang => new() { ["decision"] = DecisionText(decision, lang) }, ct);
    }

    public static string DecisionText(string decision, string lang) => (decision, lang) switch
    {
        ("approved", "ar") => "معتمد", ("approved", _) => "Approved",
        ("rejected", "ar") => "مرفوض", ("rejected", _) => "Rejected",
        ("revoked", "ar") => "ملغى", ("revoked", _) => "Revoked",
        (_, _) => decision,
    };
}
