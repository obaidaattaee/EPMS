using Epms.Kernel.Data;

namespace Epms.Modules.Trn.Domain;

/// <summary>The knowledge check of one document version (TRN-01, ATT-04). Frozen once the version is published (B5).</summary>
public sealed class Quiz : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VersionId { get; set; }
    public Guid DocumentId { get; set; }
    public int PassMark { get; set; } = QuizRules.DefaultPassMark;
    /// <summary>Null = unlimited.</summary>
    public int? AttemptsAllowed { get; set; } = QuizRules.DefaultAttempts;
    public bool Randomize { get; set; } = true;
    public bool DrawFromBank { get; set; }
    public int? DrawCount { get; set; }
    public string Status { get; set; } = QuizStatuses.Draft;
    public bool Frozen { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class Question : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid QuizId { get; set; }
    public int Order { get; set; }
    public string Type { get; set; } = QuestionTypes.Single;
    public string TextEn { get; set; } = "";
    public string? TextAr { get; set; }
    public string? ClauseKey { get; set; }
    public bool InBank { get; set; } = true;
    public string Source { get; set; } = AidSources.Human;
    public string? AiModel { get; set; }
    public Guid? AcceptedBy { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    /// <summary>An AI draft nobody accepted yet: never served, and the quiz can't be ready (BR-20).</summary>
    public bool IsPendingAi => Source == AidSources.Ai && AcceptedBy is null;
}

public sealed class QuestionOption : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid QuestionId { get; set; }
    public int Order { get; set; }
    public string TextEn { get; set; } = "";
    public string? TextAr { get; set; }
    public bool IsCorrect { get; set; }
}

/// <summary>One attempt. Immutable once submitted (trigger). <see cref="QuestionIds"/> and <see cref="OptionOrder"/> keep what was served.</summary>
public sealed class Attempt : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid QuizId { get; set; }
    public Guid VersionId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid UserId { get; set; }
    public Guid? AttestationId { get; set; }
    public bool Preview { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid[] QuestionIds { get; set; } = [];
    /// <summary>jsonb: question id → served option ids in order.</summary>
    public string OptionOrder { get; set; } = "{}";
    /// <summary>jsonb: question id → chosen option ids.</summary>
    public string? Answers { get; set; }
    /// <summary>Served questions answered exactly right (per-question statistics).</summary>
    public Guid[]? CorrectIds { get; set; }
    public int? Score { get; set; }
    public bool? Passed { get; set; }
    public string Language { get; set; } = "en";
}

/// <summary>An extra attempt granted by the owner or a policy admin (B5), audited.</summary>
public sealed class ExtraAttempt : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VersionId { get; set; }
    public Guid UserId { get; set; }
    public Guid GrantedBy { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset GrantedAt { get; set; }
}

/// <summary>Summary, one-page highlights (one row each) and FAQ items per version, EN + AR (TRN-02).</summary>
public sealed class LearningAid : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VersionId { get; set; }
    public string Kind { get; set; } = AidKinds.Summary;
    public int Order { get; set; }
    public string? QEn { get; set; }
    public string? QAr { get; set; }
    public string TextEn { get; set; } = "";
    public string? TextAr { get; set; }
    public string Source { get; set; } = AidSources.Human;
    public string? AiModel { get; set; }
    public Guid? AcceptedBy { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public string? SourceRef { get; set; }
    public bool IsPendingAi => Source == AidSources.Ai && AcceptedBy is null;
}

public sealed class LmsLink : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string TitleEn { get; set; } = "";
    public string? TitleAr { get; set; }
    public string Url { get; set; } = "";
    public string Kind { get; set; } = LmsKinds.Url;
    public Guid? LtiRegistrationId { get; set; }
    public bool RequiredBeforeAck { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class LmsCompletion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid LmsLinkId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public int? Score { get; set; }
    public string Source { get; set; } = "api";
    public string ExternalRef { get; set; } = "";
}

public static class QuizStatuses { public const string Draft = "draft", Ready = "ready"; }
public static class QuestionTypes
{
    public const string Single = "single", Multi = "multi", TrueFalse = "tf";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Single, Multi, TrueFalse };
}
public static class AidSources { public const string Human = "human", Ai = "ai", PromotedQuestion = "promoted_question"; }
public static class AidKinds
{
    public const string Summary = "summary", Highlights = "highlights", Faq = "faq_item";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Summary, Highlights, Faq };
}
public static class LmsKinds { public const string Url = "url", Lti13 = "lti13"; }
