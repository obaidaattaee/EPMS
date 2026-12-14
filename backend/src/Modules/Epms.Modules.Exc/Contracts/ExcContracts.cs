using Epms.Kernel.Events;

namespace Epms.Modules.Exc.Contracts;

public static class ExcPermissions
{
    public const string Request = "exc.request", Approve = "exc.approve", View = "exc.view", Manage = "exc.manage", Revoke = "exc.revoke";
    /// <summary>Settings and routing rules live in Document setup (D-M14-2).</summary>
    public const string Configure = "config.documents";
}

/// <summary>What M20 (EXC-08 API) and M12 send to create an exception.</summary>
public sealed record ExceptionCreate(Guid DocumentId, IReadOnlyList<string> ClauseKeys, string? TitleEn, string? TitleAr, string Justification,
    string? ScopeText, IReadOnlyList<string>? ScopeSystems, IReadOnlyList<string>? CompensatingControls, int Likelihood, int Impact, DateOnly StartDate,
    int Months, bool Submit = true, IReadOnlyList<Guid>? ScopeUnits = null, IReadOnlyList<Guid>? ScopeUsers = null);

public sealed record ExceptionSummary(Guid Id, string Code, string TitleEn, string? TitleAr, Guid DocumentId, string DocumentCode,
    IReadOnlyList<string> ClauseNumbers, Guid RequesterId, string? Department, int Likelihood, int Impact, int RiskScore, string RiskLevel,
    DateOnly StartDate, DateOnly ExpiryDate, string Status, Guid? RenewalOf, DateTimeOffset CreatedAt);

public sealed record ExceptionFilter(string? Status = null, string? Risk = null, int? Likelihood = null, int? Impact = null, string? Document = null,
    string? Department = null, Guid? Requester = null, string? Query = null);

public sealed record ExceptionKpis(int Active, int Pending, int Expiring30, int Expired, IReadOnlyList<int> SparkActive);

/// <summary>The 5×5 matrix: counts of Approved and Pending exceptions per (likelihood, impact).</summary>
public sealed record RiskCell(int Likelihood, int Impact, int Count);

/// <summary>Creates exceptions on behalf of the current user (M20 EXC-08 API, M12).</summary>
public interface IExceptionService
{
    Task<ExceptionSummary> CreateAsync(ExceptionCreate request, CancellationToken ct);
}

/// <summary>Read model for M12, M17 and M18 (current user's scope: exc.view all, else own; SDC-05).</summary>
public interface IExceptionQuery
{
    Task<IReadOnlyList<ExceptionSummary>> ListAsync(ExceptionFilter filter, CancellationToken ct);
    Task<ExceptionSummary?> GetAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<RiskCell>> CountByRiskCellAsync(CancellationToken ct);
    Task<ExceptionKpis> KpisAsync(CancellationToken ct);
}

[IntegrationEvent("Exc.Submitted")]
public sealed record ExceptionSubmitted(Guid ExceptionId, string Code, Guid DocumentId, Guid RequesterId, string RiskLevel, Guid? RenewalOf) : IntegrationEvent;

[IntegrationEvent("Exc.Approved")]
public sealed record ExceptionApproved(Guid ExceptionId, string Code, Guid DocumentId, DateOnly StartDate, DateOnly ExpiryDate, string RiskLevel) : IntegrationEvent;

[IntegrationEvent("Exc.Rejected")]
public sealed record ExceptionRejected(Guid ExceptionId, string Code, Guid DocumentId) : IntegrationEvent;

[IntegrationEvent("Exc.Expiring")]
public sealed record ExceptionExpiring(Guid ExceptionId, string Code, Guid DocumentId, DateOnly ExpiryDate, int DaysLeft) : IntegrationEvent;

[IntegrationEvent("Exc.Expired")]
public sealed record ExceptionExpired(Guid ExceptionId, string Code, Guid DocumentId, DateOnly ExpiryDate) : IntegrationEvent;

[IntegrationEvent("Exc.Closed")]
public sealed record ExceptionClosed(Guid ExceptionId, string Code, Guid DocumentId, string Reason) : IntegrationEvent;

[IntegrationEvent("Exc.Revoked")]
public sealed record ExceptionRevoked(Guid ExceptionId, string Code, Guid DocumentId, string Reason) : IntegrationEvent;

[IntegrationEvent("Exc.RenewalRequested")]
public sealed record ExceptionRenewalRequested(Guid ExceptionId, string Code, Guid RenewalId, string RenewalCode) : IntegrationEvent;
