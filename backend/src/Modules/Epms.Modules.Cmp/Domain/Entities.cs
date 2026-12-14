using Epms.Kernel.Data;

namespace Epms.Modules.Cmp.Domain;

public sealed class Framework : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    /// <summary>Family key shared by every version (documents carry it in lib.document.framework_ids).</summary>
    public string Key { get; set; } = "";
    public string Short { get; set; } = "";
    public string? NameEn { get; set; }
    public string? NameAr { get; set; }
    public string? AuthorityEn { get; set; }
    public string? AuthorityAr { get; set; }
    public string Version { get; set; } = "";
    public string Kind { get; set; } = FrameworkKinds.Regulatory;
    public string Color { get; set; } = "";
    public bool Active { get; set; } = true;
    public Guid? PredecessorId { get; set; }
    public Guid? SupersededById { get; set; }
    public Guid? ImportedFromFileId { get; set; }
    public Guid? ImportJobId { get; set; }
    public int? LastPct { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public long RowVersion { get; set; } = 1;

    public string Name(string lang) => (lang == "ar" ? NameAr ?? NameEn : NameEn ?? NameAr) ?? Short;
}

public sealed class FrameworkDomain : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FrameworkId { get; set; }
    public string Code { get; set; } = "";
    public string? NameEn { get; set; }
    public string? NameAr { get; set; }
    public int Sort { get; set; }
}

public sealed class Control : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FrameworkId { get; set; }
    public Guid DomainId { get; set; }
    public string Code { get; set; } = "";
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string? TextEn { get; set; }
    public string? TextAr { get; set; }
    public int Sort { get; set; }
    public string Status { get; set; } = ControlStatuses.Active;
    public long RowVersion { get; set; } = 1;

    public string Title(string lang) => (lang == "ar" ? TitleAr ?? TitleEn : TitleEn ?? TitleAr) ?? Code;
}

public sealed class Mapping : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ControlId { get; set; }
    public Guid DocumentId { get; set; }
    public string? ClauseStableKey { get; set; }
    /// <summary>The clause number when the mapping was made (display only; the stable key is the identity).</summary>
    public string? ClauseNumber { get; set; }
    public string Coverage { get; set; } = CoverageLevels.Full;
    public Guid MappedBy { get; set; }
    public DateTimeOffset MappedAt { get; set; }
    public bool AiSuggested { get; set; }
    public Guid? SuggestionId { get; set; }
    public string? Note { get; set; }
    public string[] ExternalRefs { get; set; } = [];
}

public sealed class Equivalence : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ControlA { get; set; }
    public Guid ControlB { get; set; }
    public string? BasisEn { get; set; }
    public string? BasisAr { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ImportJob : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FileId { get; set; }
    public string FileName { get; set; } = "";
    public string Format { get; set; } = "";
    public string[] Headers { get; set; } = [];
    public string? ColumnMap { get; set; }
    public string Status { get; set; } = ImportStatuses.Uploaded;
    public string? Report { get; set; }
    public Guid? TargetFrameworkId { get; set; }
    public Guid? ResultFrameworkId { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class FrameworkChange : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FrameworkId { get; set; }
    public Guid PredecessorId { get; set; }
    public string Change { get; set; } = "";
    public string ControlCode { get; set; } = "";
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string Diff { get; set; } = "{}";
    public Guid[] ImpactedDocumentIds { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class MappingSuggestion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string? ClauseStableKey { get; set; }
    public string? ClauseNumber { get; set; }
    public string? ExcerptEn { get; set; }
    public string? ExcerptAr { get; set; }
    public Guid ControlId { get; set; }
    public decimal Confidence { get; set; }
    public string Model { get; set; } = "";
    public string Status { get; set; } = SuggestionStatuses.New;
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? MappingId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CoverageSnapshot : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid FrameworkId { get; set; }
    public DateOnly Date { get; set; }
    public int Controls { get; set; }
    public int Mapped { get; set; }
    public int Full { get; set; }
    public int Partial { get; set; }
    public string ByDomain { get; set; } = "[]";
}

public sealed class CmpSettings : ITenantOwned
{
    public Guid TenantId { get; set; }
    public bool CountEquivalenceAsCoverage { get; set; } = true;
}

public static class FrameworkKinds
{
    public const string Regulatory = "regulatory";
    public const string Internal = "internal";
    public static bool Valid(string? k) => k is Regulatory or Internal;
}

public static class ControlStatuses
{
    public const string Active = "active";
    public const string Removed = "removed_in_new_version";
}

public static class CoverageLevels
{
    public const string Full = "full";
    public const string Partial = "partial";
    public const string None = "none";
    public static bool ValidMapping(string? c) => c is Full or Partial;
}

public static class ImportStatuses
{
    public const string Uploaded = "uploaded";
    public const string Mapped = "mapped";
    public const string Validated = "validated";
    public const string Saved = "saved";
    public const string Failed = "failed";
}

public static class SuggestionStatuses
{
    public const string New = "new";
    public const string Accepted = "accepted";
    public const string Dismissed = "dismissed";
}

/// <summary>The chart palette (DESIGN.md, fixed order) frameworks pick their colour from, plus the teal the mockup uses for internal sets.</summary>
public static class FrameworkColors
{
    public static readonly string[] Palette = ["#00684A", "#016BF8", "#00A35C", "#7B3FF2", "#FA6E39", "#F06BB8", "#A8B3BC", "#3D4F9F", "#00869B"];
    public static bool Valid(string? c) => c is not null && Palette.Contains(c, StringComparer.OrdinalIgnoreCase);
}
