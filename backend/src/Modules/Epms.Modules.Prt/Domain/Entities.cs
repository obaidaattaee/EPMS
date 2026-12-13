using Epms.Kernel.Data;

namespace Epms.Modules.Prt.Domain;

public static class QuestionStatuses
{
    public const string Open = "open", Answered = "answered", Closed = "closed";
    public static readonly string[] All = [Open, Answered, Closed];
}

/// <summary>A question to a document's owner (PRT-04). Seen by the asker, the owner, the owner's delegates and policy administration only.</summary>
public sealed class OwnerQuestion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid VersionId { get; set; }
    public string? ClauseKey { get; set; }
    public string? ClauseNumber { get; set; }
    public Guid AskerId { get; set; }
    public string Body { get; set; } = "";
    public string Language { get; set; } = "en";
    public string Status { get; set; } = QuestionStatuses.Open;
    public string? AnswerBody { get; set; }
    public Guid? AnsweredBy { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public Guid? PromotedFaqId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
