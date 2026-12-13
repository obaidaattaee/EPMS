using Epms.Kernel.Events;

namespace Epms.Modules.Versions.Contracts;

public sealed record DocumentVersionInfo(Guid Id, Guid DocumentId, string Status, string ProvisionalLabel, Guid? BasedOnVersionId, string? BasedOnLabel,
    Guid AuthorId, IReadOnlyList<Guid> CoAuthorIds, IReadOnlyList<Guid> Editors, DateTimeOffset CreatedAt, DateTimeOffset? LastSavedAt, long Version)
{
    public bool IsDraft => Status == "draft";
    public bool CanBeEditedBy(Guid userId) => AuthorId == userId || CoAuthorIds.Contains(userId);

    // M05 detail (null until set).
    public string? Label { get; init; }
    public string? ChangeClass { get; init; }
    public string? ChangeSummaryEn { get; init; }
    public string? ChangeSummaryAr { get; init; }
    public string? WhatChangedEn { get; init; }
    public string? WhatChangedAr { get; init; }
    public bool WhatChangedAiSourced { get; init; }
    public bool WhatChangedConfirmed { get; init; }
    public Guid? RestoredFromVersionId { get; init; }
    public string? ContentHash { get; init; }
    public Guid? ApprovalRecordId { get; init; }
    public int SubmitCount { get; init; }
    public DateTimeOffset? SubmittedAt { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public DateOnly? EffectiveDate { get; init; }
    public DateTimeOffset? SupersededAt { get; init; }
    public DateTimeOffset? RetiredAt { get; init; }
    public DateTimeOffset? ArchivedAt { get; init; }
    /// <summary>Retention purge (M13): the content is gone, this row is the tombstone (id, label, hashes, dates).</summary>
    public DateTimeOffset? PurgedAt { get; init; }
    /// <summary>"v3.1" once submitted, else the provisional draft label.</summary>
    public string DisplayLabel => Label is { } l && Status != "draft" ? $"v{l}" : ProvisionalLabel;
}

/// <summary>Read versions (docs/14, owned by M05).</summary>
public interface IVersionQueries
{
    Task<DocumentVersionInfo?> GetAsync(Guid versionId, CancellationToken ct);
    /// <summary>The open draft of a document, if any.</summary>
    Task<DocumentVersionInfo?> GetDraftAsync(Guid documentId, CancellationToken ct);
    /// <summary>The version in force, if any.</summary>
    Task<DocumentVersionInfo?> GetPublishedAsync(Guid documentId, CancellationToken ct);
    /// <summary>Every version of a document, newest first (no visibility filter: callers apply VER-06).</summary>
    Task<IReadOnlyList<DocumentVersionInfo>> ListAsync(Guid documentId, CancellationToken ct);
    /// <summary>Everyone who saved content of the version (frozen at submit), for segregation of duties (BR-02, WF-09).</summary>
    Task<IReadOnlyList<Guid>> GetEditorsAsync(Guid versionId, CancellationToken ct);
    /// <summary>Every version in a status across documents, oldest change first (M12 "ready to publish"; no visibility filter).</summary>
    Task<IReadOnlyList<DocumentVersionInfo>> ListByStatusAsync(string status, CancellationToken ct);
}

public sealed record ChangeInfo(string? ChangeClass, string? SummaryEn, string? SummaryAr, string? WhatChangedEn, string? WhatChangedAr,
    string? WhatChangedAiInteractionId, bool WhatChangedConfirmed);

/// <summary>Start revisions, record who edited and set change info (docs/14). Callers check permissions; these enforce version rules.</summary>
public interface IVersionCommands
{
    /// <summary>Creates the draft version of a document. 409 draft_exists when a draft or a version in review is open.</summary>
    Task<DocumentVersionInfo> CreateDraftAsync(Guid documentId, Guid authorId, string? currentLabel, Guid? basedOnVersionId, CancellationToken ct);
    /// <summary>Adds users to the draft's editors (everyone who saved content; feeds SoD). Returns the users added now.</summary>
    Task<IReadOnlyList<Guid>> RecordEditorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, DateTimeOffset savedAt, CancellationToken ct);
    Task SetCoAuthorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
    /// <summary>Change class, summary and "What changed" of a draft (VER-02, VER-07).</summary>
    Task<DocumentVersionInfo> SetChangeInfoAsync(Guid versionId, ChangeInfo info, CancellationToken ct);
}

public sealed record PublishResult(Guid PublishedVersionId, Guid? SupersededVersionId, string ChangeClass);

/// <summary>
/// Version state machine (SRS §6.3), called in-process by M08 (submit, return, approve), M09 (publish, withdraw, retire) and M13 (archive)
/// inside their own transaction. Invalid moves → 409 invalid_version_transition.
/// </summary>
/// <summary>Version visibility and edit rights for other modules (M06 translations): the same VER-06 rules as the version endpoints.</summary>
public interface IVersionAccess
{
    /// <summary>The caller may see this version (404 rule).</summary>
    Task<bool> CanSeeAsync(Guid versionId, CancellationToken ct);
    /// <summary>The caller may edit this version's content: an author or co-author of the draft, or doc.edit on the document (all / owner).</summary>
    Task<bool> CanEditAsync(Guid versionId, CancellationToken ct);
    /// <summary>The caller reviews this document's versions without editing them (doc.view_drafts, approvers, auditors).</summary>
    Task<bool> CanReviewAsync(Guid versionId, CancellationToken ct);
}

public interface IVersionLifecycle
{
    /// <summary>Freezes the editors, checks change info, reserves the number and computes the content hash.</summary>
    Task<DocumentVersionInfo> SubmitAsync(Guid versionId, CancellationToken ct);
    Task<DocumentVersionInfo> ReturnToDraftAsync(Guid versionId, CancellationToken ct);
    /// <summary>409 hash_mismatch when the content changed since submit (an alert is raised).</summary>
    Task<DocumentVersionInfo> ApproveAsync(Guid versionId, Guid approvalRecordId, string expectedHash, CancellationToken ct);
    /// <summary>Supersedes the version in force in the same transaction; the caller (M09) writes the Pub.* events.</summary>
    Task<PublishResult> MarkPublishedAsync(Guid versionId, DateOnly effectiveDate, CancellationToken ct);
    Task<DocumentVersionInfo> WithdrawAsync(Guid versionId, CancellationToken ct);
    Task<DocumentVersionInfo> MarkRetiredAsync(Guid versionId, CancellationToken ct);
    Task<DocumentVersionInfo> ArchiveAsync(Guid versionId, CancellationToken ct);
    /// <summary>M13 retention: stamps an archived version as purged (its row stays as the tombstone). 409 unless archived.</summary>
    Task<DocumentVersionInfo> MarkPurgedAsync(Guid versionId, CancellationToken ct);
}

public sealed record DiffToken(string Op, string Text);
public sealed record ClauseDiff(string StableKey, string? NumberA, string? NumberB, string Change, bool Heading, string? SectionKey,
    string? TextA, string? TextB, IReadOnlyList<DiffToken> Tokens, string? MovedFrom);
public sealed record DiffSummary(int Added, int Removed, int Modified, int Moved, int Unchanged, IReadOnlyList<string> AffectedSections);
public sealed record VersionComparison(Guid AId, Guid BId, string Language, string Mode, IReadOnlyList<ClauseDiff> Clauses, DiffSummary Summary,
    string? TextA = null, string? TextB = null, IReadOnlyList<DiffToken>? TextTokens = null);

/// <summary>Clause-level compare of two versions of one document (VER-03), aligned by stable key with a word-level diff.</summary>
public interface IVersionDiff
{
    /// <summary>422 different_documents when the versions belong to different documents.</summary>
    Task<VersionComparison> CompareAsync(Guid aVersionId, Guid bVersionId, string language, CancellationToken ct);
    Task<DiffSummary> SummaryAsync(Guid aVersionId, Guid bVersionId, string language, CancellationToken ct);
}

public sealed record VersionClause(string StableKey, string Number, string Text, bool Heading, string? SectionKey, int Order);

/// <summary>Clauses of any version by stable key (docs/14). Published versions are immutable, so results can be cached by callers.</summary>
public interface IClauseReader
{
    Task<IReadOnlyList<VersionClause>> GetClausesAsync(Guid versionId, string language, CancellationToken ct);
    Task<VersionClause?> GetClauseAsync(Guid versionId, string stableKey, string language, CancellationToken ct);
}

// ── Port implemented by M04 Authoring (the content store), so Versions never references Authoring ─────────────────────

public sealed record VariantSnapshot(string Language, bool IsMaster, string ContentJson, string SourceMode, string? SourceFileSha256, string? SourceText);
public sealed record AttachmentSnapshot(Guid FileId, string? Sha256);
public sealed record VersionContentSnapshot(IReadOnlyList<VariantSnapshot> Variants, IReadOnlyList<AttachmentSnapshot> Attachments);

/// <summary>What Versions needs from the content store (M04): clause projections, a canonical snapshot for hashing, and a copy for restore.</summary>
public interface IVersionContentSource
{
    /// <summary>Headings and clauses of a version in reading order; falls back to the master language when the variant is missing.</summary>
    Task<IReadOnlyList<VersionClause>> GetClausesAsync(Guid versionId, string language, CancellationToken ct);
    Task<VersionContentSnapshot> GetSnapshotAsync(Guid versionId, CancellationToken ct);
    /// <summary>Languages that have a variant, master first.</summary>
    Task<IReadOnlyList<string>> GetLanguagesAsync(Guid versionId, CancellationToken ct);
    /// <summary>Copies all language variants and attachments of one version into a new draft version (same stable keys).</summary>
    Task CopyAsync(Guid fromVersionId, Guid toVersionId, Guid documentId, CancellationToken ct);
    /// <summary>Extracted text of uploaded sources of a version (search and the document-level compare).</summary>
    Task<IReadOnlyList<Epms.Modules.Lib.Contracts.PublishedAttachment>> GetSourceTextsAsync(Guid versionId, CancellationToken ct);
}

// ── Integration events (docs/14) ───────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Ver.VersionCreated")]
public sealed record VersionCreated(Guid VersionId, Guid DocumentId, string ProvisionalLabel, Guid? BasedOnVersionId, Guid? RestoredFromVersionId = null) : IntegrationEvent;
[IntegrationEvent("Ver.ChangeInfoSet")]
public sealed record VersionChangeInfoSet(Guid VersionId, Guid DocumentId, string? ChangeClass) : IntegrationEvent;
[IntegrationEvent("Ver.VersionSubmitted")]
public sealed record VersionSubmitted(Guid VersionId, Guid DocumentId, string Label, string ChangeClass, string ContentHash, IReadOnlyList<Guid> Editors) : IntegrationEvent;
[IntegrationEvent("Ver.VersionReturned")]
public sealed record VersionReturned(Guid VersionId, Guid DocumentId) : IntegrationEvent;
[IntegrationEvent("Ver.VersionApproved")]
public sealed record VersionApproved(Guid VersionId, Guid DocumentId, string Label, Guid ApprovalRecordId) : IntegrationEvent;
[IntegrationEvent("Ver.VersionRestored")]
public sealed record VersionRestored(Guid VersionId, Guid DocumentId, Guid RestoredFromVersionId) : IntegrationEvent;

// ── Seeding (demo and migration data only) ─────────────────────────────────────────────────────────────────────────

/// <summary>
/// What a seeded or migrated version looked like. <see cref="Status"/> is the target; the version walks the normal transitions to get
/// there (so the database guards still apply), and <see cref="ViaRetired"/> picks published → retired → archived over superseded.
/// </summary>
public sealed record SeedVersionSpec(string Label, string ChangeClass, string Status, DateTimeOffset At, string? SummaryEn = null, string? SummaryAr = null,
    string? WhatChangedEn = null, string? WhatChangedAr = null, Guid? WhatChangedConfirmedBy = null, string? WhatChangedAiInteractionId = null,
    bool ViaRetired = false);

/// <summary>Moves a draft whose content is already written to a historical status without workflow (seeders and importers only).</summary>
public interface IVersionSeeding
{
    Task<DocumentVersionInfo> FreezeAsync(Guid versionId, SeedVersionSpec spec, CancellationToken ct);
    /// <summary>Moves an already frozen seeded version further along (e.g. superseded → archived).</summary>
    Task<DocumentVersionInfo> MoveAsync(Guid versionId, string status, DateTimeOffset at, CancellationToken ct);
}
