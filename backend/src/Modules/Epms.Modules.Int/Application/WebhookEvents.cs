using System.Text.Json.Nodes;
using Epms.Kernel.Events;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Workflow.Contracts;

namespace Epms.Modules.Int.Application;

/// <summary>
/// Maps the integration events 1:1 to the public webhook catalogue (M20 §4). Payloads hold ids and minimal fields only: no titles, no text,
/// no reporter for violation cases (SDC-13, VIO-03).
/// </summary>
internal sealed class WebhookEventHandlers(WebhookFanout fanout) :
    IIntegrationEventHandler<VersionPublished>, IIntegrationEventHandler<DocumentRetired>,
    IIntegrationEventHandler<TaskAssigned>, IIntegrationEventHandler<TaskDecided>,
    IIntegrationEventHandler<AttCompleted>, IIntegrationEventHandler<AttOverdue>,
    IIntegrationEventHandler<ReviewDue>, IIntegrationEventHandler<ReviewEscalated>,
    IIntegrationEventHandler<ExceptionApproved>, IIntegrationEventHandler<ExceptionExpiring>, IIntegrationEventHandler<ExceptionExpired>,
    IIntegrationEventHandler<CaseCreated>, IIntegrationEventHandler<UserProvisioned>, IIntegrationEventHandler<UserDeactivated>
{
    public static readonly Type[] Events =
    [
        typeof(VersionPublished), typeof(DocumentRetired), typeof(TaskAssigned), typeof(TaskDecided), typeof(AttCompleted), typeof(AttOverdue),
        typeof(ReviewDue), typeof(ReviewEscalated), typeof(ExceptionApproved), typeof(ExceptionExpiring), typeof(ExceptionExpired), typeof(CaseCreated),
        typeof(UserProvisioned), typeof(UserDeactivated),
    ];

    private Task Send(IntegrationEvent e, string type, JsonObject data, CancellationToken ct) => fanout.PublishAsync(type, e.EventId, e.OccurredAt, data, ct);

    public Task HandleAsync(VersionPublished e, CancellationToken ct) => Send(e, WebhookCatalogue.DocumentPublished, new JsonObject
    {
        ["documentId"] = e.DocumentId, ["versionId"] = e.VersionId, ["publicationId"] = e.PublicationId, ["changeClass"] = e.ChangeClass,
        ["languages"] = new JsonArray(e.Languages.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()), ["attestationRequired"] = e.AttestationRequired,
    }, ct);

    public Task HandleAsync(DocumentRetired e, CancellationToken ct) => Send(e, WebhookCatalogue.DocumentRetired, new JsonObject
    {
        ["documentId"] = e.DocumentId, ["publicationId"] = e.PublicationId, ["retirementId"] = e.RetirementId, ["effectiveOn"] = e.EffectiveOn.ToString("yyyy-MM-dd"),
    }, ct);

    public Task HandleAsync(TaskAssigned e, CancellationToken ct) => Send(e, WebhookCatalogue.TaskAssigned, new JsonObject
    {
        ["taskId"] = e.TaskId, ["instanceId"] = e.InstanceId, ["assigneeId"] = e.AssigneeId, ["delegatedFrom"] = e.DelegatedFrom, ["dueAt"] = e.DueAt,
    }, ct);

    public Task HandleAsync(TaskDecided e, CancellationToken ct) => Send(e, WebhookCatalogue.TaskCompleted, new JsonObject
    {
        ["taskId"] = e.TaskId, ["instanceId"] = e.InstanceId, ["decision"] = e.Decision, ["decidedBy"] = e.DecidedBy,
    }, ct);

    public Task HandleAsync(AttCompleted e, CancellationToken ct) => Send(e, WebhookCatalogue.AttestationCompleted, new JsonObject
    {
        ["attestationId"] = e.AttestationId, ["userId"] = e.UserId, ["documentId"] = e.DocumentId, ["versionId"] = e.VersionId, ["language"] = e.Language,
        ["late"] = e.Late, ["offline"] = e.Offline,
    }, ct);

    public Task HandleAsync(AttOverdue e, CancellationToken ct) => Send(e, WebhookCatalogue.AttestationOverdue, new JsonObject
    {
        ["attestationIds"] = new JsonArray(e.AttestationIds.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()),
    }, ct);

    public Task HandleAsync(ReviewDue e, CancellationToken ct) => Send(e, WebhookCatalogue.ReviewDue, new JsonObject
    {
        ["documentId"] = e.DocumentId, ["cycleId"] = e.CycleId, ["stage"] = e.Stage, ["ownerId"] = e.OwnerId,
    }, ct);

    public Task HandleAsync(ReviewEscalated e, CancellationToken ct) => Send(e, WebhookCatalogue.ReviewOverdue, new JsonObject
    {
        ["documentId"] = e.DocumentId, ["cycleId"] = e.CycleId,
    }, ct);

    public Task HandleAsync(ExceptionApproved e, CancellationToken ct) => Send(e, WebhookCatalogue.ExceptionApproved, new JsonObject
    {
        ["exceptionId"] = e.ExceptionId, ["code"] = e.Code, ["documentId"] = e.DocumentId, ["startDate"] = e.StartDate.ToString("yyyy-MM-dd"),
        ["expiryDate"] = e.ExpiryDate.ToString("yyyy-MM-dd"), ["riskLevel"] = e.RiskLevel,
    }, ct);

    public Task HandleAsync(ExceptionExpiring e, CancellationToken ct) => Send(e, WebhookCatalogue.ExceptionExpiring, new JsonObject
    {
        ["exceptionId"] = e.ExceptionId, ["code"] = e.Code, ["documentId"] = e.DocumentId, ["expiryDate"] = e.ExpiryDate.ToString("yyyy-MM-dd"), ["daysLeft"] = e.DaysLeft,
    }, ct);

    public Task HandleAsync(ExceptionExpired e, CancellationToken ct) => Send(e, WebhookCatalogue.ExceptionExpired, new JsonObject
    {
        ["exceptionId"] = e.ExceptionId, ["code"] = e.Code, ["documentId"] = e.DocumentId, ["expiryDate"] = e.ExpiryDate.ToString("yyyy-MM-dd"),
    }, ct);

    // Violation cases: the case id only (no category, document or reporter, VIO-03).
    public Task HandleAsync(CaseCreated e, CancellationToken ct) => Send(e, WebhookCatalogue.ViolationCreated, new JsonObject { ["caseId"] = e.CaseId }, ct);

    public Task HandleAsync(UserProvisioned e, CancellationToken ct) => Send(e, WebhookCatalogue.UserProvisioned, new JsonObject
    {
        ["userId"] = e.UserId, ["source"] = e.Source,
    }, ct);

    public Task HandleAsync(UserDeactivated e, CancellationToken ct) => Send(e, WebhookCatalogue.UserDeprovisioned, new JsonObject
    {
        ["userId"] = e.UserId, ["status"] = e.Status,
    }, ct);
}
