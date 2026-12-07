using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

/// <summary>BR-18: a deactivated user's open tasks move to the step's fallback (audited as assignee_left), within the outbox delay.</summary>
internal sealed class LeaverHandler(ApprovalEngine engine, IUnitOfWork uow) : IIntegrationEventHandler<UserDeactivated>
{
    public Task HandleAsync(UserDeactivated evt, CancellationToken ct) => uow.ExecuteAsync(c => engine.ReassignLeaverAsync(evt.UserId, c), ct);
}

/// <summary>
/// Safety net (M08 §6): if content of a version in review is saved anyway (M05 blocks it), the running instance is cancelled with reason
/// subject_changed, so nobody approves text they didn't see.
/// </summary>
internal sealed class ContentChangedHandler(WfDbContext db, ApprovalEngine engine, IUnitOfWork uow) : IIntegrationEventHandler<ContentSaved>
{
    public async Task HandleAsync(ContentSaved evt, CancellationToken ct)
    {
        var open = await db.Instances.AsNoTracking()
            .Where(i => i.SubjectKind == SubjectKinds.DocumentVersion && i.SubjectId == evt.VersionId
                && (i.Status == InstanceStatuses.Running || i.Status == InstanceStatuses.InfoRequested) && i.StartedAt < evt.OccurredAt)
            .Select(i => new { i.Id }).FirstOrDefaultAsync(ct);
        if (open is null) return;
        await uow.ExecuteAsync(c => engine.CancelCoreAsync(open.Id, "subject_changed", null, c), ct);
    }
}
