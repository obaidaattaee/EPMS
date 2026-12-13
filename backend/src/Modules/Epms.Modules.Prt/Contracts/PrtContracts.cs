using Epms.Kernel.Events;

namespace Epms.Modules.Prt.Contracts;

/// <summary>
/// Permissions the portal checks (SDC-23). The catalogue (SRS §10) has no question-specific key, so answering any question and seeing every
/// question use policy administration (<c>pub.publish_retire</c>, held by the Policy Admin template), as M11 does for extra attempts (D-M12-3).
/// </summary>
public static class PrtPermissions
{
    public const string SelfService = "self.service";
    public const string ViewPublished = "doc.view_published";
    public const string Attest = "att.attest";
    public const string PublishRetire = "pub.publish_retire";
    public const string ReviewApprove = "wf.review_approve";
    public const string Edit = "doc.edit";
    public const string ViewStatus = "att.view_status";
    public const string ManageCampaigns = "att.manage_campaigns";
}

// ── Integration events (docs/14) ─────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Prt.QuestionAsked")]
public sealed record QuestionAsked(Guid QuestionId, Guid DocumentId, Guid AskerId, Guid OwnerId, string? ClauseKey) : IntegrationEvent;
[IntegrationEvent("Prt.QuestionAnswered")]
public sealed record QuestionAnswered(Guid QuestionId, Guid DocumentId, Guid AskerId, Guid AnsweredBy) : IntegrationEvent;
[IntegrationEvent("Prt.QuestionPromoted")]
public sealed record QuestionPromoted(Guid QuestionId, Guid DocumentId, Guid FaqId, Guid PromotedBy) : IntegrationEvent;
