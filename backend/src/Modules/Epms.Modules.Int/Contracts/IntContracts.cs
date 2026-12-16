using Epms.Kernel.Events;

namespace Epms.Modules.Int.Contracts;

/// <summary>Permission keys of the integration hub (SDC-23: keys, never roles).</summary>
public static class IntPermissions
{
    /// <summary>Connectors, API clients, webhooks, SCIM tokens, HR sync and directory connectors (M20 §6.2).</summary>
    public const string Manage = "integrations.manage";
    public const string ConfigOrg = "config.org";
    public const string UsersImport = "users.import";
    public const string UsersManage = "users.manage";
}

/// <summary>Plan flags M20 checks (owned by M19's plans; read through the kernel feature flags).</summary>
public static class IntFlags
{
    public const string ApiPublic = "api.public";
    public const string SiemStreaming = "siem.streaming";
}

/// <summary>One OAuth scope of the public API: the resource and access it opens, and the permission grants a client-credentials token holds.</summary>
public sealed record ApiScopeDefinition(string Key, string Resource, string Access, IReadOnlyDictionary<string, string> Grants);

/// <summary>The OAuth scopes of the public API (docs/14 IApiScopeRegistry). Endpoints declare theirs with the kernel `RequireApiScope`.</summary>
public interface IApiScopeRegistry
{
    IReadOnlyList<ApiScopeDefinition> All { get; }
    ApiScopeDefinition? Find(string key);
}

public sealed record HrSyncStatusInfo(bool Configured, DateTimeOffset? LastRunAt, string? LastStatus, int Joiners, int Movers, int Leavers, int Errors);

/// <summary>HR sync status for the M19 onboarding checklist and admin dashboards.</summary>
public interface IHrSyncStatus
{
    Task<HrSyncStatusInfo> GetAsync(CancellationToken ct);
}

/// <summary>A user as a directory returns it, mapped to EPMS attributes by the connector's mapping.</summary>
public sealed record DirectoryUser(string ExternalId, string Email, string NameEn, string? NameAr, string? EmployeeNo, string? OrgUnitCode,
    string? JobTitleEn, string? ManagerEmail, string? EmploymentType, bool Active, IReadOnlyList<string> Groups,
    IReadOnlyDictionary<string, string?> Raw);

public sealed record DirectoryGroup(string ExternalId, string Name, IReadOnlyList<string> MemberExternalIds);

/// <summary>A page of users; <see cref="NextCursor"/> continues the read, <see cref="DeltaCursor"/> (end of a read) starts the next delta sync.
/// <see cref="Removed"/> lists external ids a delta read reports as deleted.</summary>
public sealed record DirectoryPage(IReadOnlyList<DirectoryUser> Users, string? NextCursor, string? DeltaCursor, IReadOnlyList<string> Removed);

public sealed record DirectoryCapabilities(bool Delta, bool Groups, bool Photo);

public sealed record DirectoryConnection(IReadOnlyDictionary<string, string?> Config, IReadOnlyDictionary<string, string> Secrets,
    IReadOnlyDictionary<string, string> Mapping);

public sealed record DirectoryTestResult(bool Ok, string? Code, string? Message, int? SampleUsers);

/// <summary>
/// Directory source for user/org import and scheduled sync (docs/14 extension point): built-in `ldap`, `entra`, `okta`, `google`. Reads only;
/// the sync engine writes through M01's IUserProvisioning and M02's IOrgDirectoryWriter.
/// </summary>
public interface IDirectoryConnector
{
    string Kind { get; }
    DirectoryCapabilities Capabilities { get; }
    /// <summary>True for connectors that reach a cloud API (unavailable when the deployment is air-gapped).</summary>
    bool Cloud { get; }
    Task<DirectoryTestResult> TestConnectionAsync(DirectoryConnection connection, CancellationToken ct);
    /// <summary>Reads users after <paramref name="cursor"/> (null = from the start, or a delta cursor from the previous run).</summary>
    Task<DirectoryPage> ReadUsersAsync(DirectoryConnection connection, string? cursor, CancellationToken ct);
    Task<IReadOnlyList<DirectoryGroup>> ReadGroupsAsync(DirectoryConnection connection, CancellationToken ct);
}

// ── Integration events (summaries only; per-user effects are M01/M02 events) ───────────────────────────────────────────────────

[IntegrationEvent("Int.HrSyncCompleted")]
public sealed record HrSyncCompleted(Guid RunId, string Status, int Joiners, int Movers, int Leavers, int Errors) : IntegrationEvent;

[IntegrationEvent("Int.DirectorySyncCompleted")]
public sealed record DirectorySyncCompleted(Guid ConnectorId, string Kind, int Created, int Updated, int Deactivated, int Errors) : IntegrationEvent;

[IntegrationEvent("Int.LmsCompletionReceived")]
public sealed record LmsCompletionReceived(Guid UserId, string CourseRef, Guid? DocumentId, DateTimeOffset CompletedAt) : IntegrationEvent;

[IntegrationEvent("Int.ExternalTicketUpdated")]
public sealed record ExternalTicketUpdated(string System, string ExternalId, string ObjectType, Guid ObjectId, string Status) : IntegrationEvent;
