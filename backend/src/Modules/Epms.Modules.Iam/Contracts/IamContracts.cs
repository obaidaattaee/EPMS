using Epms.Kernel.Events;

namespace Epms.Modules.Iam.Contracts;

/// <summary>Permission keys (docs/14-module-contracts.md, SRS §10). Check these, never role keys (SDC-23).</summary>
public static class IamPermissions
{
    public const string ConfigOrg = "config.org";
    public const string UsersManage = "users.manage";
    public const string UsersImport = "users.import";
    public const string RolesManage = "roles.manage";
    public const string SodPolicyManage = "sod.policy.manage";
    public const string SecurityManage = "security.manage";
    public const string SelfService = Epms.Kernel.Security.KernelPermissions.SelfService;
}

// ── Cross-module services ────────────────────────────────────────────────────────────────────────────────────

/// <summary>A person as other modules see them: display names, unit and avatar hints. No secrets, no employee no.</summary>
public sealed record UserSummary(Guid Id, string NameEn, string? NameAr, string Email, string? OrgUnitCode, string? OrgUnitEn,
    string? OrgUnitAr, string? JobTitleEn, string? JobTitleAr, Guid? ManagerId, string Status, bool IsExternal, string Initials, string AvatarColor,
    string? PreferredLanguage = null)
{
    public string DisplayName(string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(NameAr) ? NameAr! : NameEn;
}

/// <summary>Read access to people (all modules).</summary>
public interface IUserDirectory
{
    Task<UserSummary?> GetAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<UserSummary>> GetManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
    Task<IReadOnlyList<UserSummary>> FindAsync(string query, int limit, CancellationToken ct);
    Task<UserSummary?> GetManagerAsync(Guid userId, CancellationToken ct);
    /// <summary>Direct and indirect reports of a manager (team scope).</summary>
    Task<IReadOnlyList<Guid>> ReportsOfAsync(Guid managerId, CancellationToken ct);
    /// <summary>Active users whose effective permissions include the key (never "by role name").</summary>
    Task<IReadOnlyList<UserSummary>> ListByPermissionAsync(string permission, CancellationToken ct);
    Task<IReadOnlyList<UserSummary>> ListByOrgUnitAsync(string orgUnitCode, CancellationToken ct);
    /// <summary>Active people per org unit code, location and job title (headcounts are computed, never stored).</summary>
    Task<OrgPeopleCounts> CountsAsync(CancellationToken ct);
    /// <summary>Active users matching every non-empty part of the filter (dynamic groups, audiences).</summary>
    Task<IReadOnlyList<Guid>> MatchAsync(UserFilter filter, CancellationToken ct);
    /// <summary>The tenant's roles (names for pickers such as workflow assignees). Configuration data, never used for checks (SDC-23).</summary>
    Task<IReadOnlyList<RoleSummary>> ListRolesAsync(CancellationToken ct);
    /// <summary>Active users who hold the role now (workflow "role" assignees resolve through this).</summary>
    Task<IReadOnlyList<UserSummary>> ListByRoleAsync(Guid roleId, CancellationToken ct);
    /// <summary>Active users whose effective permissions include the key, with the scopes they hold it in.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlySet<string>>> ScopesByPermissionAsync(string permission, CancellationToken ct);
    /// <summary>
    /// The attributes audience rules test (M09), for every active user or only the given ones (inactive ids are left out).
    /// One lean query: no names or e-mails, so it stays fast at 25,000 people.
    /// </summary>
    Task<IReadOnlyList<PersonFacts>> PeopleAsync(IReadOnlyCollection<Guid>? userIds, CancellationToken ct);
}

/// <summary>What an audience rule can test about one active person.</summary>
public sealed record PersonFacts(Guid Id, string? OrgUnitCode, string? JobTitleEn, Guid? LocationId, string EmploymentType, IReadOnlyList<Guid> RoleIds)
{
    public bool IsExternal => EmploymentType == UserEmploymentTypes.Of(UserEmployment.External);
}

public sealed record RoleSummary(Guid Id, string Key, string NameEn, string NameAr);

/// <summary>Employment types on user rows, as other modules filter by them (dynamic groups, audiences).</summary>
public enum UserEmployment { Employee, Contractor, Intern, External }

public static class UserEmploymentTypes
{
    public static string Of(UserEmployment kind) => kind.ToString().ToLowerInvariant();
    public static readonly IReadOnlyList<string> All = Enum.GetValues<UserEmployment>().Select(Of).ToList();
}

public sealed record OrgPeopleCounts(int Active, IReadOnlyDictionary<string, int> ByOrgUnitCode, IReadOnlyDictionary<Guid, int> ByLocation,
    IReadOnlyDictionary<string, int> ByJobTitleEn);

public sealed record UserFilter(IReadOnlyList<string>? OrgUnitCodes = null, IReadOnlyList<Guid>? LocationIds = null,
    IReadOnlyList<string>? JobTitlesEn = null, IReadOnlyList<string>? EmploymentTypes = null);

/// <summary>An org unit as IAM needs it (department pickers, the name cached on user rows).</summary>
public sealed record OrgUnitRef(Guid Id, string Code, string NameEn, string? NameAr);

/// <summary>
/// The tenant's org units. Implemented by M02 (which owns them); IAM falls back to the units found on user rows when no
/// implementation is registered. Declared here, not in M02, so the dependency points one way (M02 → M01).
/// </summary>
public interface IOrgUnitSource
{
    Task<IReadOnlyList<OrgUnitRef>> ListActiveAsync(CancellationToken ct);
}

/// <summary>Keeps org data cached on user rows in step with M02. Called by M02 inside its own transaction.</summary>
public interface IUserOrgCache
{
    /// <summary>Refreshes the unit id and names on every user of the unit code.</summary>
    Task RefreshUnitAsync(OrgUnitRef unit, CancellationToken ct);
    /// <summary>Seed helper: gives users without a location one of these, spread by weight (deterministic per user).</summary>
    Task AssignLocationsWhereMissingAsync(IReadOnlyList<(Guid LocationId, int Weight)> locations, CancellationToken ct);
}

public sealed record ProvisionedUser(string Email, string NameEn, string? NameAr, string? EmployeeNo, string? OrgUnitCode,
    string? OrgUnitEn, string? OrgUnitAr, string? ManagerEmail, string? JobTitleEn, string? JobTitleAr, string EmploymentType,
    string Source, IReadOnlyList<string>? RoleKeys = null);

public sealed record ProvisionResult(Guid UserId, bool Created, bool Changed);

/// <summary>Write side for provisioning sources: SCIM, HR and directory sync (M20) and the user importer.</summary>
public interface IUserProvisioning
{
    Task<ProvisionResult> UpsertAsync(ProvisionedUser user, CancellationToken ct);
    Task DeactivateAsync(Guid userId, string reason, CancellationToken ct);
    Task ReactivateAsync(Guid userId, CancellationToken ct);
    /// <summary>Sends the set-up e-mail to an invited local user (M19 first administrator). Runs inside the caller's unit of work.</summary>
    Task SendInvitationAsync(Guid userId, CancellationToken ct);
}

/// <summary>Single sign-on status for the M19 onboarding checklist ("Single sign-on" is done once an IdP is linked, TEN-06).</summary>
public interface IIdentityProviderStatus
{
    Task<int> ActiveCountAsync(CancellationToken ct);
}

public sealed record SodCheck(bool Allowed, string Reason);

/// <summary>Separation of duties (BR-02, BR-09). Every decision is audited, including when the policy is off.</summary>
public interface ISeparationOfDuties
{
    Task<bool> PolicyEnabledAsync(CancellationToken ct);
    /// <summary>BR-02: an author or editor of the version may not approve it.</summary>
    Task<SodCheck> CheckCanApproveAsync(Guid approverId, IReadOnlyCollection<Guid> versionEditors, CancellationToken ct);
    /// <summary>BR-09: the requester (and their direct manager, when alone) may not approve the exception.</summary>
    Task<SodCheck> CheckCanApproveExceptionAsync(Guid approverId, Guid requesterId, bool otherApproverInChain, CancellationToken ct);
}

/// <summary>What a resource exposes for scope checks (IAM-05).</summary>
public sealed record ResourceScope(
    Guid? OwnerId = null,
    IReadOnlyCollection<Guid>? AssigneeIds = null,
    IReadOnlyCollection<Guid>? AudienceUserIds = null,
    string? OrgUnitCode = null,
    Guid? LocationId = null,
    string Classification = "internal",
    Guid? SubjectUserId = null);

/// <summary>Where a module keeps the scope columns, so filters can be built for its table or index.</summary>
public sealed record ScopeColumns(
    string? Owner = "owner_id",
    string? Assignees = "assignee_ids",
    string? Audience = "audience_user_ids",
    string? Classification = "classification",
    string? SubjectUser = "subject_user_id");

public sealed record SqlFilter(string Sql, IReadOnlyList<object> Parameters);

/// <summary>
/// ABAC scope engine (IAM-05, RPT-03). The same rules as an in-memory check, a SQL fragment and an OpenSearch filter.
/// Restricted documents are visible only through explicit audience assignment; holding a role is not enough (BR-11).
/// </summary>
public interface IScopeEvaluator
{
    Task<bool> CanSeeAsync(string permission, ResourceScope resource, CancellationToken ct);
    Task<SqlFilter> BuildSqlFilterAsync(string permission, ScopeColumns columns, CancellationToken ct);
    Task<System.Text.Json.Nodes.JsonObject> BuildSearchFilterAsync(string permission, ScopeColumns columns, CancellationToken ct);
}

public sealed record CataloguePermission(string Key, string Group, string LabelEn, string LabelAr, string DescriptionEn,
    string DescriptionAr, IReadOnlyList<string> Scopes);

public sealed record CatalogueGroup(string Key, string LabelEn, string LabelAr);

/// <summary>Granular permissions grouped by module, with allowed scopes (M01 §5.3).</summary>
public interface IPermissionCatalogue
{
    IReadOnlyList<CatalogueGroup> Groups { get; }
    IReadOnlyList<CataloguePermission> Permissions { get; }
    CataloguePermission? Find(string key);
    bool Allows(string key, string scope);
}

// ── Integration events ───────────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Iam.UserProvisioned")] public sealed record UserProvisioned(Guid UserId, string Source) : IntegrationEvent;
[IntegrationEvent("Iam.UserUpdated")] public sealed record UserUpdated(Guid UserId, IReadOnlyList<string> Fields) : IntegrationEvent;
[IntegrationEvent("Iam.UserDeactivated")] public sealed record UserDeactivated(Guid UserId, string Status, string Reason) : IntegrationEvent;
[IntegrationEvent("Iam.UserReactivated")] public sealed record UserReactivated(Guid UserId) : IntegrationEvent;
[IntegrationEvent("Iam.RolesChanged")] public sealed record RolesChanged(IReadOnlyList<Guid> UserIds, IReadOnlyList<Guid> RoleIds) : IntegrationEvent;
[IntegrationEvent("Iam.SessionStarted")] public sealed record SessionStarted(Guid UserId, Guid SessionId, string AuthMethod) : IntegrationEvent;
[IntegrationEvent("Iam.SessionRevoked")] public sealed record SessionRevoked(Guid UserId, Guid SessionId, string Reason) : IntegrationEvent;
[IntegrationEvent("Iam.SecurityPolicyChanged")] public sealed record SecurityPolicyChanged(string Policy, IReadOnlyList<string> Fields) : IntegrationEvent;
