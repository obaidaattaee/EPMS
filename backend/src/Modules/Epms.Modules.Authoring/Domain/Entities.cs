using Epms.Kernel.Data;

namespace Epms.Modules.Authoring.Domain;

public sealed class Template : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string TypeCode { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string ContentJson { get; set; } = "{}";
    public int Version { get; set; } = 1;
    public bool Active { get; set; } = true;
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class TemplateSection : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid TemplateId { get; set; }
    public string Key { get; set; } = "";
    public string TitleEn { get; set; } = "";
    public string TitleAr { get; set; } = "";
    public string? GuidanceEn { get; set; }
    public string? GuidanceAr { get; set; }
    public bool Mandatory { get; set; }
    public int Sort { get; set; }
}

public sealed class ContentVariant : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid VersionId { get; set; }
    public string Language { get; set; } = "en";
    public bool IsMaster { get; set; } = true;
    public byte[]? YdocState { get; set; }
    public int CollabEpoch { get; set; } = 1;
    public string ContentJson { get; set; } = "{}";
    public string? ContentHash { get; set; }
    public Guid? TemplateId { get; set; }
    public Guid? SourceFileId { get; set; }
    public string SourceMode { get; set; } = SourceModes.Editor;
    public string? SourceText { get; set; }
    public Guid? SourcePreviewFileId { get; set; }
    public int WordCount { get; set; }
    public int ClauseCount { get; set; }
    public DateTimeOffset? SavedAt { get; set; }
    public Guid? SavedBy { get; set; }
    public DateTimeOffset? EventAt { get; set; }
    public long Etag { get; set; } = 1;
}

public static class SourceModes
{
    public const string Editor = "editor", Uploaded = "uploaded";
}

public sealed class ClauseProjection : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid VariantId { get; set; }
    public string StableKey { get; set; } = "";
    public string SectionKey { get; set; } = "";
    public string Number { get; set; } = "";
    public bool IsHeading { get; set; }
    public string TextPlain { get; set; } = "";
    public string Html { get; set; } = "";
    public bool AiSuggested { get; set; }
    public int Order { get; set; }
    /// <summary>Last user whose save changed this clause in this version (G-M05-2); null when unchanged since the version began.</summary>
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
}

public sealed class CommentThread : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VariantId { get; set; }
    public string? ClauseKey { get; set; }
    public string? Quote { get; set; }
    public string? Anchor { get; set; }
    public string Status { get; set; } = "open";
    public bool Detached { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class Comment : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ThreadId { get; set; }
    public Guid AuthorId { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
}

public sealed class Attachment : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid VersionId { get; set; }
    public Guid FileId { get; set; }
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string Kind { get; set; } = "other";
    public int Sort { get; set; }
    public Guid? AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    /// <summary>File name and extracted text for search (G-M03-1); null until the clean file was read.</summary>
    public string? FileName { get; set; }
    public string? ExtractedText { get; set; }
}

public static class AttachmentKinds
{
    public static readonly string[] All = ["appendix", "form", "diagram", "checklist", "other"];
}

public sealed class ExportJob : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid? VersionId { get; set; }
    public string Language { get; set; } = "en";
    public string Format { get; set; } = "pdf";
    public string Watermark { get; set; } = "none";
    public string CacheKey { get; set; } = "";
    public string Status { get; set; } = "queued";
    public Guid? FileId { get; set; }
    public string? Error { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

public sealed class AutSettings : ITenantOwned
{
    public Guid TenantId { get; set; }
    public int MaxAttachmentMb { get; set; } = 50;
    public int AutosaveCeilingS { get; set; } = 30;
    public bool AllowDocxConvert { get; set; } = true;
    public long Version { get; set; } = 1;
}

/// <summary>Comment editing rules (M04 §5.1): edit within 10 minutes; delete only your own and only before replies.</summary>
public static class CommentRules
{
    public static readonly TimeSpan EditWindow = TimeSpan.FromMinutes(10);
    public static bool CanEdit(Comment c, Guid me, DateTimeOffset now) => c.AuthorId == me && now - c.CreatedAt <= EditWindow;
    public static bool CanDelete(Comment c, Guid me, bool hasLaterReplies) => c.AuthorId == me && !hasLaterReplies;
}
