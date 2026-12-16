using Epms.Kernel.Api;

namespace Epms.Kernel.Tenancy;

/// <summary>Tenant lifecycle states (M19). Only <see cref="Usable"/> tenants serve requests and run recurring jobs.</summary>
public static class TenantStatuses
{
    public const string Provisioning = "provisioning";
    public const string Active = "active";
    public const string Trial = "trial";
    public const string Suspended = "suspended";
    public const string Terminating = "terminating";
    public const string Purged = "purged";

    public static readonly IReadOnlyList<string> All = [Provisioning, Active, Trial, Suspended, Terminating, Purged];

    public static bool Usable(string status) => status is Active or Trial;
}

/// <summary>What a quota counts (TEN-04/05).</summary>
public static class QuotaKinds
{
    public const string Users = "users";
    public const string Storage = "storage";
    public const string AiTokens = "ai_tokens";
    public const string Documents = "documents";
    public static readonly IReadOnlyList<string> All = [Users, Storage, AiTokens, Documents];
}

/// <summary>A create call refused because a plan quota is used up (TEN-05). Reads and attestations are never refused.</summary>
public sealed class QuotaExceededException(string kind)
    : EpmsProblemException(402, "quota_exceeded", new Dictionary<string, string[]> { ["kind"] = [kind] }, kind)
{
    public string Kind { get; } = kind;
}

/// <summary>
/// docs/14 <c>IPlanEntitlements</c> (M19): plan features, limits and the create-time quota check. Call <see cref="CheckCanCreateAsync"/>
/// from <b>create</b> handlers only, never from read, acknowledge or export paths (TEN-05).
/// </summary>
public interface IPlanEntitlements
{
    Task<bool> IsEnabledAsync(string feature, CancellationToken ct = default);
    /// <summary>The plan limit for the quota (users, documents, bytes, tokens per month), null when unlimited.</summary>
    Task<long?> LimitAsync(string quotaKind, CancellationToken ct = default);
    /// <summary>Throws <see cref="QuotaExceededException"/> (402) when adding <paramref name="adding"/> would pass a used-up limit.</summary>
    Task CheckCanCreateAsync(string quotaKind, long adding = 1, CancellationToken ct = default);
}

/// <summary>Kernel default without M19: everything unlimited.</summary>
internal sealed class UnlimitedEntitlements : IPlanEntitlements
{
    public Task<bool> IsEnabledAsync(string feature, CancellationToken ct = default) => Task.FromResult(true);
    public Task<long?> LimitAsync(string quotaKind, CancellationToken ct = default) => Task.FromResult<long?>(null);
    public Task CheckCanCreateAsync(string quotaKind, long adding = 1, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>An approved, running TEN-09 grant: one operator, one tenant, read-only, until <see cref="EndsAt"/>.</summary>
public sealed record OperatorGrant(Guid RequestId, Guid TenantId, Guid OperatorId, string OperatorName, DateTimeOffset EndsAt);

/// <summary>docs/14 <c>IOperatorAccessGrant</c> (M19): the kernel asks it on every operator request into tenant data (doc 12 §3.5).</summary>
public interface IOperatorAccessGrant
{
    Task<OperatorGrant?> ActiveGrantAsync(Guid tenantId, Guid operatorId, Guid requestId, CancellationToken ct);
    async Task<bool> HasActiveGrantAsync(Guid tenantId, Guid operatorId, Guid requestId, CancellationToken ct) =>
        await ActiveGrantAsync(tenantId, operatorId, requestId, ct) is not null;
}

internal sealed class NoOperatorGrants : IOperatorAccessGrant
{
    public Task<OperatorGrant?> ActiveGrantAsync(Guid tenantId, Guid operatorId, Guid requestId, CancellationToken ct) => Task.FromResult<OperatorGrant?>(null);
}

/// <summary>One part of the TEN-08 tenant export.</summary>
public sealed record ExportPart(string Path, string ContentType, byte[] Content);

/// <summary>
/// docs/14 <c>IExportContributor</c> extension point (TEN-08, NFR-POR-01): a data-owning module adds its part of the full tenant export.
/// Runs inside the tenant's scope (RLS applies). The kernel's generic table export already covers every tenant table as JSON lines;
/// contributors add readable renderings (PDF/CSV) and original files.
/// </summary>
public interface IExportContributor
{
    string Module { get; }
    IAsyncEnumerable<ExportPart> ContributeAsync(CancellationToken ct);
}
