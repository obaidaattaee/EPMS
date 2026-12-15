using System.Text.Json.Nodes;
using Epms.Kernel.Events;

namespace Epms.Modules.Authoring.Contracts;

public static class AutFlags
{
    /// <summary>Suggestion (track-changes) mode, decision D-2. Off by default: the Editing/Suggesting toggle stays hidden.</summary>
    public const string Suggestions = "aut.suggestions";
}

public sealed record ClauseInfo(string StableKey, string Number, bool IsHeading, string SectionKey, string TextPlain, string Html, bool AiSuggested);

public sealed record VariantInfo(Guid Id, Guid DocumentId, Guid VersionId, string Language, bool IsMaster, string SourceMode, Guid? SourceFileId,
    int WordCount, int ClauseCount, DateTimeOffset? SavedAt, long Etag);

/// <summary>Draft content and clauses (docs/14). Reads trust the caller; M05/M06/M09 check visibility themselves.</summary>
public interface IContentStore
{
    Task<VariantInfo?> GetVariantAsync(Guid versionId, string lang, CancellationToken ct);
    Task<IReadOnlyList<ClauseInfo>> GetClausesAsync(Guid versionId, string lang, CancellationToken ct);
    /// <summary>Canonical ProseMirror JSON without comment marks, for hashing (M05 freeze).</summary>
    Task<JsonObject?> GetCanonicalJsonAsync(Guid versionId, string lang, CancellationToken ct);
}

/// <summary>Skeleton: the master's sections and clauses with the same stable keys and no text (M06 translation start).</summary>
public enum VariantStart { Empty, Template, Clone, Skeleton }

/// <summary>Content editing for other modules (docs/14).</summary>
public interface IContentCommands
{
    Task<VariantInfo> CreateVariantAsync(Guid versionId, string lang, VariantStart start, Guid? cloneOfVersionId, CancellationToken ct);
    /// <summary>Copies every variant (same stable keys) and the attachments (by reference) into a new version.</summary>
    Task CopyForNewVersionAsync(Guid fromVersionId, Guid toVersionId, CancellationToken ct);
}

/// <summary>
/// Clause-level edits of a variant for the translation grid (M06). One clause is replaced inside the latest saved JSON, so two people
/// editing different clauses never overwrite each other. Callers check edit rights; the version must be a draft (409 version_locked).
/// </summary>
public interface IClauseEditor
{
    /// <summary>Sets the inline content of a clause (or a section heading). A key the variant lacks is inserted where the master has it.</summary>
    Task<VariantInfo> UpsertClauseAsync(Guid versionId, string lang, string stableKey, JsonArray content, Guid editor, CancellationToken ct);
    Task<VariantInfo> RemoveClauseAsync(Guid versionId, string lang, string stableKey, Guid editor, CancellationToken ct);
}

/// <summary>Extra pre-submit checks from other modules (M06 translation). Added after Authoring's own checks.</summary>
public interface ISubmitCheckProvider
{
    Task<IReadOnlyList<SubmitCheck>> GetChecksAsync(Guid versionId, CancellationToken ct);
}

/// <summary>The editor's pre-submit checks for a version (M08 submission gate). Trusts the caller: M08 checks submit rights first.</summary>
public interface ISubmitReadiness
{
    Task<IReadOnlyList<SubmitCheck>> ChecksAsync(Guid versionId, CancellationToken ct);
}

public sealed record AttachmentInfo(Guid Id, Guid VersionId, Guid FileId, string Name, string? TitleEn, string? TitleAr, string Kind, long Size,
    string ContentType, string Status);

/// <summary>Attachments per version (docs/14): M10 read proof, M03 Attachments tab.</summary>
public interface IAttachmentReader
{
    Task<IReadOnlyList<AttachmentInfo>> ListAsync(Guid versionId, CancellationToken ct);
    /// <summary>A signed download URL when the file is clean; null otherwise.</summary>
    Task<string?> SignedUrlAsync(Guid attachmentId, CancellationToken ct);
}

public sealed record ExportRequest(Guid DocumentId, Guid? VersionId, string Language, string Format, string? Watermark = null);
public sealed record ExportStatus(Guid Id, string Status, Guid? FileId, string? DownloadUrl, string? Error);

/// <summary>Branded PDF/DOCX export (AUT-07, docs/14). Async: Request returns a job; results are cached.</summary>
public interface IExportService
{
    Task<ExportStatus> RequestAsync(ExportRequest request, CancellationToken ct);
    Task<ExportStatus> GetAsync(Guid exportId, CancellationToken ct);
}

public sealed record TemplateSectionInfo(string Key, string TitleEn, string TitleAr, string? GuidanceEn, string? GuidanceAr, bool Mandatory, int Sort);
public sealed record TemplateInfo(Guid Id, string TypeCode, string NameEn, string NameAr, int Version, IReadOnlyList<TemplateSectionInfo> Sections);

/// <summary>Document templates and their mandatory sections (docs/14): M22 drafts from them.</summary>
public interface ITemplateCatalog
{
    Task<TemplateInfo?> GetActiveAsync(string typeCode, CancellationToken ct);
    Task<IReadOnlyList<TemplateInfo>> ListActiveAsync(CancellationToken ct);
}

/// <summary>One line of the pre-submit checks (editor slot "submitChecks"; M08 blocks submit while any is false).</summary>
public sealed record SubmitCheck(string Key, bool Ok);

// ── Integration events (docs/14 §M04) ───────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Aut.DraftCreated")] public sealed record DraftCreated(Guid DocumentId, Guid VersionId, string Start) : IntegrationEvent;
[IntegrationEvent("Aut.ContentSaved")] public sealed record ContentSaved(Guid DocumentId, Guid VersionId, Guid VariantId, string Language, IReadOnlyList<Guid> Editors) : IntegrationEvent;
[IntegrationEvent("Aut.ClauseStructureChanged")] public sealed record ClauseStructureChanged(Guid VersionId, Guid VariantId, IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed, bool Reordered) : IntegrationEvent;
[IntegrationEvent("Aut.CommentAdded")] public sealed record CommentAdded(Guid VariantId, Guid ThreadId, Guid CommentId, string? ClauseKey) : IntegrationEvent;
[IntegrationEvent("Aut.MentionRaised")] public sealed record MentionRaised(Guid VariantId, Guid ThreadId, Guid CommentId, IReadOnlyList<Guid> UserIds) : IntegrationEvent;
[IntegrationEvent("Aut.AttachmentAdded")] public sealed record AttachmentAdded(Guid VersionId, Guid AttachmentId, Guid FileId) : IntegrationEvent;
[IntegrationEvent("Aut.AttachmentRemoved")] public sealed record AttachmentRemoved(Guid VersionId, Guid AttachmentId, Guid FileId) : IntegrationEvent;
[IntegrationEvent("Aut.ExportReady")] public sealed record ExportReady(Guid ExportId, Guid DocumentId, string Format, Guid FileId) : IntegrationEvent;

/// <summary>M13: a review outcome of "minor" or "major" opens the next draft. Trusts the caller's permission check (Rev checks review rights).</summary>
public interface IRevisionStarter
{
    /// <summary>Opens (or reuses) the draft of the next version and sets its change class. Returns the draft version id.</summary>
    Task<Guid> StartRevisionAsync(Guid documentId, string changeClass, CancellationToken ct);
}

/// <summary>M13 retention: deletes the content (variants, clauses, comments, attachments) of a purged version. Its version row stays.</summary>
public interface IContentPurger
{
    /// <summary>Returns the file ids that were attached to the version (the caller deletes them when nothing else uses them).</summary>
    Task<IReadOnlyList<Guid>> PurgeContentAsync(Guid versionId, CancellationToken ct);
    /// <summary>True when any remaining (unpurged) attachment points at the file.</summary>
    Task<bool> FileInUseAsync(Guid fileId, CancellationToken ct);
}


public sealed record FrameworkOutlineControl(Guid Id, string Code, string? TitleEn, string? TitleAr);
public sealed record FrameworkOutlineDomain(string Code, string? NameEn, string? NameAr, IReadOnlyList<FrameworkOutlineControl> Controls);
public sealed record FrameworkOutline(string Key, string Short, string? NameEn, string? NameAr, IReadOnlyList<FrameworkOutlineDomain> Domains);
public sealed record FrameworkClauseLink(Guid ControlId, string ClauseStableKey, string ClauseNumber);

/// <summary>
/// "From a framework template" in the new-document wizard (AUT-09; M15 implements it). The outline gives one section per domain and one clause per
/// active control; once the draft exists, each clause is mapped to its control as partial coverage when the author may map the document.
/// </summary>
public interface IFrameworkTemplateSource
{
    /// <summary>The current version of the framework with this key (as the wizard lists them), optionally one domain; null when unknown.</summary>
    Task<FrameworkOutline?> OutlineAsync(string frameworkKey, string? domainCode, CancellationToken ct);
    /// <summary>Maps each clause to its control (coverage "partial"); returns how many were mapped (0 when the caller may not map).</summary>
    Task<int> MapDraftAsync(Guid documentId, IReadOnlyList<FrameworkClauseLink> links, CancellationToken ct);
}

/// <summary>
/// M08 → M04 (G-M04-2): whether a person holds an open approval task on a version under review. The assignee may read the version and comment
/// inline (never edit it, never resolve others' threads). With <c>includeDelegators</c>, someone who delegated the task also counts — for reading
/// only: once delegated, the delegate comments, not the delegator. Without M08 nobody does.
/// </summary>
public interface IVersionReviewers
{
    Task<bool> IsOpenReviewerAsync(Guid versionId, Guid userId, bool includeDelegators, CancellationToken ct);
}

internal sealed class NoVersionReviewers : IVersionReviewers
{
    public Task<bool> IsOpenReviewerAsync(Guid versionId, Guid userId, bool includeDelegators, CancellationToken ct) => Task.FromResult(false);
}
