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
    string? OrgUnitAr, string? JobTitleEn, string? JobTitleAr, Guid? ManagerId, string Status, bool IsExternal, string Initials, string AvatarColor)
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
