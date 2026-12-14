using Epms.Kernel.Events;

namespace Epms.Modules.Vio.Contracts;

public static class VioPermissions
{
    public const string Report = "vio.report", ManageCases = "vio.manage_cases", AssignCases = "vio.assign_cases", Configure = "vio.configure";
    /// <summary>The tenant administrator's organisation settings permission (owned by Adm); also opens speak-up settings.</summary>
    public const string ConfigOrg = "config.org";
}

public static class VioFlags
{
    /// <summary>Plan flag (TEN-04): off hides the module; the public pages answer a neutral 404.</summary>
    public const string Violations = "violations";
}

/// <summary>Period for statistics, inclusive start, exclusive end (UTC).</summary>
public sealed record StatsPeriod(DateTimeOffset From, DateTimeOffset To)
{
    public static StatsPeriod LastMonths(DateTimeOffset now, int months) => new(new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-(months - 1)), now.AddSeconds(1));
}

public sealed record CountBucket(string Key, string LabelEn, string LabelAr, int Count);
public sealed record MonthCount(string Month, int Count);
public sealed record OutcomeRates(int Closed, int Substantiated, int Unsubstantiated, double SubstantiatedRate);

/// <summary>
/// Anonymised aggregates for trend reports (VIO-04, M17 RP-09, dashboard). Counts only — never case ids, text or reporter data — and every bucket
/// under k = 3 is merged into "other" so a count can't point at a person.
/// </summary>
public interface IViolationStats
{
    Task<IReadOnlyList<CountBucket>> ByCategoryAsync(StatsPeriod period, CancellationToken ct);
    /// <summary>Cases opened per month (yyyy-MM), every month of the period. A bare monthly total carries no attribute of anyone, so it isn't
    /// bucketed (D-M16-6); breakdowns by category or document are.</summary>
    Task<IReadOnlyList<MonthCount>> ByMonthAsync(StatsPeriod period, CancellationToken ct);
    Task<IReadOnlyList<CountBucket>> ByDocumentAsync(StatsPeriod period, CancellationToken ct);
    Task<OutcomeRates> OutcomeRatesAsync(StatsPeriod period, CancellationToken ct);
}

/// <summary>VIO-05 (M20): the minimal payload pushed to an ITSM tool — only the fields the tenant selected, never the reporter.</summary>
public interface ICaseExportService
{
    /// <summary>Field keys the tenant may select (settings screen).</summary>
    IReadOnlyList<string> AvailableFields { get; }
    /// <summary>The payload for a case the caller is on the team of; audited as <c>case.exported</c>.</summary>
    Task<IReadOnlyDictionary<string, string?>> BuildPayloadAsync(Guid caseId, CancellationToken ct);
}

public sealed record MyReport(string Key, string Ref, Guid CategoryId, string CategoryEn, string CategoryAr, string? DocumentCode, DateTimeOffset SubmittedAt, string Status);

/// <summary>Named reports of a user (M12 My Requests). Anonymous reports are never listed — not even to the person who sent them.</summary>
public interface IMyReportsQuery
{
    Task<IReadOnlyList<MyReport>> ListNamedAsync(Guid userId, CancellationToken ct);
}

/// <summary>A case was opened. No text, no reporter (SDC-13, SDC-22).</summary>
[IntegrationEvent("Vio.CaseCreated")]
public sealed record CaseCreated(Guid CaseId, Guid CategoryId, Guid? DocumentId) : IntegrationEvent;

[IntegrationEvent("Vio.CaseStatusChanged")]
public sealed record CaseStatusChanged(Guid CaseId, string From, string To) : IntegrationEvent;

/// <summary>Outcome is <c>closed_sub</c> or <c>closed_unsub</c>.</summary>
[IntegrationEvent("Vio.CaseClosed")]
public sealed record CaseClosed(Guid CaseId, string Outcome, Guid? DocumentId) : IntegrationEvent;

/// <summary>The reporter wrote to the case team (no text).</summary>
[IntegrationEvent("Vio.ReporterMessage")]
public sealed record ReporterMessage(Guid CaseId) : IntegrationEvent;
