using System.Globalization;
using Epms.Kernel.Api;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Vio.Contracts;

namespace Epms.Modules.Rpt.Application;

/// <summary>A widget as a table: column keys and rows (charts read columns by name; the same rows feed the "View data" table and the exports).</summary>
public sealed record WidgetDto(string Key, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, IReadOnlyDictionary<string, object?>? Meta = null);
public sealed record SectionDto(string Section, IReadOnlyList<KpiDto> Kpis, IReadOnlyList<WidgetDto> Widgets, bool SodDisabled, int SelfApproved, bool Ai,
    bool Hidden = false);
public sealed record DrillDto(string Section, string Widget, string Key, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, int Total,
    int Page, int PageSize, string? Link);

/// <summary>The eight BRD dashboards RP-02…RP-10 (M17 §7.2) with drill-down. Computed in the caller's scope like every other report.</summary>
internal sealed class AnalyticsQueries(RptSql sql, DashboardQueries dash, Periods periods, Names names, AiSwitch ai, IExceptionQuery exceptions,
    IFrameworkQuery frameworks, ICoverageQuery coverage, IViolationStats violations, IDocumentTypeCatalogue types, DocGuard guard,
    Epms.Modules.Iam.Contracts.ISeparationOfDuties sod)
{
    public static readonly string[] Sections = ["attestation", "reviews", "approvals", "exceptions", "coverage", "inventory", "violations", "activity"];
    public const int PageSize = 25;

    private (string, object?)[] P(ReportScope s, ReportPeriod p, params (string, object?)[] extra) =>
        [.. RptSql.Params(s, p, periods.Now), ("tz", periods.Zone.Id), .. extra];

    private static string Month(DateOnly m) => m.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static List<IReadOnlyList<object?>> Rows<T>(IEnumerable<T> items, Func<T, object?[]> f) => items.Select(x => (IReadOnlyList<object?>)f(x)).ToList();

    public async Task<SectionDto> SectionAsync(string section, ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var aiOn = await ai.OnAsync(ct);
        return section switch
        {
            "attestation" => await AttestationAsync(s, p, aiOn, ct),
            "reviews" => await ReviewsAsync(s, p, aiOn, ct),
            "approvals" => await ApprovalsAsync(s, p, aiOn, ct),
            "exceptions" => await ExceptionsAsync(s, p, aiOn, ct),
            "coverage" => await CoverageAsync(s, aiOn, ct),
            "inventory" => await InventoryAsync(s, p, aiOn, ct),
            "violations" => await ViolationsAsync(s, aiOn, ct),
            "activity" => await ActivityAsync(s, p, aiOn, ct),
            _ => throw new NotFoundException("section_not_found"),
        };
    }

    // ── RP-03 Attestation ────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<SectionDto> AttestationAsync(ReportScope s, ReportPeriod p, bool aiOn, CancellationToken ct)
    {
        var months = periods.Months();
        var start = periods.StartOf(months[0]);
        var counts = await dash.AttestationCountsAsync(s, p, ct);
        var rate = ComplianceIndex.Pct(counts.Completed, counts.Completed + counts.Open + counts.Overdue);
        var trend = await dash.TrendAsync(s, p, ct);
        var spark = trend.Attestation.Select(x => x ?? 0).ToList();
        var k = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE a.completed_at <= a.due_at), count(*),
                   coalesce(percentile_cont(0.5) WITHIN GROUP (ORDER BY extract(epoch FROM a.completed_at - a.assigned_at) / 3600.0), 0)
            FROM rpt.fact_attestation a WHERE a.status = 'completed' AND a.completed_at >= @from AND a.completed_at < @to AND {RptSql.Att(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1), RptSql.Dec(r, 2)), ct, P(s, p));
        var declined = await sql.OneAsync($"""
            SELECT count(*) FROM rpt.fact_attestation a WHERE a.status = 'declined' AND a.updated_at >= @now - interval '30 days' AND {RptSql.Att(s)}
            """, r => RptSql.Int(r, 0), ct, P(s, p));
        var kpis = new List<KpiDto>
        {
            new("rate", rate, "pct", Trend(spark), spark, "/analytics?section=attestation"),
            new("on_time", ComplianceIndex.Pct(k.Item1, k.Item2), "pct", null, [], "/analytics?section=attestation"),
            new("median_hours", Math.Round(k.Item3, 1), "hours", null, [], "/analytics?section=attestation"),
            new("declined_30d", declined, "count", null, [], "/analytics?section=attestation"),
        };

        // Department × month heatmap: rate of the assignments made in each month (history for months without facts, org scope).
        var cells = await sql.ListAsync($"""
            SELECT a.department_code, date_trunc('month', a.assigned_at AT TIME ZONE @tz)::date, count(*) FILTER (WHERE a.status = 'completed'), count(*)
            FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} AND a.assigned_at >= @start AND {RptSql.Att(s)} GROUP BY 1, 2
            """, r => (Dept: r.GetString(0), Month: r.GetFieldValue<DateOnly>(1), Done: RptSql.Int(r, 2), Total: RptSql.Int(r, 3)), ct, P(s, p, ("start", start)));
        var depts = cells.Select(c => c.Dept).Distinct().ToList();
        var history = new Dictionary<string, Dictionary<DateOnly, decimal>>();
        if (s.IsOrg)
            foreach (var h in await DeptHistoryAsync(ct)) history[h.Key] = h.Value;
        foreach (var d in history.Keys) if (!depts.Contains(d)) depts.Add(d);
        var heatRows = new List<IReadOnlyList<object?>>();
        foreach (var d in depts.Where(d => d.Length > 0).OrderBy(d => d, StringComparer.Ordinal))
        {
            var row = new List<object?> { d, await names.UnitAsync(d, s.Language, ct) };
            foreach (var m in months)
            {
                var c = cells.FirstOrDefault(x => x.Dept == d && x.Month == m);
                row.Add(c.Total > 0 ? ComplianceIndex.Pct(c.Done, c.Total) : history.TryGetValue(d, out var hm) && hm.TryGetValue(m, out var hv) ? (int)hv : null);
            }
            heatRows.Add(row);
        }
        var heat = new WidgetDto("heatmap", ["department", "label", .. months.Select(Month)], heatRows, new Dictionary<string, object?> { ["months"] = months.Select(Month).ToList() });

        var lowest = await sql.ListAsync($"""
            SELECT a.document_id, d.code, d.title_en, d.title_ar, count(*) FILTER (WHERE a.status = 'completed'), count(*), d.classification
            FROM rpt.fact_attestation a JOIN rpt.fact_document d ON d.document_id = a.document_id
            WHERE a.status IN {RptSql.Current} AND d.status IN ('published', 'under_revision') AND {RptSql.Att(s)}
            GROUP BY 1, 2, 3, 4, 7 HAVING count(*) > 0
            ORDER BY count(*) FILTER (WHERE a.status = 'completed')::numeric / count(*), d.code LIMIT 10
            """, r => (Id: r.GetGuid(0), Code: r.GetString(1), En: RptSql.Str(r, 2), Ar: RptSql.Str(r, 3), Done: RptSql.Int(r, 4), Total: RptSql.Int(r, 5), Cls: r.GetString(6)), ct, P(s, p));
        var lowRows = new List<IReadOnlyList<object?>>();
        foreach (var x in lowest)
        {
            var (code, title) = await NameAsync(s, x.Id, x.Cls, x.Code, x.En, x.Ar, ct);
            lowRows.Add([x.Id, code, title, ComplianceIndex.Pct(x.Done, x.Total), x.Total]);
        }
        var low = new WidgetDto("lowest", ["documentId", "code", "title", "rate", "total"], lowRows);
        return new SectionDto("attestation", kpis, [heat, low], false, 0, aiOn);
    }

    private async Task<Dictionary<string, Dictionary<DateOnly, decimal>>> DeptHistoryAsync(CancellationToken ct) =>
        (await sql.ListAsync("SELECT key, month, value FROM rpt.metric_month WHERE metric = 'att_dept'", r => (r.GetString(0), r.GetFieldValue<DateOnly>(1), RptSql.Dec(r, 2)), ct))
            .GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Item2, x => x.Item3));

    private static TrendDto? Trend(IReadOnlyList<decimal> spark, bool upIsBad = false)
    {
        if (spark.Count < 2) return null;
        var d = spark[^1] - spark[^2];
        return new TrendDto(d > 0 ? "up" : d < 0 ? "down" : "flat", Math.Round(d, 1), d == 0 ? "neutral" : (d > 0) ^ upIsBad ? "good" : "bad");
    }

    // ── RP-02 Reviews ────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<SectionDto> ReviewsAsync(ReportScope s, ReportPeriod p, bool aiOn, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(periods.Now, periods.Zone).DateTime);
        var qStart = new DateOnly(today.Year, ((today.Month - 1) / 3 * 3) + 1, 1);
        var docs = await sql.ListAsync($"""
            SELECT d.document_id, d.owner_id, d.next_review_date, d.is_review_overdue, d.days_overdue FROM rpt.fact_document d
            WHERE d.next_review_date IS NOT NULL AND d.status IN ('published', 'under_revision') AND {RptSql.Doc(s)}
            """, r => (Id: r.GetGuid(0), Owner: r.GetGuid(1), Next: r.GetFieldValue<DateOnly>(2), Overdue: r.GetBoolean(3), Days: RptSql.Int(r, 4)), ct, P(s, p));
        var cycles = await sql.OneAsync($"""
            SELECT coalesce(avg(c.days_late) FILTER (WHERE c.days_late > 0), 0), count(*) FILTER (WHERE c.outcome = 'no_change'), count(*)
            FROM rpt.fact_review_cycle c JOIN rpt.fact_document d ON d.document_id = c.document_id WHERE {RptSql.Doc(s)}
            """, r => (RptSql.Dec(r, 0), RptSql.Int(r, 1), RptSql.Int(r, 2)), ct, P(s, p));
        var overdue = docs.Where(d => d.Overdue).ToList();
        var avgLate = cycles.Item3 > 0 ? Math.Round(cycles.Item1, 1) : overdue.Count > 0 ? Math.Round((decimal)overdue.Average(d => d.Days), 1) : 0;
        var kpis = new List<KpiDto>
        {
            new("due_quarter", docs.Count(d => d.Next >= qStart && d.Next < qStart.AddMonths(3)), "count", null, [], "/reviews"),
            new("overdue", overdue.Count, "count", null, [], "/reviews?overdue=1"),
            new("avg_days_late", avgLate, "days", null, [], "/reviews"),
            new("no_change", ComplianceIndex.Pct(cycles.Item2, cycles.Item3), "pct", null, [], "/reviews"),
        };
        var first = new DateOnly(today.Year, today.Month, 1);
        var duePerMonth = Enumerable.Range(0, 12).Select(i => first.AddMonths(i)).Select(m => (IReadOnlyList<object?>)[Month(m),
            docs.Count(d => d.Next >= m && d.Next < m.AddMonths(1)), m == first]).ToList();
        await names.PreloadAsync(docs.Select(d => d.Owner), ct);
        var health = new List<IReadOnlyList<object?>>();
        foreach (var g in docs.GroupBy(d => d.Owner))
        {
            var person = await names.PersonAsync(g.Key, s.Language, ct);
            var soon = g.Count(d => !d.Overdue && d.Next <= today.AddDays(30));
            health.Add([g.Key, person?.Name ?? "—", person?.Initials, person?.Color, g.Count(d => !d.Overdue) - soon, soon, g.Count(d => d.Overdue)]);
        }
        health = health.OrderByDescending(r => (int)r[6]!).ThenByDescending(r => (int)r[5]!).ToList();
        return new SectionDto("reviews", kpis,
        [
            new WidgetDto("due_per_month", ["month", "count", "current"], duePerMonth),
            new WidgetDto("health_by_owner", ["ownerId", "name", "initials", "color", "ok", "soon", "overdue"], health),
        ], false, 0, aiOn);
    }

    // ── RP-04 Approval performance ───────────────────────────────────────────────────────────────────────────────────

    private async Task<SectionDto> ApprovalsAsync(ReportScope s, ReportPeriod p, bool aiOn, CancellationToken ct)
    {
        var months = periods.Months();
        var start = periods.StartOf(months[0]);
        var since90 = periods.Now.AddDays(-90);
        var k = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE w.status IN ('running', 'info_requested')),
                   count(*) FILTER (WHERE w.status = 'approved' AND w.ended_at >= @since),
                   count(*) FILTER (WHERE w.status IN ('rejected', 'returned') AND w.ended_at >= @since),
                   count(*) FILTER (WHERE w.fast_track AND w.started_at >= @since)
            FROM rpt.fact_workflow_instance w WHERE w.subject_kind = 'document_version' AND {RptSql.Instance(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1), RptSql.Int(r, 2), RptSql.Int(r, 3)), ct, P(s, p, ("since", since90)));
        var perMonth = (await sql.ListAsync($"""
            SELECT date_trunc('month', w.ended_at AT TIME ZONE @tz)::date, count(*), avg(extract(epoch FROM w.ended_at - w.started_at) / 86400.0)
            FROM rpt.fact_workflow_instance w WHERE w.subject_kind = 'document_version' AND w.status = 'approved' AND w.ended_at >= @start
              AND {RptSql.Instance(s)} GROUP BY 1
            """, r => (r.GetFieldValue<DateOnly>(0), RptSql.Int(r, 1), Math.Round(RptSql.Dec(r, 2), 1)), ct, P(s, p, ("start", start))))
            .ToDictionary(x => x.Item1, x => (x.Item2, x.Item3));
        var approvedSpark = await dash.SeriesAsync(s, "approved", months, m => perMonth.TryGetValue(m, out var v) ? v.Item1 : 0, null, ct);
        // Months without a finished approval use the approval-step turnaround, like the dashboard KPI (FS-M17-4).
        var stepDays = (await sql.ListAsync($"""
            SELECT date_trunc('month', w.decided_at AT TIME ZONE @tz)::date, avg(w.hours) / 24.0
            FROM rpt.fact_workflow_step w WHERE w.subject_kind = 'document_version' AND w.decided_at >= @start AND {RptSql.Step(s)} GROUP BY 1
            """, r => (r.GetFieldValue<DateOnly>(0), Math.Round(RptSql.Dec(r, 1), 1)), ct, P(s, p, ("start", start)))).ToDictionary(x => x.Item1, x => x.Item2);
        var cycle = await dash.SeriesAsync(s, "approval_days", months,
            m => perMonth.TryGetValue(m, out var v) ? v.Item2 : stepDays.TryGetValue(m, out var d) ? d : null, null, ct);
        var sla = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE w.within_sla), count(*) FROM rpt.fact_workflow_step w WHERE w.decided_at >= @since AND {RptSql.Step(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1)), ct, P(s, p, ("since", since90)));
        var turn = await sql.ListAsync($"""
            SELECT w.assignee_id, avg(w.hours) / 24.0, count(*) FROM rpt.fact_workflow_step w WHERE w.decided_at >= @since AND {RptSql.Step(s)}
            GROUP BY 1 ORDER BY 2 DESC
            """, r => (r.GetGuid(0), Math.Round(RptSql.Dec(r, 1), 1), RptSql.Int(r, 2)), ct, P(s, p, ("since", since90)));
        await names.PreloadAsync(turn.Select(t => t.Item1), ct);
        var turnRows = new List<IReadOnlyList<object?>>();
        foreach (var (id, days, n) in turn)
        {
            var person = await names.PersonAsync(id, s.Language, ct);
            turnRows.Add([id, person?.Name ?? "—", person?.Initials, person?.Color, days, n]);
        }
        var self = await sql.OneAsync($"SELECT count(*) FROM rpt.fact_workflow_step w WHERE w.sod_disabled AND {RptSql.Step(s)}", r => RptSql.Int(r, 0), ct, P(s, p));
        var kpis = new List<KpiDto>
        {
            new("in_flight", k.Item1, "count", null, [], "/approvals"),
            new("approved_90d", k.Item2, "count", Trend(approvedSpark), approvedSpark, "/analytics?section=approvals"),
            new("returned", k.Item3, "count", null, [], "/analytics?section=approvals"),
            new("fast_track", k.Item4, "count", null, [], "/analytics?section=approvals"),
        };
        return new SectionDto("approvals", kpis,
        [
            new WidgetDto("cycle_by_month", ["month", "days"], months.Select((m, i) => (IReadOnlyList<object?>)[Month(m), cycle.Count > i ? cycle[i] : null]).ToList(),
                new Dictionary<string, object?> { ["target"] = 5 }),
            new WidgetDto("sla", ["within", "steps", "pct"], [[sla.Item1, sla.Item2, sla.Item2 == 0 ? 100 : ComplianceIndex.Pct(sla.Item1, sla.Item2)]]),
            new WidgetDto("turnaround", ["userId", "name", "initials", "color", "avgDays", "steps"], turnRows),
        ], !await sod.PolicyEnabledAsync(ct), self, aiOn);
    }

    // ── RP-05 Exceptions (M14 IExceptionQuery, in the caller's exception scope) ──────────────────────────────────────

    private async Task<SectionDto> ExceptionsAsync(ReportScope s, ReportPeriod p, bool aiOn, CancellationToken ct)
    {
        var caps = await dash.CapsAsync(ct);
        var sodOff = !await sod.PolicyEnabledAsync(ct);
        var self = await sql.OneAsync("SELECT count(*) FROM rpt.fact_workflow_step w WHERE w.sod_disabled AND w.subject_kind = 'exception'", r => RptSql.Int(r, 0), ct);
        if (!caps.Exceptions) return new SectionDto("exceptions", [], [], sodOff, self, aiOn, Hidden: true);
        var k = await exceptions.KpisAsync(ct);
        var list = await exceptions.ListAsync(new ExceptionFilter(Status: "approved,pending"), ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(periods.Now, periods.Zone).DateTime);
        var open = list.Where(e => e.Status is "approved" or "pending").ToList();
        var avgAge = open.Count == 0 ? 0 : Math.Round((decimal)open.Average(e => (periods.Now - e.CreatedAt).TotalDays), 0);
        var spark = k.SparkActive.Select(x => (decimal)x).ToList();
        // "Open" = approved and in force + awaiting a decision, the same definition as the dashboard KPI (FS-M17-7).
        if (spark.Count > 0) spark[^1] = k.Active + k.Pending;
        var kpis = new List<KpiDto>
        {
            new("open", k.Active + k.Pending, "count", Trend(spark, upIsBad: true), spark, "/exceptions"),
            new("expiring30", k.Expiring30, "count", null, [], "/exceptions"),
            new("expired", k.Expired, "count", null, [], "/exceptions?status=expired"),
            new("avg_age", avgAge, "days", null, [], "/exceptions"),
        };
        var months = periods.Months();
        return new SectionDto("exceptions", kpis,
        [
            new WidgetDto("by_risk", ["level", "count"], Rows(new[] { "low", "medium", "high", "critical" }, l => [l, open.Count(e => e.RiskLevel == l)])),
            new WidgetDto("bubbles", ["code", "likelihood", "impact", "daysToExpiry", "level"],
                Rows(open, e => [e.Code, e.Likelihood, e.Impact, Math.Max(0, e.ExpiryDate.DayNumber - today.DayNumber), e.RiskLevel])),
            new WidgetDto("trend", ["month", "active"], months.Select((m, i) => (IReadOnlyList<object?>)[Month(m),
                spark.Count == months.Count ? spark[i] : i >= months.Count - spark.Count ? spark[i - (months.Count - spark.Count)] : null]).ToList()),
        ], sodOff, self, aiOn);
    }

    // ── RP-06 Control coverage (M15) ─────────────────────────────────────────────────────────────────────────────────

    private async Task<SectionDto> CoverageAsync(ReportScope s, bool aiOn, CancellationToken ct)
    {
        var list = await frameworks.ListAsync(true, ct);
        var radar = new List<IReadOnlyList<object?>>();
        foreach (var f in list.Where(f => f.Controls > 0))
            foreach (var d in f.Domains.OrderBy(d => d.Sort))
                radar.Add([f.Short, f.Color, (s.Language == "ar" ? d.NameAr ?? d.NameEn : d.NameEn ?? d.NameAr) ?? d.Code, ComplianceIndex.Pct(d.Mapped, d.Controls)]);
        var months = periods.Months();
        var snaps = (await coverage.TrendAsync(null, 366, ct)).GroupBy(t => new DateOnly(t.Date.Year, t.Date.Month, 1)).ToDictionary(g => g.Key, g => (decimal?)g.Last().Pct);
        var live = ComplianceIndex.Pct(list.Sum(f => f.Mapped), list.Sum(f => f.Controls));
        var series = await dash.SeriesAsync(s with { Kind = ReportScopes.Org }, "coverage", months, m => snaps.GetValueOrDefault(m), live, ct);
        return new SectionDto("coverage", [new KpiDto("coverage", live, "pct", Trend(series), series, "/coverage")],
        [
            new WidgetDto("radar", ["framework", "color", "domain", "pct"], radar),
            new WidgetDto("trend", ["month", "pct"], months.Select((m, i) => (IReadOnlyList<object?>)[Month(m), series.Count > i ? series[i] : null]).ToList(),
                new Dictionary<string, object?> { ["target"] = 85 }),
        ], false, 0, aiOn);
    }

    // ── RP-07 Inventory ──────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<SectionDto> InventoryAsync(ReportScope s, ReportPeriod p, bool aiOn, CancellationToken ct)
    {
        var docs = await sql.ListAsync($"""
            SELECT d.type_code, d.classification, d.status, d.languages, d.translation_status, d.published_at, d.retired_at, d.master_language
            FROM rpt.fact_document d WHERE {RptSql.Doc(s)}
            """, r => (Type: r.GetString(0), Cls: r.GetString(1), Status: r.GetString(2), Langs: r.GetFieldValue<string[]>(3), Trans: r.GetString(4),
                Pub: r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5), Ret: r.IsDBNull(6) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(6),
                Master: r.GetString(7)), ct, P(s, p));
        var typeNames = (await types.ListAsync(true, ct)).ToDictionary(t => t.Code, t => s.Language == "ar" ? t.NameAr : t.NameEn);
        var inForce = docs.Where(d => d.Status is not ("retired" or "archived")).ToList();
        var byType = Rows(inForce.GroupBy(d => d.Type).OrderByDescending(g => g.Count()), g => [g.Key, typeNames.GetValueOrDefault(g.Key, g.Key), g.Count()]);
        var byCls = Rows(Lib.Contracts.Classifications.All, c => [c, inForce.Count(d => d.Cls == c)]);
        var both = inForce.Count(d => d.Langs.Length > 1 && d.Trans != "outdated");
        var outdated = inForce.Count(d => d.Langs.Length > 1 && d.Trans == "outdated");
        var single = inForce.Count(d => d.Langs.Length <= 1);
        var months = periods.Months();
        DateTimeOffset S(DateOnly m) => periods.StartOf(m);
        var pubSeries = await dash.SeriesAsync(s, "published", months, m => docs.Count(d => d.Pub >= S(m) && d.Pub < S(m.AddMonths(1))), null, ct);
        var retSeries = await dash.SeriesAsync(s, "retired", months, m => docs.Count(d => d.Ret >= S(m) && d.Ret < S(m.AddMonths(1))), null, ct);
        var pr = months.Select((m, i) => (IReadOnlyList<object?>)[Month(m), pubSeries.Count > i ? pubSeries[i] : 0, retSeries.Count > i ? retSeries[i] : 0]).ToList();
        return new SectionDto("inventory", [],
        [
            new WidgetDto("by_type", ["type", "label", "count"], byType),
            new WidgetDto("by_classification", ["classification", "count"], byCls),
            new WidgetDto("languages", ["bucket", "count"], [["both_current", both], ["outdated", outdated], ["single", single]]),
            new WidgetDto("published_retired", ["month", "published", "retired"], pr),
        ], false, 0, aiOn);
    }

    // ── RP-09 Violation trends: counts only, k-anonymous (M16) ───────────────────────────────────────────────────────

    private async Task<SectionDto> ViolationsAsync(ReportScope s, bool aiOn, CancellationToken ct)
    {
        var period = StatsPeriod.LastMonths(periods.Now, 12);
        var cat = await violations.ByCategoryAsync(period, ct);
        var months = await violations.ByMonthAsync(period, ct);
        return new SectionDto("violations", [],
        [
            new WidgetDto("by_category", ["key", "label", "count"], Rows(cat, c => [c.Key, s.Language == "ar" ? c.LabelAr : c.LabelEn, c.Count])),
            new WidgetDto("by_month", ["month", "count"], Rows(months, m => [m.Month, m.Count])),
        ], false, 0, aiOn);
    }

    // ── RP-10 User activity ──────────────────────────────────────────────────────────────────────────────────────────

    private async Task<SectionDto> ActivityAsync(ReportScope s, ReportPeriod p, bool aiOn, CancellationToken ct)
    {
        var since = periods.Now.AddDays(-30);
        var k = await sql.OneAsync("""
            SELECT count(DISTINCT x.user_id), count(*) FILTER (WHERE x.mobile), count(*) FROM rpt.fact_session x WHERE x.at >= @since
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1), RptSql.Int(r, 2)), ct, ("since", since));
        var sinceDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(since, periods.Zone).DateTime);
        var hours = await sql.ListAsync("""
            SELECT extract(isodow FROM h.day)::int, h.hour, sum(h.sessions), sum(h.searches), sum(h.ai_questions), sum(h.mobile_sessions)
            FROM rpt.fact_activity_hour h WHERE h.day >= @d90 GROUP BY 1, 2
            """, r => (Dow: RptSql.Int(r, 0), Hour: RptSql.Int(r, 1), Sessions: RptSql.Int(r, 2), Searches: RptSql.Int(r, 3), Ai: RptSql.Int(r, 4), Mobile: RptSql.Int(r, 5)),
            ct, ("d90", sinceDay.AddDays(-60)));
        var recent = await sql.OneAsync("""
            SELECT coalesce(sum(h.searches), 0), coalesce(sum(h.ai_questions), 0), coalesce(sum(h.sessions), 0), coalesce(sum(h.mobile_sessions), 0)
            FROM rpt.fact_activity_hour h WHERE h.day >= @d
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1), RptSql.Int(r, 2), RptSql.Int(r, 3)), ct, ("d", sinceDay));
        var months = periods.Months();
        var mau = Math.Max(k.Item1, 0);
        var mauSpark = await dash.SeriesAsync(s, "mau", months, _ => null, mau, ct);
        var sessions = k.Item3 + recent.Item3;
        var mobile = k.Item2 + recent.Item4;
        var kpis = new List<KpiDto>
        {
            new("mau", mau, "count", Trend(mauSpark), mauSpark, "/analytics?section=activity"),
            new("mobile_share", ComplianceIndex.Pct(mobile, sessions), "pct", null, [], "/analytics?section=activity"),
            new("searches_30d", recent.Item1, "count", null, [], "/analytics?section=activity"),
        };
        if (aiOn) kpis.Add(new KpiDto("ai_30d", recent.Item2, "count", null, [], "/ai-insights"));
        // ISO weekday 1 = Monday … 7 = Sunday; rows run Sunday first like the mockup.
        var heat = new List<IReadOnlyList<object?>>();
        foreach (var dow in new[] { 7, 1, 2, 3, 4, 5, 6 })
        {
            var row = new List<object?> { dow % 7 };
            for (var h = 0; h < 24; h++) row.Add(hours.Where(x => x.Dow == dow && x.Hour == h).Sum(x => x.Sessions + x.Searches));
            heat.Add(row);
        }
        var widgets = new List<WidgetDto>
        {
            new("heatmap", ["weekday", .. Enumerable.Range(0, 24).Select(h => h.ToString(CultureInfo.InvariantCulture))], heat,
                new Dictionary<string, object?> { ["timeZone"] = periods.Zone.Id }),
        };
        if (aiOn)
        {
            var aiSeries = await dash.SeriesAsync(s, "ai_questions", months, _ => null, null, ct);
            widgets.Add(new WidgetDto("ai_per_month", ["month", "count"], months.Select((m, i) => (IReadOnlyList<object?>)[Month(m), aiSeries.Count > i ? aiSeries[i] : 0]).ToList()));
        }
        return new SectionDto("activity", kpis, widgets, false, 0, aiOn);
    }

    // ── Drill-down ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The rows under a clicked bar, cell, slice or bubble (paginated). Violations have no drill-down: counts only (404).</summary>
    public async Task<DrillDto> DrillAsync(string section, string widget, string key, int page, ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        page = Math.Max(1, page);
        switch (section, widget)
        {
            case ("attestation", "heatmap"):
            {
                var parts = key.Split(':');
                if (parts.Length != 2 || !DateOnly.TryParseExact(parts[1] + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
                    throw new EpmsProblemException(400, "drill_key_invalid");
                return await AttestationRowsAsync(section, widget, key, page, s, p,
                    "a.department_code = @k AND a.assigned_at >= @ms AND a.assigned_at < @me2", ct,
                    ("k", parts[0]), ("ms", periods.StartOf(m)), ("me2", periods.StartOf(m.AddMonths(1))));
            }
            case ("attestation", "lowest"):
                return await AttestationRowsAsync(section, widget, key, page, s, p, "a.document_id = @k", ct, ("k", ParseId(key)));
            case ("dashboard", "departments"):
                return s.Kind == ReportScopes.Team
                    ? await AttestationRowsAsync(section, widget, key, page, s, p, "a.user_id = @k", ct, ("k", ParseId(key)))
                    : await AttestationRowsAsync(section, widget, key, page, s, p, "a.department_code = @k", ct, ("k", key));
            case ("reviews", "health_by_owner"):
                return await DocumentRowsAsync(section, widget, key, page, s, p, "d.owner_id = @k AND d.next_review_date IS NOT NULL", ct, ("k", ParseId(key)));
            case ("reviews", "due_per_month"):
            {
                if (!DateOnly.TryParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) throw new EpmsProblemException(400, "drill_key_invalid");
                return await DocumentRowsAsync(section, widget, key, page, s, p, "d.next_review_date >= @ms AND d.next_review_date < @me2", ct, ("ms", m), ("me2", m.AddMonths(1)));
            }
            case ("inventory", "by_type"):
                return await DocumentRowsAsync(section, widget, key, page, s, p, "d.type_code = @k AND d.status NOT IN ('retired', 'archived')", ct, ("k", key));
            case ("inventory", "by_classification"):
                return await DocumentRowsAsync(section, widget, key, page, s, p, "d.classification = @k AND d.status NOT IN ('retired', 'archived')", ct, ("k", key));
            case ("dashboard", "status"):
                return await DocumentRowsAsync(section, widget, key, page, s, p, "d.status = @k", ct, ("k", key));
            case ("approvals", "turnaround"):
                return await StepRowsAsync(section, widget, key, page, s, p, ParseId(key), ct);
            case ("exceptions", "by_risk"):
            case ("exceptions", "bubbles"):
            {
                if (!(await dash.CapsAsync(ct)).Exceptions) throw new ForbiddenException();
                var list = (await exceptions.ListAsync(new ExceptionFilter(Status: "approved,pending"), ct))
                    .Where(e => widget == "by_risk" ? e.RiskLevel == key : e.Code == key).OrderByDescending(e => e.RiskScore).ToList();
                var rows = Rows(list.Skip((page - 1) * PageSize).Take(PageSize), e => [e.Code, s.Language == "ar" ? e.TitleAr ?? e.TitleEn : e.TitleEn, e.DocumentCode,
                    e.RiskLevel, e.RiskScore, e.Status, e.ExpiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)]);
                return new DrillDto(section, widget, key, ["code", "title", "document", "risk", "score", "status", "expiry"], rows, list.Count, page, PageSize,
                    widget == "by_risk" ? $"/exceptions?status=approved,pending" : $"/exceptions/{key}");
            }
            default:
                throw new NotFoundException("drill_unavailable");
        }
    }

    /// <summary>Code and title of a document, redacted for a Confidential / Restricted one the viewer may not see (SDC-05, SDC-13).</summary>
    private async Task<(string? Code, string Title)> NameAsync(ReportScope s, Guid id, string classification, string? code, string? en, string? ar, CancellationToken ct) =>
        await guard.CanSeeAsync(s.UserId, id, classification, ct)
            ? (code, (s.Language == "ar" ? ar ?? en : en ?? ar) ?? code ?? "")
            : (null, DocGuard.Redacted(s.Language));

    private static Guid ParseId(string key) => Guid.TryParse(key, out var g) ? g : throw new EpmsProblemException(400, "drill_key_invalid");

    private async Task<DrillDto> AttestationRowsAsync(string section, string widget, string key, int page, ReportScope s, ReportPeriod p, string where,
        CancellationToken ct, params (string, object?)[] extra)
    {
        var ps = P(s, p, [.. extra, ("off", (page - 1) * PageSize), ("lim", PageSize)]);
        var total = await sql.OneAsync($"SELECT count(*) FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} AND {where} AND {RptSql.Att(s)}",
            r => RptSql.Int(r, 0), ct, ps);
        var rows = await sql.ListAsync($"""
            SELECT a.user_id, d.code, d.title_en, d.title_ar,
                   CASE WHEN a.status IN ('assigned', 'in_progress') AND a.due_at < @now THEN 'overdue' ELSE a.status END, a.assigned_at, a.due_at, a.completed_at,
                   a.document_id, d.classification
            FROM rpt.fact_attestation a LEFT JOIN rpt.fact_document d ON d.document_id = a.document_id
            WHERE a.status IN {RptSql.Current} AND {where} AND {RptSql.Att(s)} ORDER BY a.due_at, a.attestation_id OFFSET @off LIMIT @lim
            """, r => (User: r.GetGuid(0), Code: RptSql.Str(r, 1), En: RptSql.Str(r, 2), Ar: RptSql.Str(r, 3), Status: r.GetString(4),
                Assigned: r.GetFieldValue<DateTimeOffset>(5), Due: r.GetFieldValue<DateTimeOffset>(6), Done: r.IsDBNull(7) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(7), Doc: r.GetGuid(8), Cls: RptSql.Str(r, 9)),
            ct, ps);
        await names.PreloadAsync(rows.Select(x => x.User), ct);
        var list = new List<IReadOnlyList<object?>>();
        foreach (var x in rows)
        {
            var (code, title) = await NameAsync(s, x.Doc, x.Cls ?? Lib.Contracts.Classifications.Restricted, x.Code, x.En, x.Ar, ct);
            list.Add([(await names.PersonAsync(x.User, s.Language, ct))?.Name ?? "—", code, title, x.Status, x.Assigned, x.Due, x.Done]);
        }
        return new DrillDto(section, widget, key, ["person", "document", "title", "status", "assigned", "due", "completed"], list, total, page, PageSize, "/team");
    }

    private async Task<DrillDto> DocumentRowsAsync(string section, string widget, string key, int page, ReportScope s, ReportPeriod p, string where,
        CancellationToken ct, params (string, object?)[] extra)
    {
        var ps = P(s, p, [.. extra, ("off", (page - 1) * PageSize), ("lim", PageSize)]);
        var total = await sql.OneAsync($"SELECT count(*) FROM rpt.fact_document d WHERE {where} AND {RptSql.Doc(s)}", r => RptSql.Int(r, 0), ct, ps);
        var rows = await sql.ListAsync($"""
            SELECT d.code, d.title_en, d.title_ar, d.status, d.owner_id, d.department_code, d.next_review_date, d.is_review_overdue, d.document_id, d.classification
            FROM rpt.fact_document d WHERE {where} AND {RptSql.Doc(s)} ORDER BY d.code OFFSET @off LIMIT @lim
            """, r => (Code: r.GetString(0), En: RptSql.Str(r, 1), Ar: RptSql.Str(r, 2), Status: r.GetString(3), Owner: r.GetGuid(4), Dept: r.GetString(5),
                Next: r.IsDBNull(6) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(6), Overdue: r.GetBoolean(7), Doc: r.GetGuid(8), Cls: r.GetString(9)), ct, ps);
        await names.PreloadAsync(rows.Select(x => x.Owner), ct);
        var list = new List<IReadOnlyList<object?>>();
        foreach (var x in rows)
        {
            var (code, title) = await NameAsync(s, x.Doc, x.Cls, x.Code, x.En, x.Ar, ct);
            list.Add([code, title, x.Status, (await names.PersonAsync(x.Owner, s.Language, ct))?.Name,
                await names.UnitAsync(x.Dept, s.Language, ct), x.Next?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x.Overdue]);
        }
        var link = widget == "by_type" ? $"/documents?type={Uri.EscapeDataString(key)}" : widget == "status" ? $"/documents?status={Uri.EscapeDataString(key)}"
            : section == "reviews" ? "/reviews" : "/documents";
        return new DrillDto(section, widget, key, ["code", "title", "status", "owner", "department", "nextReview", "overdue"], list, total, page, PageSize, link);
    }

    private async Task<DrillDto> StepRowsAsync(string section, string widget, string key, int page, ReportScope s, ReportPeriod p, Guid assignee, CancellationToken ct)
    {
        var ps = P(s, p, ("k", assignee), ("since", periods.Now.AddDays(-90)), ("off", (page - 1) * PageSize), ("lim", PageSize));
        var total = await sql.OneAsync($"SELECT count(*) FROM rpt.fact_workflow_step w WHERE w.assignee_id = @k AND w.decided_at >= @since AND {RptSql.Step(s)}",
            r => RptSql.Int(r, 0), ct, ps);
        var rows = await sql.ListAsync($"""
            SELECT d.code, d.title_en, d.title_ar, w.step_name_en, w.step_name_ar, w.decision, w.hours, w.within_sla, w.decided_at, w.document_id, d.classification
            FROM rpt.fact_workflow_step w LEFT JOIN rpt.fact_document d ON d.document_id = w.document_id
            WHERE w.assignee_id = @k AND w.decided_at >= @since AND {RptSql.Step(s)} ORDER BY w.decided_at DESC OFFSET @off LIMIT @lim
            """, r => (Code: RptSql.Str(r, 0), En: RptSql.Str(r, 1), Ar: RptSql.Str(r, 2), Step: s.Language == "ar" ? r.GetString(4) : r.GetString(3),
                Decision: r.GetString(5), Days: Math.Round(RptSql.Dec(r, 6) / 24m, 1), Sla: r.GetBoolean(7), At: r.GetFieldValue<DateTimeOffset>(8), Doc: RptSql.Id(r, 9),
                Cls: RptSql.Str(r, 10)), ct, ps);
        var list = new List<IReadOnlyList<object?>>();
        foreach (var x in rows)
        {
            // Steps on exceptions have no document: their code/title stay empty.
            var (code, title) = x.Doc is { } doc ? await NameAsync(s, doc, x.Cls ?? Lib.Contracts.Classifications.Restricted, x.Code ?? "", x.En, x.Ar, ct) : (null, null);
            list.Add([code, title, x.Step, x.Decision, x.Days, x.Sla, x.At]);
        }
        return new DrillDto(section, widget, key, ["document", "title", "step", "decision", "days", "withinSla", "decided"], list, total, page, PageSize, "/approvals");
    }
}
