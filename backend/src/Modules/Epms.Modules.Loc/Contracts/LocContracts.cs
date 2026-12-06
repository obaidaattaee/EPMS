using Epms.Kernel.Events;

namespace Epms.Modules.Loc.Contracts;

/// <summary>One language of a version: status and counts (pct = current clauses / all clauses).</summary>
public sealed record LanguageStatus(string Language, string Status, bool Required, int Total, int Flagged, int Untranslated, int AiPending, int Pct,
    Guid? TranslationId, DateTimeOffset? MarkedCurrentAt);

/// <summary>Translation status per version and per document (docs/14 §M06): M03 column, M08 approval header, M09 gate, M17.</summary>
public interface ITranslationStatus
{
    Task<IReadOnlyList<LanguageStatus>> ForVersionAsync(Guid versionId, CancellationToken ct);
    /// <summary>The worst status across required languages of the document's working version (draft, else published).</summary>
    Task<string> ForDocumentAsync(Guid documentId, CancellationToken ct);
}

public sealed record LocalizationGateResult(bool Allowed, string Rule, IReadOnlyList<string> BlockingLanguages, IReadOnlyList<string> BannerLanguages);

/// <summary>Publication rule of the document type (LOC-04), asked by M09 before publishing.</summary>
public interface ILocalizationGate
{
    Task<LocalizationGateResult> CanPublishAsync(Guid versionId, CancellationToken ct);
}

/// <summary>Reader language (LOC-05). Notice: null, "master_only" (notice A) or "translation_outdated" (banner B).</summary>
public sealed record ReaderLanguageResult(string Lang, bool IsFallback, bool IsOutdated, string? Notice, string MasterLanguage,
    IReadOnlyList<string> Available, IReadOnlyList<string> OutdatedKeys);

public interface IReaderLanguage
{
    /// <summary>The language a user reads a document's published version in. M10 records it as the attestation language.</summary>
    Task<ReaderLanguageResult> ResolveAsync(Guid documentId, string? requestedLang, CancellationToken ct);
}

/// <summary>AI translation (M22, AI-05/BR-20): the suggestion enters as ai_pending and counts as not current until a human accepts it.</summary>
public interface ITranslationCommands
{
    Task ApplyAiSuggestionAsync(Guid translationId, string clauseKey, string text, string aiInteractionId, CancellationToken ct);
}

public static class LocFlags
{
    /// <summary>AI translate buttons (M22). Off until the AI assistant ships.</summary>
    public const string AiTranslate = "loc.ai_translate";
}

// ── Integration events (docs/14 §M06) ───────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Loc.TranslationStarted")] public sealed record TranslationStarted(Guid DocumentId, Guid VersionId, string Language, Guid TranslationId) : IntegrationEvent;
[IntegrationEvent("Loc.ClausesFlagged")] public sealed record ClausesFlagged(Guid DocumentId, Guid VersionId, string Language, IReadOnlyList<string> Keys) : IntegrationEvent;
[IntegrationEvent("Loc.ClauseResolved")] public sealed record ClauseResolved(Guid DocumentId, Guid VersionId, string Language, string Key, string Resolution) : IntegrationEvent;
[IntegrationEvent("Loc.TranslationStatusChanged")] public sealed record TranslationStatusChanged(Guid DocumentId, Guid VersionId, string Language, string Status) : IntegrationEvent;
[IntegrationEvent("Loc.TranslationMarkedCurrent")] public sealed record TranslationMarkedCurrent(Guid DocumentId, Guid VersionId, string Language, Guid By) : IntegrationEvent;
