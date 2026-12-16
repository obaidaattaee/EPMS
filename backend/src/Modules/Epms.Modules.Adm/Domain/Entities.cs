using Epms.Kernel.Data;

namespace Epms.Modules.Adm.Domain;

public static class OrgSources
{
    public const string Manual = "manual", Hr = "hr", Import = "import";
}

public sealed class OrgUnit : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public Guid? ParentId { get; set; }
    public Guid? HeadUserId { get; set; }
    public bool HeadVacant { get; set; }
    public string Source { get; set; } = OrgSources.Manual;
    public bool Active { get; set; } = true;
    public int Sort { get; set; } = 100;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Location : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? TimeZone { get; set; }
    public string Source { get; set; } = OrgSources.Manual;
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class JobTitle : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Source { get; set; } = OrgSources.Manual;
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class GroupKinds
{
    public const string Static = "static", Dynamic = "dynamic";
}

public sealed class Group : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Kind { get; set; } = GroupKinds.Static;
    /// <summary>Dynamic rule as JSON: { orgUnitCodes, locationIds, jobTitles, employmentTypes }.</summary>
    public string? Rule { get; set; }
    public string Source { get; set; } = OrgSources.Manual;
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class GroupMember : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public string? AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

public sealed class DocumentType : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Icon { get; set; } = "file-text";
    public string IdPattern { get; set; } = Domain.IdPattern.Default;
    public List<string> ParentTypeCodes { get; set; } = [];
    public string? ContentTemplateId { get; set; }
    public string? WorkflowTemplateId { get; set; }
    public string? WorkflowTemplateMinorId { get; set; }
    public int ReviewMonths { get; set; } = 12;
    public int RetentionYears { get; set; } = 7;
    public string PublishRule { get; set; } = "master_only_with_banner";
    public bool PriorVersionsVisible { get; set; }
    public bool HrDisciplinaryLink { get; set; }
    public bool AttestationDefault { get; set; } = true;
    public int Sort { get; set; } = 100;
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class MetadataField : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Key { get; set; } = "";
    public string LabelEn { get; set; } = "";
    public string LabelAr { get; set; } = "";
    public string? HelpEn { get; set; }
    public string? HelpAr { get; set; }
    public string Type { get; set; } = "text";
    /// <summary>JSON array of { value, en, ar }.</summary>
    public string Options { get; set; } = "[]";
    public bool Required { get; set; }
    public List<string> AppliesToTypeCodes { get; set; } = [];
    public int Sort { get; set; } = 100;
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Category : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Key { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Icon { get; set; } = "folder";
    public string Tone { get; set; } = "t-navy";
    public int Sort { get; set; } = 100;
    public bool Active { get; set; } = true;
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Tag : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Value { get; set; } = "";
    public string? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Classification : ITenantOwned
{
    public static readonly string[] Keys = ["public", "internal", "confidential", "restricted"];
    public const string Restricted = "restricted";

    public Guid TenantId { get; set; }
    public string Key { get; set; } = "";
    public string LabelEn { get; set; } = "";
    public string LabelAr { get; set; } = "";
    public string DescriptionEn { get; set; } = "";
    public string DescriptionAr { get; set; } = "";
    public bool PublicUrlAllowed { get; set; }
    public bool Watermark { get; set; }
    public bool ReadLogged { get; set; }
    public bool NoEmailContent { get; set; }
    public bool ExplicitAssignment { get; set; }
    public int Sort { get; set; }
    public long Version { get; set; } = 1;

    /// <summary>BR-11 and NTF-04: these flags are fixed for restricted documents.</summary>
    public static IReadOnlyList<string> LockedFlags(string key) => key == Restricted ? ["explicitAssignment", "noEmailContent"] : [];
}

public sealed class CalendarSettings : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string TimeZone { get; set; } = "Asia/Riyadh";
    /// <summary>Bit 0 = Sunday … bit 6 = Saturday. KSA default Sun–Thu = 31.</summary>
    public int WorkingDays { get; set; } = WorkingCalendar.SundayToThursday;
    public string Display { get; set; } = "both";
    public long Version { get; set; } = 1;
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class Holiday : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public bool RecurringHijri { get; set; }
    public int Year { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ReminderPolicyRow : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>JSON array of ReminderStep.</summary>
    public string Steps { get; set; } = "[]";
    public int? RepeatEveryDays { get; set; }
    public int? DefaultDueDays { get; set; }
    public bool CountWorkingDays { get; set; }
    public int? MaxMonths { get; set; }
    public long Version { get; set; } = 1;
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class BrandingSettings : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid? LogoFileId { get; set; }
    public string PrimaryColor { get; set; } = "#00684A";
    public string FontLatin { get; set; } = "Figtree";
    public string FontArabic { get; set; } = "Almarai";
    public string? WatermarkTextEn { get; set; }
    public string? WatermarkTextAr { get; set; }
    public string? ExportFooterEn { get; set; }
    public string? ExportFooterAr { get; set; }
    /// <summary>External-portal override (G-M09-2): shown to external users instead of the tenant logo / colour when set.</summary>
    public Guid? ExternalLogoFileId { get; set; }
    public string? ExternalPrimaryColor { get; set; }
    public long Version { get; set; } = 1;
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public static class ConfigAreas
{
    public const string Org = "org", DocTypes = "doc_types", Metadata = "metadata", Taxonomy = "taxonomy", Calendar = "calendar",
        Reminders = "reminders", Branding = "branding", Security = "security", Workflow = "workflow", Ai = "ai", Exceptions = "exceptions";
    /// <summary>Areas a holder of config.documents (without config.org) may see and roll back.</summary>
    public static readonly string[] DocumentSetup = [DocTypes, Metadata, Taxonomy, Reminders, Calendar, Exceptions];
    public static readonly string[] All = [Org, DocTypes, Metadata, Taxonomy, Calendar, Reminders, Branding, Security, Workflow, Ai, Exceptions];
}

public sealed class ConfigVersion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Area { get; set; } = "";
    public string ObjectKey { get; set; } = "";
    public int VersionNo { get; set; }
    /// <summary>JSON snapshot of the object after the change; null when the object was deleted.</summary>
    public string? Snapshot { get; set; }
    public bool Restorable { get; set; } = true;
    public string? ChangedBy { get; set; }
    public string? ChangedByName { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public string SummaryEn { get; set; } = "";
    public string SummaryAr { get; set; } = "";
    public Guid? RollbackOf { get; set; }
}
