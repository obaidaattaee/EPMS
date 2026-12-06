using Epms.Kernel.Data;

namespace Epms.Modules.Lib.Domain;

public sealed class Document : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = "";
    public string TypeCode { get; set; } = "";
    public Guid? ParentDocumentId { get; set; }
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string? SummaryEn { get; set; }
    public string? SummaryAr { get; set; }
    public Guid CategoryId { get; set; }
    public Guid OwnerId { get; set; }
    public string DepartmentCode { get; set; } = "";
    public string Classification { get; set; } = "internal";
    public string MasterLanguage { get; set; } = "en";
    public List<string> Languages { get; set; } = ["en"];
    public string Status { get; set; } = "draft";
    public int? ReviewFrequencyMonths { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public DateOnly? NextReviewDate { get; set; }
    public bool AttestationRequired { get; set; }
    public Guid? CurrentPublishedVersionId { get; set; }
    public string? CurrentVersionLabel { get; set; }
    public string TranslationStatus { get; set; } = "missing";
    public string Custom { get; set; } = "{}";
    public List<string> Tags { get; set; } = [];
    public List<string> FrameworkIds { get; set; } = [];
    public List<string> ControlIds { get; set; } = [];
    public List<string> Acl { get; set; } = [];
    public List<Guid> ReviewerIds { get; set; } = [];
    public bool EverApproved { get; set; }
    public bool OwnerInactive { get; set; }
    public string? ImportKey { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class DocumentRelation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FromId { get; set; }
    public Guid ToId { get; set; }
    public string Kind { get; set; } = "";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class RestrictedAssignment : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string PrincipalType { get; set; } = "user";
    public Guid PrincipalId { get; set; }
    public Guid? AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

public sealed class Favourite : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid DocumentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class RecentView : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid DocumentId { get; set; }
    public DateTimeOffset ViewedAt { get; set; }
}

public sealed class SavedView : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string Screen { get; set; } = "library";
    public string Name { get; set; } = "";
    public string Query { get; set; } = "{}";
    public bool IsDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class DocumentViewStat : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public DateOnly Day { get; set; }
    public int Views { get; set; }
}

public sealed class SeedClause : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string StableKey { get; set; } = "";
    public string Number { get; set; } = "";
    public bool Heading { get; set; }
    public string? TextEn { get; set; }
    public string? TextAr { get; set; }
    public int Sort { get; set; }
}

public sealed class AttachmentText : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid FileId { get; set; }
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset ExtractedAt { get; set; }
}
