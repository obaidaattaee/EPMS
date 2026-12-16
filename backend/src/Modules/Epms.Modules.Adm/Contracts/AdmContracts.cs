using System.Text.Json.Nodes;
using Epms.Kernel.Events;
using Epms.Kernel.Time;

namespace Epms.Modules.Adm.Contracts;

/// <summary>Permission keys M02 checks (SRS §10). Never role keys (SDC-23).</summary>
public static class AdmPermissions
{
    /// <summary>Organization, branding and every configuration-history area.</summary>
    public const string ConfigOrg = "config.org";
    /// <summary>Document types, metadata, taxonomy, reminders and the working calendar.</summary>
    public const string ConfigDocuments = "config.documents";
    /// <summary>Authors: read setup, preview IDs, create tags.</summary>
    public const string DocEdit = "doc.edit";
    public const string ImportRun = "import.run";
}

// ── Organisation ─────────────────────────────────────────────────────────────────────────────────────────────

public sealed record OrgUnitInfo(Guid Id, string Code, string NameEn, string NameAr, Guid? ParentId, string? ParentCode, Guid? HeadUserId,
    bool HeadVacant, bool Active, string Source);
public sealed record LocationInfo(Guid Id, string NameEn, string NameAr, string? City, string? Country, string? TimeZone, bool Active);
public sealed record JobTitleInfo(Guid Id, string NameEn, string NameAr, bool Active);
public sealed record GroupInfo(Guid Id, string NameEn, string NameAr, string Kind, bool Active);

/// <summary>Org structure for every module: tree, heads, locations, titles, groups and membership (docs/14).</summary>
public interface IOrgDirectory
{
    Task<IReadOnlyList<OrgUnitInfo>> UnitsAsync(CancellationToken ct);
    Task<OrgUnitInfo?> GetUnitAsync(string code, CancellationToken ct);
    /// <summary>Parent, grandparent… up to the root (nearest first).</summary>
    Task<IReadOnlyList<OrgUnitInfo>> AncestorsAsync(string code, CancellationToken ct);
    /// <summary>Every unit below this one (any depth), not including it.</summary>
    Task<IReadOnlyList<OrgUnitInfo>> DescendantsAsync(string code, CancellationToken ct);
    /// <summary>The unit's head, or the nearest ancestor's head when the unit has none or it is vacant.</summary>
    Task<Guid?> HeadOfUnitAsync(string code, CancellationToken ct);
    Task<IReadOnlyList<LocationInfo>> LocationsAsync(CancellationToken ct);
    Task<IReadOnlyList<JobTitleInfo>> JobTitlesAsync(CancellationToken ct);
    Task<IReadOnlyList<GroupInfo>> GroupsAsync(CancellationToken ct);
    /// <summary>Members of a group; dynamic groups are resolved against the user directory now.</summary>
    Task<IReadOnlyList<Guid>> GroupMembersAsync(Guid groupId, CancellationToken ct);
    Task<IReadOnlyList<GroupInfo>> GroupsOfUserAsync(Guid userId, CancellationToken ct);

    /// <summary>Active group ids of many users at once: each dynamic rule is evaluated once, not once per user.</summary>
    async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GroupIdsOfUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        foreach (var id in userIds.Distinct()) result[id] = (await GroupsOfUserAsync(id, ct)).Select(g => g.Id).ToList();
        return result;
    }
}

public sealed record OrgUnitUpsert(string Code, string NameEn, string NameAr, string? ParentCode, Guid? HeadUserId, string Source);
public sealed record NamedUpsert(string NameEn, string NameAr, string Source);
public sealed record UpsertResult(Guid Id, bool Created, bool Changed);

/// <summary>Write side for HR and directory sync (M20) and M02's own importers. Every call is audited and snapshotted.</summary>
public interface IOrgDirectoryWriter
{
    Task<UpsertResult> UpsertUnitAsync(OrgUnitUpsert unit, CancellationToken ct);
    Task DeactivateUnitAsync(string code, CancellationToken ct);
    Task<UpsertResult> UpsertLocationAsync(NamedUpsert location, CancellationToken ct);
    Task<UpsertResult> UpsertJobTitleAsync(NamedUpsert title, CancellationToken ct);
    Task<UpsertResult> UpsertGroupAsync(NamedUpsert group, CancellationToken ct);
    /// <summary>Replaces a static group's members.</summary>
    Task SetGroupMembersAsync(Guid groupId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

// ── Document setup ───────────────────────────────────────────────────────────────────────────────────────────

public static class PublishRules
{
    public const string AllTranslationsCurrent = "all_translations_current";
    public const string MasterOnlyWithBanner = "master_only_with_banner";
}

public sealed record DocumentTypeInfo(string Code, string NameEn, string NameAr, string Icon, string IdPattern, IReadOnlyList<string> ParentTypeCodes,
    string? ContentTemplateId, string? WorkflowTemplateId, string? WorkflowTemplateMinorId, int ReviewMonths, int RetentionYears, string PublishRule,
    bool PriorVersionsVisible, bool HrDisciplinaryLink, bool AttestationDefault, IReadOnlyList<string> MetadataFieldKeys, bool Active, long Version);

/// <summary>Document types and their rules (M03–M14). Changes apply to new documents only.</summary>
public interface IDocumentTypeCatalogue
{
    Task<IReadOnlyList<DocumentTypeInfo>> ListAsync(bool includeInactive, CancellationToken ct);
    Task<DocumentTypeInfo?> GetAsync(string code, CancellationToken ct);
}

/// <summary>LIB-03 / BR-15: document codes from the type's ID pattern; a code is never issued twice.</summary>
public interface IDocumentCodeGenerator
{
    /// <summary>
    /// Allocates the next code (e.g. POL-IT-0016). The allocation commits on its own, so a rolled-back creation leaves a gap
    /// and the code is never reused.
    /// </summary>
    Task<string> NextAsync(string typeCode, string deptCode, CancellationToken ct);
    /// <summary>The code <see cref="NextAsync"/> would return now, without consuming it.</summary>
    Task<string> PreviewAsync(string typeCode, string deptCode, CancellationToken ct);
}

public static class MetadataFieldTypes
{
    public const string Text = "text", Number = "number", Date = "date", SingleSelect = "single_select", MultiSelect = "multi_select",
        User = "user", OrgUnit = "org_unit";
    public static readonly string[] All = [Text, Number, Date, SingleSelect, MultiSelect, User, OrgUnit];
}

public sealed record MetadataOption(string Value, string En, string Ar);
public sealed record MetadataFieldInfo(Guid Id, string Key, string LabelEn, string LabelAr, string? HelpEn, string? HelpAr, string Type,
    IReadOnlyList<MetadataOption> Options, bool Required, IReadOnlyList<string> AppliesToTypeCodes, int Sort, bool Active);
public sealed record MetadataError(string Key, string Code, string MessageEn, string MessageAr);
public sealed record MetadataValidation(bool Ok, IReadOnlyList<MetadataError> Errors);

/// <summary>Custom metadata per document type: fields, labels and validation of a values bag (M03, M04).</summary>
public interface IMetadataSchema
{
    Task<IReadOnlyList<MetadataFieldInfo>> FieldsForAsync(string typeCode, CancellationToken ct);
    /// <summary>Checks required fields, value types and options. Unknown keys are errors.</summary>
    Task<MetadataValidation> ValidateAsync(string typeCode, JsonObject values, CancellationToken ct);
}

public sealed record CategoryInfo(Guid Id, string Key, string NameEn, string NameAr, string Icon, string Tone, bool Active);
public sealed record TagInfo(Guid Id, string Value);
public sealed record ClassificationInfo(string Key, string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr,
    bool PublicUrlAllowed, bool Watermark, bool ReadLogged, bool NoEmailContent, bool ExplicitAssignment);

/// <summary>Categories, tags and classification labels with their rule flags (M03, M04, M07, M09).</summary>
public interface ITaxonomy
{
    Task<IReadOnlyList<CategoryInfo>> CategoriesAsync(CancellationToken ct);
    Task<IReadOnlyList<TagInfo>> TagsAsync(string? query, CancellationToken ct);
    Task<IReadOnlyList<ClassificationInfo>> ClassificationsAsync(CancellationToken ct);
    Task<ClassificationInfo> ClassificationAsync(string key, CancellationToken ct);
}

// ── Time rules ───────────────────────────────────────────────────────────────────────────────────────────────

public sealed record HolidayInfo(Guid Id, string NameEn, string NameAr, DateOnly From, DateOnly To, bool RecurringHijri, int Year);
public sealed record CalendarInfo(string TimeZone, IReadOnlyList<DayOfWeek> WorkingDays, string Display, IReadOnlyList<HolidayInfo> Holidays, long Version);

/// <summary>
/// The tenant's working calendar (ADM-07, ARC-02): time zone, working days, public holidays (including ones that recur on
/// a Hijri date) and Hijri formatting. Implements the kernel <see cref="ICalendar"/> for schedulers.
/// </summary>
public interface ITenantCalendar : ICalendar
{
    Task<CalendarInfo> GetAsync(CancellationToken ct);
    Task<bool> IsWorkingDayAsync(DateOnly day, CancellationToken ct);
    /// <summary>Adds working days (skipping weekends and holidays) or plain calendar days.</summary>
    Task<DateOnly> AddDaysAsync(DateOnly start, int days, bool workingDaysOnly, CancellationToken ct);
    /// <summary>"Thu 3 Dec 2026 · 23 Jumada II 1448" (display both), Gregorian or Hijri only, in English or Arabic.</summary>
    string Format(DateOnly day, string language, string? display = null);
}

public static class ReminderKinds
{
    public const string Attestation = "attestation", Review = "review", ApprovalSla = "approval_sla", ExceptionExpiry = "exception_expiry",
        OwnershipTransfer = "ownership_transfer";
    public static readonly string[] All = [Attestation, Review, ApprovalSla, ExceptionExpiry, OwnershipTransfer];
}

public static class ReminderTargets
{
    public const string Assignee = "assignee", Owner = "owner", LineManager = "line_manager", DepartmentHead = "department_head",
        AssigneeManager = "assignee_manager", Requester = "requester", RegisterFlag = "register_flag";
    public static readonly string[] All = [Assignee, Owner, LineManager, DepartmentHead, AssigneeManager, Requester, RegisterFlag];
}

/// <summary>One step of a rule set: <c>offsetDays</c> relative to the anchor (negative = before), what to do and for whom.</summary>
public sealed record ReminderStep(int OffsetDays, string Anchor, string Action, string Target);
public sealed record ReminderPolicyInfo(string Kind, IReadOnlyList<ReminderStep> Steps, int? RepeatEveryDays, int? DefaultDueDays,
    bool CountWorkingDays, int? MaxMonths, long Version);
public sealed record ScheduledReminder(DateOnly Date, ReminderStep Step);

/// <summary>Tenant rule sets for reminders, escalations and SLAs (M08, M10, M13, M14). Durations never live in code (SDC-08).</summary>
public interface IReminderPolicy
{
    Task<ReminderPolicyInfo> GetAsync(string kind, CancellationToken ct);
    /// <summary>The dated steps for an item due on <paramref name="due"/>, computed with the working calendar when the rule counts working days.</summary>
    Task<IReadOnlyList<ScheduledReminder>> ScheduleAsync(string kind, DateOnly due, CancellationToken ct);
    /// <summary>The due date for an item assigned on <paramref name="assigned"/> (default due days, working or calendar).</summary>
    Task<DateOnly> DueDateAsync(string kind, DateOnly assigned, CancellationToken ct);
}

public sealed record BrandingInfo(Guid? LogoFileId, string PrimaryColor, string PrimaryColorDark, string FontLatin, string FontArabic,
    string? WatermarkTextEn, string? WatermarkTextAr, string? ExportFooterEn, string? ExportFooterAr, long Version);

/// <summary>Tenant identity for the shell, exports (M04) and e-mail layouts (M07).</summary>
public interface IBranding
{
    Task<BrandingInfo> GetAsync(CancellationToken ct);
}

// ── Extension points ─────────────────────────────────────────────────────────────────────────────────────────

public sealed record TemplateOption(string Id, string NameEn, string NameAr);

/// <summary>
/// Templates a document type can link to: workflow templates (M08) and content templates (M04). M02 ships placeholder workflow
/// options until M08 registers the real catalogue.
/// </summary>
public interface ILinkedTemplateSource
{
    /// <summary>"workflow" or "content".</summary>
    string Kind { get; }
    Task<IReadOnlyList<TemplateOption>> ListAsync(CancellationToken ct);
}

public sealed record ConfigUsage(IReadOnlyDictionary<string, int> DocumentsByType, IReadOnlyDictionary<string, int> DocumentsByCategory,
    IReadOnlyDictionary<string, int> DocumentsByClassification, IReadOnlyDictionary<string, int> DocumentsByMetadataField,
    IReadOnlyDictionary<string, int> DocumentsByOrgUnit)
{
    public static readonly ConfigUsage None = new(new Dictionary<string, int>(), new Dictionary<string, int>(), new Dictionary<string, int>(),
        new Dictionary<string, int>(), new Dictionary<string, int>());
}

/// <summary>Counts of documents using each setting, for "in use" guards. Implemented by M03; zero until then.</summary>
public interface IConfigUsageCounter
{
    Task<ConfigUsage> CountAsync(CancellationToken ct);
}

/// <summary>
/// ADM-10 for configuration that other modules own (workflow templates): a read-only entry in the configuration history, recorded in the
/// caller's unit of work. The owning module keeps its own versions; rollback happens there, not from the history.
/// </summary>
public interface IConfigHistoryRecorder
{
    /// <summary>The "Workflow" area of the configuration history (config.org).</summary>
    public const string WorkflowArea = "workflow";
    /// <summary>The "Exceptions" area (settings and routing table, G-M14-4; config.documents).</summary>
    public const string ExceptionsArea = "exceptions";
    Task RecordAsync(string area, string objectKey, object snapshot, string summaryEn, string summaryAr, CancellationToken ct);
}

// ── Integration events ───────────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Adm.OrgUnitChanged")] public sealed record OrgUnitChanged(Guid UnitId, string Code, string Change) : IntegrationEvent;
[IntegrationEvent("Adm.OrgMembershipChanged")] public sealed record OrgMembershipChanged(string Kind, Guid ObjectId, IReadOnlyList<Guid> Added,
    IReadOnlyList<Guid> Removed) : IntegrationEvent;
[IntegrationEvent("Adm.DocumentTypeChanged")] public sealed record DocumentTypeChanged(string Code, string Change) : IntegrationEvent;
[IntegrationEvent("Adm.MetadataSchemaChanged")] public sealed record MetadataSchemaChanged(string FieldKey, string Change) : IntegrationEvent;
[IntegrationEvent("Adm.TaxonomyChanged")] public sealed record TaxonomyChanged(string Kind, string Key, string Change) : IntegrationEvent;
[IntegrationEvent("Adm.CalendarChanged")] public sealed record CalendarChanged(long Version) : IntegrationEvent;
[IntegrationEvent("Adm.ReminderPolicyChanged")] public sealed record ReminderPolicyChanged(string Kind, long Version) : IntegrationEvent;
[IntegrationEvent("Adm.BrandingChanged")] public sealed record BrandingChanged(long Version) : IntegrationEvent;
[IntegrationEvent("Adm.ConfigVersionCreated")] public sealed record ConfigVersionCreated(Guid VersionId, string Area, string ObjectKey, int VersionNo,
    Guid? RollbackOf) : IntegrationEvent;
