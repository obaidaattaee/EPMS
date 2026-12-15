using Epms.Kernel.Events;

namespace Epms.Modules.Rpt.Contracts;

/// <summary>M17 permission keys (SDC-23). <c>rpt.view</c> carries the scope: all (org), team, own_docs (documents I own), own (myself), cases.</summary>
public static class RptPermissions
{
    public const string View = "rpt.view";
    /// <summary>Create, edit and delete saved custom reports (RPT-04).</summary>
    public const string Build = "rpt.build";
    /// <summary>Schedule e-mail delivery of dashboards and reports (RPT-02).</summary>
    public const string Schedule = "rpt.schedule";
    /// <summary>Compliance-index weights live with the document setup (Policy Admin).</summary>
    public const string ConfigDocuments = "config.documents";
    public const string ReviewRemind = "review.remind";
    public const string AttManageCampaigns = "att.manage_campaigns";
    public const string ExceptionsView = "exc.view";
    public const string FrameworksView = "cmp.manage_mapping";
}

/// <summary>Reporting scopes, broadest first (RPT-03, BR-11).</summary>
public static class ReportScopes
{
    public const string Org = "org", Team = "team", Own = "own", Self = "self", Cases = "cases";
}

public sealed record MyAttestationRate(int Completed, int Open, int Overdue, int Pct);
public sealed record TeamMemberStatus(Guid UserId, int Completed, int Open, int Overdue, int Pct);

/// <summary>Personal and team attestation numbers from the reporting read model (M12 "my compliance" ring, M10 team page). Not scoped by caller.</summary>
public interface IReportQuery
{
    Task<MyAttestationRate> MyAttestationRateAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<TeamMemberStatus>> TeamStatusAsync(Guid managerId, CancellationToken ct);
}

/// <summary>One field of a dataset: key, labels, type (text, number, percent, date) and whether it can be grouped by.</summary>
public sealed record DatasetField(string Key, string LabelEn, string LabelAr, string Type, bool Groupable, bool Measure);

/// <summary>
/// A named dataset (M20 BI API and feeds, M22): typed fields, allowed group-bys and the scope rule. Rows are always computed in the caller's
/// scope (manager = team, owner = own documents), never the author's.
/// </summary>
public sealed record DatasetDefinition(string Key, string LabelEn, string LabelAr, IReadOnlyList<DatasetField> Fields, string ScopeRuleEn, string? Flag = null);

public sealed record DatasetQuery(string Source, string GroupBy, IReadOnlyList<string> Fields, IReadOnlyDictionary<string, string>? Filters = null, int Limit = 1000);

/// <summary>Grouped rows: one row per group value, measure columns keyed by field key.</summary>
public sealed record DatasetResult(string Source, string GroupBy, IReadOnlyList<string> Fields, IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, bool Truncated);

/// <summary>The dataset registry (docs/14 IReportDataset), shared with M20 and M22.</summary>
public interface IReportDataset
{
    IReadOnlyList<DatasetDefinition> Definitions { get; }
    /// <summary>Runs the query in the current user's reporting scope. 400 unknown_field / unknown_source / unknown_group_by.</summary>
    Task<DatasetResult> QueryAsync(DatasetQuery query, CancellationToken ct);
}

/// <summary>A titled table: one sheet in a workbook, one section in a PDF, one block in a CSV.</summary>
public sealed record ExportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);

/// <param name="Filters">Printed on the cover and in the "Filters" sheet: scope, period and any filter.</param>
public sealed record ExportDocument(string Title, string Language, IReadOnlyList<(string Label, string Value)> Filters, IReadOnlyList<ExportTable> Tables);

/// <summary>Renders tables as PDF (Gotenberg, branded header/footer, Arabic shaping), XLSX (one sheet per table + Filters) or CSV (M18 shares it).</summary>
public interface IExportRenderer
{
    Task<(byte[] Content, string ContentType, string Extension)> RenderAsync(ExportDocument document, string format, CancellationToken ct);
}

[IntegrationEvent("Rpt.ScheduledReportDelivered")]
public sealed record ScheduledReportDelivered(Guid ScheduleId, Guid? ReportId, string? Section, IReadOnlyList<Guid> Recipients) : IntegrationEvent;
