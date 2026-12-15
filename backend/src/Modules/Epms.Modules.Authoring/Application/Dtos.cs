using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Modules.Authoring.Contracts;

namespace Epms.Modules.Authoring.Application;

public sealed record PersonRef(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor);

public sealed record EditorDocument(Guid Id, string Code, string TypeCode, string? TitleEn, string? TitleAr, string Status, string Classification,
    string MasterLanguage, PersonRef? Owner, string DepartmentCode, Guid CategoryId, int? ReviewFrequencyMonths, DateOnly? EffectiveDate,
    IReadOnlyList<string> FrameworkIds, JsonObject Custom, string? CurrentVersionLabel, long Version, IReadOnlyList<string>? Languages = null);

public sealed record EditorVersion(Guid Id, string Label, string Status, string? BasedOnLabel, PersonRef? Author, IReadOnlyList<PersonRef> CoAuthors,
    IReadOnlyList<Guid> Editors, DateTimeOffset? LastSavedAt);

public sealed record SourceFileView(Guid FileId, string Name, string ContentType, long Size, string Status, string? PreviewUrl, bool Convertible);

public sealed record EditorVariant(Guid Id, string Language, bool IsMaster, JsonObject Content, string SourceMode, SourceFileView? Source, int WordCount,
    int ClauseCount, DateTimeOffset? SavedAt, PersonRef? SavedBy, long Etag, int CollabEpoch);

public sealed record EditorView(EditorDocument Document, EditorVersion Version, EditorVariant Variant, IReadOnlyList<ClauseInfo> Clauses, bool CanEdit,
    bool CanManage, string? ReadOnlyReason, IReadOnlyDictionary<string, bool> Flags, string CollabUrl, string CollabDocument, IReadOnlyList<SubmitCheck> SubmitChecks,
    int MaxAttachmentMb, bool AllowDocxConvert, bool CanComment = false, IReadOnlyList<ClauseChangeInfo>? ClauseChanges = null);

/// <summary>"Changed by {editor} · {time}" for a clause changed in this version (G-M05-2).</summary>
public sealed record ClauseChangeInfo(string StableKey, PersonRef? ChangedBy, DateTimeOffset ChangedAt);

public sealed record DraftMeta(string? TitleEn, string? TitleAr, Guid? CategoryId, string? DepartmentCode, Guid? OwnerId, string? Classification,
    string? MasterLanguage, int? ReviewFrequencyMonths, IReadOnlyList<string>? FrameworkIds, JsonObject? Custom);

public sealed record CreateDraftRequest(string? TypeCode, DraftMeta? Meta, string? Start, Guid? SourceFileId, Guid? CloneOfDocumentId,
    bool CopyAttachments = false, string? FrameworkTemplateId = null, string? AiPrompt = null);

public sealed record DraftCreatedResult(Guid DocumentId, string Code, Guid VersionId);
public sealed record SaveContentRequest(JsonElement Content);
public sealed record CollabToken(string Token, string DocumentName, string Url, DateTimeOffset ExpiresAt, string Color);
public sealed record StateSaveRequest(string? State, JsonElement Content, IReadOnlyList<Guid>? Editors, bool Initial = false);
public sealed record StateLoad(string? State, JsonObject Content, bool Editable);
public sealed record AiDecisionRequest(string? StableKey, string? Decision, string? InteractionId);
public sealed record CoAuthorsRequest(IReadOnlyList<Guid>? UserIds);
public sealed record ImageUrl(string Url, DateTimeOffset? ExpiresAt);
