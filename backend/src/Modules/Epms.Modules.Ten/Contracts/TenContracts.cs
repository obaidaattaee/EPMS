using Epms.Kernel.Events;

namespace Epms.Modules.Ten.Contracts;

/// <summary>
/// Operator-plane permission keys (platform realm). They never appear in tenant roles; operators hold them in ten.operator (SDC-23:
/// checks name keys, never roles).
/// </summary>
public static class PlatformPermissions
{
    public const string TenantsView = "platform.tenants.view";
    public const string TenantsManage = "platform.tenants.manage";
    public const string PlansManage = "platform.plans.manage";
    public const string AccessRequest = "platform.access.request";
    public const string HealthView = "platform.health.view";
    public static readonly IReadOnlyList<string> All = [TenantsView, TenantsManage, PlansManage, AccessRequest, HealthView];
}

/// <summary>Tenant-plane keys this module checks (they live in the M01 catalogue).</summary>
public static class TenPermissions
{
    public const string ConfigOrg = "config.org";
    public const string OperatorAccessApprove = "operator_access.approve";
}

/// <summary>A tenant as other modules see it (docs/14 <c>ITenantDirectory</c>): metadata only.</summary>
public sealed record TenantDirectoryEntry(Guid Id, string Slug, string NameEn, string NameAr, string Region, string Edition, string Status,
    string TimeZone, string DefaultLanguage, string? PlanCode, string? CustomDomain);

/// <summary>docs/14 <c>ITenantDirectory</c> (M19): the current tenant's lifecycle metadata. Replaces the M00 minimal reader for modules.</summary>
public interface ITenantDirectory
{
    Task<TenantDirectoryEntry> CurrentAsync(CancellationToken ct);
}

// ── Integration events (docs/14 §2, M19). Payloads: ids and minimal fields, no content. ─────────────────────────────

[IntegrationEvent("Ten.TenantCreated")] public sealed record TenantCreated(Guid TenantId, string Slug, string Region, string Edition, string PlanCode) : IntegrationEvent;
[IntegrationEvent("Ten.TenantSuspended")] public sealed record TenantSuspended(Guid TenantId, string Reason) : IntegrationEvent;
[IntegrationEvent("Ten.TenantReactivated")] public sealed record TenantReactivated(Guid TenantId) : IntegrationEvent;
[IntegrationEvent("Ten.TenantTerminationStarted")] public sealed record TenantTerminationStarted(Guid TenantId, int RetentionDays) : IntegrationEvent;
[IntegrationEvent("Ten.TenantPurged")] public sealed record TenantPurged(Guid TenantId, long Rows) : IntegrationEvent;
[IntegrationEvent("Ten.PlanChanged")] public sealed record PlanChanged(Guid TenantId, string FromPlan, string ToPlan) : IntegrationEvent;
[IntegrationEvent("Ten.FeatureFlagChanged")] public sealed record FeatureFlagChanged(Guid TenantId, string Key, bool Enabled, string Source) : IntegrationEvent;
[IntegrationEvent("Ten.QuotaThresholdReached")] public sealed record QuotaThresholdReached(Guid TenantId, string Kind, int Pct) : IntegrationEvent;
[IntegrationEvent("Ten.OperatorAccessRequested")] public sealed record OperatorAccessRequested(Guid TenantId, Guid RequestId, int WindowHours) : IntegrationEvent;
[IntegrationEvent("Ten.OperatorAccessGranted")] public sealed record OperatorAccessGranted(Guid TenantId, Guid RequestId, DateTimeOffset EndsAt) : IntegrationEvent;
[IntegrationEvent("Ten.OperatorAccessRevoked")] public sealed record OperatorAccessRevoked(Guid TenantId, Guid RequestId) : IntegrationEvent;
