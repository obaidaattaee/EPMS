using Epms.Kernel.Events;

namespace Epms.Modules.Trn.Contracts;

/// <summary>Keys this module checks (catalogue: packages/permissions/catalogue.json). Quiz statistics use the reports permission.</summary>
public static class TrnPermissions
{
    public const string Reports = "rpt.view";
    /// <summary>API-client scope for LMS completion ingest (TRN-03). Not a role permission: M20 issues it to OAuth clients.</summary>
    public const string CompletionsWrite = "trn.completions.write";
}

public sealed record QuizDraftOption(string TextEn, string? TextAr, bool IsCorrect);
public sealed record QuizDraft(string Type, string TextEn, string? TextAr, string? ClauseKey, IReadOnlyList<QuizDraftOption> Options);

/// <summary>AI-drafted questions handed in by M22 (AI-06). Stored as "AI draft — review": never served until a named person accepts them (BR-20).</summary>
public interface IQuizDraftSink
{
    Task<IReadOnlyList<Guid>> AddDraftsAsync(Guid versionId, IReadOnlyList<QuizDraft> questions, string model, CancellationToken ct);
}

/// <summary>AI-drafted summary or highlights from M22 (TRN-02). Hidden from readers until accepted.</summary>
public interface ILearningDraftSink
{
    /// <param name="kind">"summary" or "highlights" (bullets one per line).</param>
    Task SetDraftAsync(Guid versionId, string kind, string textEn, string? textAr, string model, CancellationToken ct);
}

/// <summary>Ask-the-owner answers promoted to FAQ items (M12, PRT-04). Lands on the given version, else the version in force.</summary>
public interface IFaqWriter
{
    Task<Guid> PromoteAsync(Guid documentId, Guid? versionId, string questionEn, string? questionAr, string answerEn, string? answerAr,
        string sourceQuestionId, CancellationToken ct);
}

// ── Integration events (docs/14) ─────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Trn.QuizAttempted")]
public sealed record QuizAttempted(Guid AttemptId, Guid UserId, Guid DocumentId, Guid VersionId, int Score, bool Passed) : IntegrationEvent;
[IntegrationEvent("Trn.QuizPassed")]
public sealed record QuizPassed(Guid AttemptId, Guid UserId, Guid DocumentId, Guid VersionId, int Score) : IntegrationEvent;
[IntegrationEvent("Trn.QuizFailedFinal")]
public sealed record QuizFailedFinal(Guid UserId, Guid DocumentId, Guid VersionId, int Attempts, int LastScore) : IntegrationEvent;
[IntegrationEvent("Trn.LmsCompletionRecorded")]
public sealed record LmsCompletionRecorded(Guid LinkId, Guid DocumentId, Guid UserId, DateTimeOffset CompletedAt, int? Score) : IntegrationEvent;
