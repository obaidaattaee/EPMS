using Epms.Kernel.Api;
using Epms.Kernel.Flags;
using Epms.Kernel.Notifications;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rpt.Application;

public sealed record TrendDto(string Dir, decimal Delta, string Tone);
public sealed record KpiDto(string Key, decimal? Value, string Unit, TrendDto? Trend, IReadOnlyList<decimal> Spark, string Href);
public sealed record HeroStatDto(string Key, int Value);
public sealed record ScopeDto(string Kind, IReadOnlyList<string> Available, string TenantName, string? UnitName);
public sealed record SummaryDto(ScopeDto Scope, string Period, int Index, decimal? IndexTrend, IndexWeights Weights, IReadOnlyList<HeroStatDto> Hero,
    IReadOnlyList<KpiDto> Kpis, DashboardCaps Caps);
/// <summary>What the caller may see or do on the dashboard (the UI hides the rest; the API enforces it independently).</summary>
public sealed record DashboardCaps(bool Remind, bool Schedule, bool Export, bool Frameworks, bool Exceptions, bool Ai, bool Analytics, bool Weights);
public sealed record TrendSeriesDto(IReadOnlyList<string> Months, IReadOnlyList<decimal?> Attestation, IReadOnlyList<decimal?> Coverage, int Target);
public sealed record StatusCountDto(string Status, int Count);
public sealed record DepartmentBarDto(string Key, string Label, int Completed, int InProgress, int Overdue, int Total, decimal CompletedPct, decimal InProgressPct,
    decimal OverduePct);
/// <summary>Attestation completion of one document (G-M13-5, Documents list).</summary>
public sealed record DocumentRateDto(Guid DocumentId, int Completed, int Total, int Pct);
public sealed record DomainShareDto(string Name, int Pct);
public sealed record FrameworkReadinessDto(Guid Id, string Short, string Name, string Color, int Mapped, int Controls, int Pct, int Gaps, IReadOnlyList<DomainShareDto> Domains);
public sealed record PipelineDto(int Draft, int InReview, int Approved, int Published, decimal? AvgDaysToApprove, int StepsWithinSlaPct, int FastTrackInFlight,
    bool SodDisabled, int SelfApproved);
public sealed record RiskMatrixDto(bool Hidden, IReadOnlyList<RiskCell> Cells);
public sealed record ActivityDto(Guid Id, DateTimeOffset At, PersonRef? Actor, string Verb, string ObjectType, string ObjectId, string? Label, string Icon, string Tone);
public sealed record ActivityPageDto(IReadOnlyList<ActivityDto> Items, string? NextCursor);
public sealed record AttentionRowDto(Guid DocumentId, string Code, string Title, string Issue, DateOnly? Due, PersonRef? Owner, string Department, int? Rate);
public sealed record RemindResult(int Owners, int Documents);

/// <summary>
/// Dashboard widgets (M17 §7.1, RP-01). Every number is computed in the resolved scope on the rpt read model; exceptions and coverage come from
/// M14/M15 query contracts (themselves scoped to the caller). Org-scope trends overlay the monthly history (seed, imports, month-end snapshots).
/// </summary>
internal sealed class DashboardQueries(RptDbContext db, RptSql sql, RptAccess access, WeightsReader weights, Periods periods, Names names, AiSwitch ai,
    IFeatureFlags flags, IFrameworkQuery frameworks, ICoverageQuery coverage, IExceptionQuery exceptions, DocGuard guard, TenantName tenant,
    Epms.Modules.Iam.Contracts.ISeparationOfDuties sod)
{
    public const int Target = 90;

    private (string, object?)[] P(ReportScope s, ReportPeriod p, params (string, object?)[] extra) =>
        [.. RptSql.Params(s, p, periods.Now), ("tz", periods.Zone.Id), .. extra];

    // ── Index components ─────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<(int Completed, int Open, int Overdue)> AttestationCountsAsync(ReportScope s, ReportPeriod p, CancellationToken ct) =>
        await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE a.status = 'completed'),
                   count(*) FILTER (WHERE a.status IN ('assigned', 'in_progress') AND a.due_at >= @now),
                   count(*) FILTER (WHERE a.status = 'overdue' OR (a.status IN ('assigned', 'in_progress') AND a.due_at < @now))
            FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} AND {RptSql.Att(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1), RptSql.Int(r, 2)), ct, P(s, p));

    public async Task<(int OnTime, int Total)> ReviewCountsAsync(ReportScope s, ReportPeriod p, CancellationToken ct) =>
        await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE NOT d.is_review_overdue), count(*) FROM rpt.fact_document d
            WHERE d.next_review_date IS NOT NULL AND d.status IN ('published', 'under_revision') AND {RptSql.Doc(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1)), ct, P(s, p));

    public async Task<(int Within, int Total)> SlaCountsAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var inPeriod = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE w.within_sla), count(*) FROM rpt.fact_workflow_step w
            WHERE w.decided_at >= @from AND w.decided_at < @to AND {RptSql.Step(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1)), ct, P(s, p));
        if (inPeriod.Item2 > 0) return inPeriod;
        // No decisions in the window: the rate over every recorded step (documented, D-M17-4).
        return await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE w.within_sla), count(*) FROM rpt.fact_workflow_step w WHERE w.decided_at < @to AND {RptSql.Step(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1)), ct, P(s, p));
    }

    public async Task<(int Mapped, int Controls)> CoverageCountsAsync(CancellationToken ct)
    {
        var list = await frameworks.ListAsync(true, ct);
        return (list.Sum(f => f.Mapped), list.Sum(f => f.Controls));
    }

    public async Task<IndexComponents> ComponentsAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var a = await AttestationCountsAsync(s, p, ct);
        var r = await ReviewCountsAsync(s, p, ct);
        var c = await CoverageCountsAsync(ct);
        var w = await SlaCountsAsync(s, p, ct);
        return new IndexComponents(ComplianceIndex.Rate(a.Completed, a.Completed + a.Open + a.Overdue), ComplianceIndex.Rate(r.OnTime, r.Total),
            ComplianceIndex.Rate(c.Mapped, c.Controls), w.Total == 0 ? 100 : ComplianceIndex.Rate(w.Within, w.Total));
    }

    /// <summary>The same formula over the previous window: attestations as they stood at its end, coverage from the M15 snapshots, SLA over its steps.</summary>
    private async Task<IndexComponents> PreviousComponentsAsync(ReportScope s, ReportPeriod p, IndexComponents now, CancellationToken ct)
    {
        var prev = p.Previous();
        var a = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE a.status = 'completed' AND a.completed_at < @to), count(*) FROM rpt.fact_attestation a
            WHERE a.assigned_at < @to AND a.status IN {RptSql.Current} AND {RptSql.Att(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1)), ct, P(s, prev));
        var w = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE w.within_sla), count(*) FROM rpt.fact_workflow_step w
            WHERE w.decided_at >= @from AND w.decided_at < @to AND {RptSql.Step(s)}
            """, r => (RptSql.Int(r, 0), RptSql.Int(r, 1)), ct, P(s, prev));
        var days = Math.Max(1, (int)Math.Ceiling((periods.Now - p.From).TotalDays) + 1);
        var trend = await coverage.TrendAsync(null, days, ct);
        var cov = trend.Count > 0 ? trend[0].Pct : now.Coverage;
        return new IndexComponents(a.Item2 == 0 ? now.Attestation : ComplianceIndex.Rate(a.Item1, a.Item2), now.Reviews, cov,
            w.Item2 == 0 ? now.Sla : ComplianceIndex.Rate(w.Item1, w.Item2));
    }

    public async Task<DashboardCaps> CapsAsync(CancellationToken ct) => new(access.CanRemind, access.CanSchedule, true, access.SeesFrameworks,
        access.SeesExceptions && await flags.IsEnabledAsync(KernelFlags.Exceptions, ct), await ai.OnAsync(ct), access.CanAnalytics, access.CanConfigureWeights);

    // ── Summary ──────────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<SummaryDto> SummaryAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var w = await weights.GetAsync(ct);
        var c = await ComponentsAsync(s, p, ct);
        var index = ComplianceIndex.Compute(w, c);
        var before = ComplianceIndex.Compute(w, await PreviousComponentsAsync(s, p, c, ct));
        var caps = await CapsAsync(ct);
        var hero = new[]
        {
            new HeroStatDto("attestation", ComplianceIndex.Pct(c.Attestation, 100)), new HeroStatDto("reviews", ComplianceIndex.Pct(c.Reviews, 100)),
            new HeroStatDto("coverage", ComplianceIndex.Pct(c.Coverage, 100)), new HeroStatDto("sla", ComplianceIndex.Pct(c.Sla, 100)),
        };
        var unit = s.Kind == ReportScopes.Team ? await names.UnitAsync(s.UnitCode, s.Language, ct) : null;
        return new SummaryDto(new ScopeDto(s.Kind, access.Scopes.Where(RptAccess.DashboardScopes.Contains).ToList(), tenant.For(s.Language), unit), p.Key,
            index, index - before, w, hero, await KpisAsync(s, p, caps, ct), caps);
    }

    private static TrendDto? Trend(IReadOnlyList<decimal> spark, bool upIsBad = false)
    {
        if (spark.Count < 2) return null;
        var d = spark[^1] - spark[^2];
        var dir = d > 0 ? "up" : d < 0 ? "down" : "flat";
        var tone = d == 0 ? "neutral" : (d > 0) ^ upIsBad ? "good" : "bad";
        return new TrendDto(dir, Math.Round(d, 1), tone);
    }

    private async Task<List<KpiDto>> KpisAsync(ReportScope s, ReportPeriod p, DashboardCaps caps, CancellationToken ct)
    {
        var months = periods.Months();
        var start = periods.StartOf(months[0]);
        var list = new List<KpiDto>();

        // Published documents: in force at each month end (history for the org, computed otherwise).
        var docs = await sql.ListAsync($"SELECT d.published_at, d.retired_at, d.status FROM rpt.fact_document d WHERE {RptSql.Doc(s)}",
            r => (r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0), r.IsDBNull(1) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(1),
                r.GetString(2)), ct, P(s, p));
        var published = docs.Count(d => d.Item3 is DocumentStatuses.Published or DocumentStatuses.UnderRevision);
        var pubSpark = await SeriesAsync(s, "published_total", months, m =>
        {
            var end = periods.StartOf(m.AddMonths(1));
            return docs.Count(d => d.Item1 < end && (d.Item2 is null || d.Item2 >= end));
        }, published, ct);
        list.Add(new KpiDto("published", published, "count", Trend(pubSpark), pubSpark, "/library"));

        // Acknowledgments this month (completions in the current calendar month).
        var acks = (await sql.ListAsync($"""
            SELECT date_trunc('month', a.completed_at AT TIME ZONE @tz)::date, count(*) FROM rpt.fact_attestation a
            WHERE a.status = 'completed' AND a.completed_at >= @start AND {RptSql.Att(s)} GROUP BY 1
            """, r => (r.GetFieldValue<DateOnly>(0), RptSql.Int(r, 1)), ct, P(s, p, ("start", start)))).ToDictionary(x => x.Item1, x => x.Item2);
        var ackSpark = await SeriesAsync(s, "acks", months, m => acks.GetValueOrDefault(m), acks.GetValueOrDefault(months[^1]), ct);
        list.Add(new KpiDto("acks", ackSpark[^1], "count", Trend(ackSpark), ackSpark, "/analytics?section=attestation"));

        // Overdue reviews (bad when up).
        var overdue = await sql.OneAsync($"SELECT count(*) FROM rpt.fact_document d WHERE d.is_review_overdue AND d.status IN ('published', 'under_revision') AND {RptSql.Doc(s)}",
            r => RptSql.Int(r, 0), ct, P(s, p));
        var overdueSpark = await SeriesAsync(s, "overdue_reviews", months, _ => null, overdue, ct);
        list.Add(new KpiDto("overdue_reviews", overdue, "count", Trend(overdueSpark, upIsBad: true), overdueSpark, "/reviews"));

        // Open exceptions (approved + pending) from M14, only with exc.view.
        if (caps.Exceptions)
        {
            var k = await exceptions.KpisAsync(ct);
            var spark = k.SparkActive.Select(x => (decimal)x).ToList();
            if (spark.Count > 0) spark[^1] = k.Active + k.Pending;
            list.Add(new KpiDto("open_exceptions", k.Active + k.Pending, "count", Trend(spark, upIsBad: true), spark, "/exceptions"));
        }

        // Average approval time (days, down is good): approved document instances that ended in the period.
        var cycle = await sql.ListAsync($"""
            SELECT date_trunc('month', w.ended_at AT TIME ZONE @tz)::date, avg(extract(epoch FROM w.ended_at - w.started_at) / 86400.0)
            FROM rpt.fact_workflow_instance w WHERE w.status = 'approved' AND w.subject_kind = 'document_version' AND w.ended_at >= @start AND {RptSql.Instance(s)}
            GROUP BY 1
            """, r => (r.GetFieldValue<DateOnly>(0), Math.Round(RptSql.Dec(r, 1), 1)), ct, P(s, p, ("start", start)));
        var cycles = cycle.ToDictionary(x => x.Item1, x => x.Item2);
        // Months without a finished approval fall back to the approval-step turnaround (FS-M17-4), as the Approvals page measures it.
        foreach (var (m, d) in await sql.ListAsync($"""
            SELECT date_trunc('month', w.decided_at AT TIME ZONE @tz)::date, avg(w.hours) / 24.0
            FROM rpt.fact_workflow_step w WHERE w.subject_kind = 'document_version' AND w.decided_at >= @start AND {RptSql.Step(s)}
            GROUP BY 1
            """, r => (r.GetFieldValue<DateOnly>(0), Math.Round(RptSql.Dec(r, 1), 1)), ct, P(s, p, ("start", start))))
            cycles.TryAdd(m, d);
        var avgDays = await AvgDaysToApproveAsync(s, p, ct);
        var daySpark = await SeriesAsync(s, "approval_days", months, m => cycles.TryGetValue(m, out var v) ? v : null, avgDays, ct);
        list.Add(new KpiDto("approval_days", avgDays, "days", Trend(daySpark, upIsBad: true), daySpark, "/analytics?section=approvals"));

        // AI questions answered % (hidden when the AI flag is off; M22 feeds it).
        if (caps.Ai)
        {
            var aiSpark = await SeriesAsync(s, "ai_answered", months, _ => null, null, ct);
            list.Add(new KpiDto("ai_answered", aiSpark.Count > 0 ? aiSpark[^1] : 0, "pct", Trend(aiSpark), aiSpark, "/ai-insights"));
        }
        return list;
    }

    /// <summary>
    /// Average days to approve in the period: submission → final approval of document versions that finished in it. When none finished, the
    /// average approval-step turnaround (task → decision) of steps decided in it, so the KPI agrees with the Approvals page; null when neither
    /// happened (shown as "—", never as 0 days) (FS-M17-4).
    /// </summary>
    public async Task<decimal?> AvgDaysToApproveAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var cycle = await sql.OneAsync($"""
            SELECT avg(extract(epoch FROM w.ended_at - w.started_at) / 86400.0) FROM rpt.fact_workflow_instance w
            WHERE w.status = 'approved' AND w.subject_kind = 'document_version' AND w.ended_at >= @from AND w.ended_at < @to AND {RptSql.Instance(s)}
            """, r => r.IsDBNull(0) ? (decimal?)null : RptSql.Dec(r, 0), ct, P(s, p));
        cycle ??= await sql.OneAsync($"""
            SELECT avg(w.hours) / 24.0 FROM rpt.fact_workflow_step w
            WHERE w.subject_kind = 'document_version' AND w.decided_at >= @from AND w.decided_at < @to AND {RptSql.Step(s)}
            """, r => r.IsDBNull(0) ? (decimal?)null : RptSql.Dec(r, 0), ct, P(s, p));
        return cycle is { } d ? Math.Round(d, 1) : null;
    }

    /// <summary>
    /// 12 monthly points, oldest first. The current month is the live value; earlier months come from the computed series, and for the org scope
    /// the stored monthly history (seed, import, snapshot) wins where it exists. Empty when nothing is known at all.
    /// </summary>
    public async Task<List<decimal>> SeriesAsync(ReportScope s, string metric, IReadOnlyList<DateOnly> months, Func<DateOnly, decimal?> computed, decimal? live,
        CancellationToken ct, string key = "")
    {
        var history = s.IsOrg ? await HistoryAsync(metric, key, ct) : [];
        var points = months.Select((m, i) => i == months.Count - 1 && live is not null ? live : history.TryGetValue(m, out var h) ? h : computed(m)).ToList();
        return points.All(x => x is null) ? [] : points.Select(x => x ?? 0).ToList();
    }

    public async Task<Dictionary<DateOnly, decimal>> HistoryAsync(string metric, string key, CancellationToken ct) =>
        await db.Metrics.AsNoTracking().Where(m => m.Metric == metric && m.Key == key).ToDictionaryAsync(m => m.Month, m => m.Value, ct);

    // ── Widgets ──────────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<TrendSeriesDto> TrendAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var months = periods.Months();
        var start = periods.StartOf(months[0]);
        var att = (await sql.ListAsync($"""
            SELECT date_trunc('month', a.assigned_at AT TIME ZONE @tz)::date, count(*) FILTER (WHERE a.status = 'completed'), count(*)
            FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} AND a.assigned_at >= @start AND {RptSql.Att(s)} GROUP BY 1
            """, r => (r.GetFieldValue<DateOnly>(0), RptSql.Int(r, 1), RptSql.Int(r, 2)), ct, P(s, p, ("start", start))))
            .ToDictionary(x => x.Item1, x => (decimal?)ComplianceIndex.Pct(x.Item2, x.Item3));
        var current = await AttestationCountsAsync(s, p, ct);
        var attSeries = await SeriesAsync(s, "attestation", months, m => att.GetValueOrDefault(m),
            ComplianceIndex.Pct(current.Completed, current.Completed + current.Open + current.Overdue), ct);
        var covTrend = await coverage.TrendAsync(null, 366, ct);
        var cov = covTrend.GroupBy(t => new DateOnly(t.Date.Year, t.Date.Month, 1)).ToDictionary(g => g.Key, g => (decimal?)g.Last().Pct);
        var c = await CoverageCountsAsync(ct);
        var covSeries = await SeriesAsync(s with { Kind = ReportScopes.Org }, "coverage", months, m => cov.GetValueOrDefault(m), ComplianceIndex.Pct(c.Mapped, c.Controls), ct);
        return new TrendSeriesDto(months.Select(m => m.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)).ToList(),
            attSeries.Count == 0 ? months.Select(_ => (decimal?)null).ToList() : attSeries.Select(x => (decimal?)x).ToList(),
            covSeries.Count == 0 ? months.Select(_ => (decimal?)null).ToList() : covSeries.Select(x => (decimal?)x).ToList(), Target);
    }

    public async Task<IReadOnlyList<StatusCountDto>> StatusMixAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var counts = (await sql.ListAsync($"SELECT d.status, count(*) FROM rpt.fact_document d WHERE {RptSql.Doc(s)} GROUP BY 1",
            r => (r.GetString(0), RptSql.Int(r, 1)), ct, P(s, p))).ToDictionary(x => x.Item1, x => x.Item2);
        return DocumentStatuses.All.Select(k => new StatusCountDto(k, counts.GetValueOrDefault(k))).ToList();
    }

    /// <summary>Attestation by department (org, own) or by person (team: "My team by person"), sorted by completion.</summary>
    public async Task<IReadOnlyList<DepartmentBarDto>> DepartmentsAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var byPerson = s.Kind == ReportScopes.Team;
        var group = byPerson ? "a.user_id::text" : "a.department_code";
        var rows = await sql.ListAsync($"""
            SELECT {group}, count(*) FILTER (WHERE a.status = 'completed'),
                   count(*) FILTER (WHERE a.status IN ('assigned', 'in_progress') AND a.due_at >= @now),
                   count(*) FILTER (WHERE a.status = 'overdue' OR (a.status IN ('assigned', 'in_progress') AND a.due_at < @now))
            FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} AND {RptSql.Att(s)} GROUP BY 1
            """, r => (r.IsDBNull(0) ? "" : r.GetString(0), RptSql.Int(r, 1), RptSql.Int(r, 2), RptSql.Int(r, 3)), ct, P(s, p));
        if (byPerson) await names.PreloadAsync(rows.Select(x => Guid.Parse(x.Item1)), ct);
        var result = new List<DepartmentBarDto>();
        foreach (var (key, done, prog, over) in rows)
        {
            var total = done + prog + over;
            if (total == 0) continue;
            var label = byPerson ? (await names.PersonAsync(Guid.Parse(key), s.Language, ct))?.Name ?? key : await names.UnitAsync(key, s.Language, ct);
            decimal Pc(int n) => Math.Round(n * 100m / total, 1);
            result.Add(new DepartmentBarDto(key, label, done, prog, over, total, Pc(done), Pc(prog), Pc(over)));
        }
        return result.OrderByDescending(r => r.CompletedPct).ThenBy(r => r.Label, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// G-M13-5: attestation completion per document for the Documents list (current assignments in the caller's dashboard scope), only for the
    /// documents asked about (one page of the list).
    /// </summary>
    public async Task<IReadOnlyList<DocumentRateDto>> DocumentRatesAsync(ReportScope s, ReportPeriod p, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rows = await sql.ListAsync($"""
            SELECT a.document_id, count(*) FILTER (WHERE a.status = 'completed'), count(*)
            FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} AND a.document_id = ANY(@ids) AND {RptSql.Att(s)} GROUP BY 1
            """, r => (r.GetGuid(0), RptSql.Int(r, 1), RptSql.Int(r, 2)), ct, P(s, p, ("ids", ids.ToArray())));
        return rows.Where(x => x.Item3 > 0).Select(x => new DocumentRateDto(x.Item1, x.Item2, x.Item3, ComplianceIndex.Pct(x.Item2, x.Item3))).ToList();
    }

    public async Task<IReadOnlyList<FrameworkReadinessDto>> FrameworksAsync(string lang, CancellationToken ct)
    {
        if (!access.SeesFrameworks) throw new ForbiddenException();
        return (await frameworks.ListAsync(true, ct)).Where(f => f.Controls > 0).Select(f => new FrameworkReadinessDto(f.Id, f.Short,
            (lang == "ar" ? f.NameAr ?? f.NameEn : f.NameEn ?? f.NameAr) ?? f.Short, f.Color, f.Mapped, f.Controls, f.Pct, f.Controls - f.Mapped,
            f.Domains.OrderBy(d => d.Sort).Select(d => new DomainShareDto((lang == "ar" ? d.NameAr ?? d.NameEn : d.NameEn ?? d.NameAr) ?? d.Code,
                ComplianceIndex.Pct(d.Mapped, d.Controls))).ToList())).ToList();
    }

    public async Task<PipelineDto> PipelineAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var mix = (await StatusMixAsync(s, p, ct)).ToDictionary(x => x.Status, x => x.Count);
        var sla = await SlaCountsAsync(s, p, ct);
        var fast = await sql.OneAsync($"""
            SELECT count(*) FROM rpt.fact_workflow_instance w WHERE w.fast_track AND w.status IN ('running', 'info_requested') AND {RptSql.Instance(s)}
            """, r => RptSql.Int(r, 0), ct, P(s, p));
        var self = await sql.OneAsync($"SELECT count(*) FROM rpt.fact_workflow_step w WHERE w.sod_disabled AND {RptSql.Step(s)}", r => RptSql.Int(r, 0), ct, P(s, p));
        return new PipelineDto(mix.GetValueOrDefault(DocumentStatuses.Draft) + mix.GetValueOrDefault(DocumentStatuses.UnderRevision),
            mix.GetValueOrDefault(DocumentStatuses.InReview), mix.GetValueOrDefault(DocumentStatuses.Approved), mix.GetValueOrDefault(DocumentStatuses.Published),
            await AvgDaysToApproveAsync(s, p, ct), sla.Total == 0 ? 100 : ComplianceIndex.Pct(sla.Within, sla.Total), fast, !await sod.PolicyEnabledAsync(ct), self);
    }

    public async Task<RiskMatrixDto> RiskMatrixAsync(CancellationToken ct)
    {
        if (!(await CapsAsync(ct)).Exceptions) return new RiskMatrixDto(true, []);
        return new RiskMatrixDto(false, await exceptions.CountByRiskCellAsync(ct));
    }

    /// <summary>Feed items in scope, newest first (cursor = "ticks:id"). Confidential and Restricted items show only to people who may see the document.</summary>
    public async Task<ActivityPageDto> ActivityAsync(ReportScope s, ReportPeriod p, string? cursor, CancellationToken ct)
    {
        DateTimeOffset? before = null;
        if (cursor is not null && long.TryParse(cursor.Split(':')[0], out var ticks)) before = new DateTimeOffset(ticks, TimeSpan.Zero);
        var rows = await sql.ListAsync($"""
            SELECT f.id, f.at, f.actor_id, f.verb_key, f.object_type, f.object_id, f.object_label_en, f.object_label_ar, f.icon, f.tone, f.classification,
                   f.scope_owner_id, f.document_id
            FROM rpt.activity_feed f WHERE {RptSql.Feed(s)} AND (@before::timestamptz IS NULL OR f.at < @before) ORDER BY f.at DESC LIMIT 40
            """, r => (Id: r.GetGuid(0), At: r.GetFieldValue<DateTimeOffset>(1), Actor: RptSql.Id(r, 2), Verb: r.GetString(3), Type: r.GetString(4),
                Obj: r.GetString(5), En: RptSql.Str(r, 6), Ar: RptSql.Str(r, 7), Icon: r.GetString(8), Tone: r.GetString(9), Cls: r.GetString(10), Doc: RptSql.Id(r, 12)),
            ct, P(s, p, ("before", before)));
        await names.PreloadAsync(rows.Where(x => x.Actor is not null).Select(x => x.Actor!.Value), ct);
        var items = new List<ActivityDto>();
        foreach (var x in rows)
        {
            // Fail closed: Confidential / Restricted items show only when the item names a document the viewer may see.
            if (!await guard.CanSeeAsync(s.UserId, x.Doc, x.Cls, ct)) continue;
            items.Add(new ActivityDto(x.Id, x.At, await names.PersonAsync(x.Actor, s.Language, ct), x.Verb, x.Type, x.Obj, s.Language == "ar" ? x.Ar ?? x.En : x.En ?? x.Ar,
                x.Icon, x.Tone));
            if (items.Count == 20) break;
        }
        var next = items.Count == 20 ? $"{items[^1].At.UtcTicks}:{items[^1].Id}" : null;
        return new ActivityPageDto(items, next);
    }

    /// <summary>Overdue reviews, documents under 70% attestation and outdated translations, in scope.</summary>
    public async Task<IReadOnlyList<AttentionRowDto>> AttentionAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        var rows = await sql.ListAsync($"""
            WITH att AS (
                SELECT a.document_id, count(*) FILTER (WHERE a.status = 'completed') AS done, count(*) AS total,
                       min(a.due_at) FILTER (WHERE a.status IN {RptSql.Open}) AS due
                FROM rpt.fact_attestation a WHERE a.status IN {RptSql.Current} GROUP BY a.document_id)
            SELECT d.document_id, d.code, d.title_en, d.title_ar, d.owner_id, d.department_code, d.is_review_overdue, d.next_review_date,
                   d.translation_status, att.done, att.total, att.due, d.classification
            FROM rpt.fact_document d LEFT JOIN att ON att.document_id = d.document_id
            WHERE d.status IN ('published', 'under_revision') AND {RptSql.Doc(s)}
              AND (d.is_review_overdue OR d.translation_status = 'outdated' OR (att.total > 0 AND att.done * 100 < att.total * 70))
            """, r => (Id: r.GetGuid(0), Code: r.GetString(1), En: RptSql.Str(r, 2), Ar: RptSql.Str(r, 3), Owner: r.GetGuid(4), Dept: r.GetString(5),
                Overdue: r.GetBoolean(6), Next: r.IsDBNull(7) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(7), Trans: r.GetString(8),
                Done: RptSql.Int(r, 9), Total: RptSql.Int(r, 10), Due: r.IsDBNull(11) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(11), Cls: r.GetString(12)), ct, P(s, p));
        await names.PreloadAsync(rows.Select(x => x.Owner), ct);
        var list = new List<AttentionRowDto>();
        foreach (var x in rows)
        {
            var visible = await guard.CanSeeAsync(s.UserId, x.Id, x.Cls, ct);
            var title = visible ? (s.Language == "ar" ? x.Ar ?? x.En : x.En ?? x.Ar) ?? x.Code : DocGuard.Redacted(s.Language);
            var code = visible ? x.Code : "";
            var owner = await names.PersonAsync(x.Owner, s.Language, ct);
            var dept = await names.UnitAsync(x.Dept, s.Language, ct);
            if (x.Overdue) list.Add(new AttentionRowDto(x.Id, code, title, "review_overdue", x.Next, owner, dept, null));
            if (x.Total > 0 && x.Done * 100 < x.Total * 70)
                list.Add(new AttentionRowDto(x.Id, code, title, "attestation_below_70", x.Due is { } d ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(d, periods.Zone).DateTime) : null,
                    owner, dept, ComplianceIndex.Pct(x.Done, x.Total)));
            if (x.Trans == "outdated") list.Add(new AttentionRowDto(x.Id, code, title, "translation_outdated", null, owner, dept, null));
        }
        return list.OrderBy(r => r.Issue switch { "review_overdue" => 0, "attestation_below_70" => 1, _ => 2 }).ThenBy(r => r.Due ?? DateOnly.MaxValue).ToList();
    }
}

/// <summary>"Remind all owners": one reminder per owner of the documents that need attention in scope (M13 review / M10 attestation follow-up).</summary>
internal sealed class AttentionReminder(DashboardQueries dashboard, RptAccess access, INotifier notifier, Epms.Kernel.Audit.IAuditWriter audit,
    Epms.Kernel.Data.IUnitOfWork uow, IClock clock)
{
    public async Task<RemindResult> RemindAsync(ReportScope s, ReportPeriod p, CancellationToken ct)
    {
        if (!access.CanRemind) throw new ForbiddenException();
        var rows = await dashboard.AttentionAsync(s, p, ct);
        var byOwner = rows.Where(r => r.Owner is not null).GroupBy(r => r.Owner!.Id).ToList();
        var day = clock.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        await uow.ExecuteAsync(async c =>
        {
            foreach (var g in byOwner)
                await notifier.RaiseAsync(new NotificationRequest("report.attention_reminder", [g.Key], null,
                    new Dictionary<string, string> { ["count"] = g.Select(r => r.DocumentId).Distinct().Count().ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    $"rpt-attention:{g.Key}:{day}"), c);
            audit.Record("report.owners_reminded", "dashboard", "attention", after: new { owners = byOwner.Count, documents = rows.Select(r => r.DocumentId).Distinct().Count() });
        }, ct);
        return new RemindResult(byOwner.Count, rows.Select(r => r.DocumentId).Distinct().Count());
    }
}
