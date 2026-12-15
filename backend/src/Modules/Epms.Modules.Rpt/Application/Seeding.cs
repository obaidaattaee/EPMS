using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Rpt.Application;

/// <summary>
/// rpt.daily-snapshot (00:30 tenant time): stores this month's org-level values (index components, KPIs, department attestation) in
/// rpt.metric_month, so trends keep a real history. Imported months are never overwritten.
/// </summary>
internal sealed class SnapshotService(RptDbContext db, DashboardQueries dash, RptSql sql, Periods periods, IUnitOfWork uow)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var org = new ReportScope(ReportScopes.Org, Guid.Empty, [], "en");
        var month = periods.Months(1)[0];
        var p = new ReportPeriod("30d", periods.Now.AddDays(-30), periods.Now);
        var a = await dash.AttestationCountsAsync(org, p, ct);
        var r = await dash.ReviewCountsAsync(org, p, ct);
        var c = await dash.CoverageCountsAsync(ct);
        var w = await dash.SlaCountsAsync(org, p, ct);
        var values = new Dictionary<(string, string), decimal>
        {
            [("attestation", "")] = ComplianceIndex.Pct(a.Completed, a.Completed + a.Open + a.Overdue),
            [("reviews_on_time", "")] = ComplianceIndex.Pct(r.OnTime, r.Total),
            [("coverage", "")] = ComplianceIndex.Pct(c.Mapped, c.Controls),
            [("sla", "")] = w.Total == 0 ? 100 : ComplianceIndex.Pct(w.Within, w.Total),
            [("overdue_reviews", "")] = await sql.OneAsync("SELECT count(*) FROM rpt.fact_document d WHERE d.is_review_overdue AND d.status IN ('published', 'under_revision')", x => RptSql.Int(x, 0), ct),
            [("published_total", "")] = await sql.OneAsync("SELECT count(*) FROM rpt.fact_document d WHERE d.status IN ('published', 'under_revision')", x => RptSql.Int(x, 0), ct),
            [("mau", "")] = await sql.OneAsync("SELECT count(DISTINCT s.user_id) FROM rpt.fact_session s WHERE s.at >= @since", x => RptSql.Int(x, 0), ct, ("since", periods.Now.AddDays(-30))),
        };
        // No approval activity this month: no snapshot rather than a misleading 0 days (FS-M17-4).
        if (await dash.AvgDaysToApproveAsync(org, new ReportPeriod("m", periods.StartOf(month), periods.Now), ct) is { } days) values[("approval_days", "")] = days;
        foreach (var d in await sql.ListAsync($"""
            SELECT a.department_code, count(*) FILTER (WHERE a.status = 'completed'), count(*) FROM rpt.fact_attestation a
            WHERE a.status IN {RptSql.Current} AND a.assigned_at >= @start GROUP BY 1
            """, x => (x.GetString(0), RptSql.Int(x, 1), RptSql.Int(x, 2)), ct, ("start", periods.StartOf(month))))
            if (d.Item1.Length > 0 && d.Item3 > 0) values[("att_dept", d.Item1)] = ComplianceIndex.Pct(d.Item2, d.Item3);
        await uow.ExecuteAsync(async ct2 =>
        {
            var have = await db.Metrics.Where(m => m.Month == month).ToListAsync(ct2);
            foreach (var ((metric, key), value) in values)
            {
                var row = have.FirstOrDefault(m => m.Metric == metric && m.Key == key);
                if (row is null) db.Metrics.Add(new MetricMonth { Metric = metric, Key = key, Month = month, Value = value, Source = "snapshot" });
                else if (row.Source != "import") { row.Value = value; row.Source = "snapshot"; }
            }
        }, ct);
        return values.Count;
    }
}

internal sealed class SnapshotJob(SnapshotService s) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => s.RunAsync(ct);
}

/// <summary>
/// Seed (M17 §11): projections back-filled from the module seeds, 11 months of synthetic history so the charts match the mockup
/// (<c>mock.js</c> trends and department attestation), portal activity, the default weights and the mockup's saved reports and schedules.
/// Idempotent: each part only runs when its table is still empty.
/// </summary>
internal static class RptSeeder
{
    private static readonly Dictionary<string, decimal[]> Trends = new()
    {
        ["attestation"] = [71, 73, 72, 75, 78, 77, 80, 82, 81, 84, 85, 86],
        ["coverage"] = [58, 60, 61, 63, 64, 66, 68, 70, 71, 72, 74, 75],
        ["approval_days"] = [9.2m, 8.8m, 8.1m, 7.9m, 7.4m, 7.0m, 6.8m, 6.1m, 5.9m, 5.6m, 5.2m, 4.8m],
        ["ai_questions"] = [120, 180, 260, 310, 420, 470, 520, 610, 680, 760, 820, 905],
        ["ai_answered"] = [82, 84, 85, 86, 87, 88, 88, 89, 90, 91, 91, 92],
        ["published"] = [3, 4, 2, 5, 3, 6, 2, 4, 3, 5, 4, 2],
        ["retired"] = [1, 0, 1, 0, 2, 0, 1, 0, 0, 1, 0, 1],
        ["acks"] = [2100, 2400, 2250, 2600, 2900, 2800, 3100, 3300, 3200, 3600, 3900, 4182],
        ["published_total"] = [18, 19, 19, 20, 21, 21, 22, 22, 23, 23, 24, 24],
        ["overdue_reviews"] = [4, 3, 3, 2, 3, 2, 2, 1, 2, 1, 2, 3],
        ["sla"] = [86, 87, 88, 88, 89, 90, 91, 91, 92, 93, 93, 94],
        ["reviews_on_time"] = [78, 79, 80, 80, 81, 82, 83, 84, 84, 85, 86, 86],
        ["approved"] = [5, 6, 4, 7, 6, 8, 5, 7, 6, 8, 7, 6],
        ["mau"] = [310, 335, 352, 360, 371, 380, 395, 402, 410, 418, 425, 432],
    };

    /// <summary>mock.js deptAttest: completed / (completed + in progress + overdue) per unit.</summary>
    private static readonly Dictionary<string, (int Done, int Prog, int Over)> Departments = new()
    {
        ["FIN"] = (168, 9, 9), ["HR"] = (90, 3, 1), ["IT"] = (205, 18, 15), ["LEG"] = (37, 1, 0), ["CMP"] = (27, 0, 0), ["OPS"] = (520, 96, 96),
        ["PRC"] = (51, 7, 6), ["SAL"] = (302, 61, 55), ["MKT"] = (70, 9, 7),
    };

    public static async Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct)
    {
        await using var scope = await services.GetRequiredService<ITenantScopeFactory>().CreateAsync(tenant.Id, "seed", ct);
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<RptDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var periods = sp.GetRequiredService<Periods>();

        await uow.ExecuteAsync(c => sp.GetRequiredService<Projector>().CatchUpAsync(c), ct);

        await uow.ExecuteAsync(async c =>
        {
            if (!await db.Weights.AnyAsync(c))
                db.Weights.Add(new IndexWeightsRow { Attestation = 40, Reviews = 25, Coverage = 25, Sla = 10, UpdatedAt = periods.Now });

            if (!await db.Metrics.AnyAsync(c))
            {
                var months = periods.Months();
                // The current month stays live; the 11 months before it come from the mockup series.
                for (var i = 0; i < months.Count - 1; i++)
                {
                    foreach (var (metric, series) in Trends)
                        db.Metrics.Add(new MetricMonth { Metric = metric, Month = months[i], Value = series[i], Source = "seed" });
                    foreach (var (unit, (done, prog, over)) in Departments)
                    {
                        var rate = done * 100m / (done + prog + over);
                        var value = Math.Clamp(Math.Round(rate - (Trends["attestation"][^1] - Trends["attestation"][i])), 30, 100);
                        db.Metrics.Add(new MetricMonth { Metric = "att_dept", Key = unit, Month = months[i], Value = value, Source = "seed" });
                    }
                }
            }
        }, ct);

        await SeedActivityAsync(sp, periods, ct);
        await SeedFeedAsync(sp, ct);
        await SeedReportsAsync(sp, tenant, ct);
    }

    private static Guid Stable(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>90 days of portal activity (weekday × hour) and sign-ins for ~70% of people, deterministic per tenant.</summary>
    private static async Task SeedActivityAsync(IServiceProvider sp, Periods periods, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RptDbContext>();
        if (await db.ActivityHours.AnyAsync(ct)) return;
        var people = await sp.GetRequiredService<IUserDirectory>().PeopleAsync(null, ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(periods.Now, periods.Zone).DateTime);
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
        {
            for (var d = 0; d < 90; d++)
            {
                var day = today.AddDays(-d);
                var workday = day.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday);
                for (short h = 0; h < 24; h++)
                {
                    var busy = h is >= 8 and <= 16 ? (workday ? 18 : 3) : h is >= 6 and <= 21 ? (workday ? 5 : 2) : 0;
                    if (busy == 0) continue;
                    var wobble = (day.DayNumber * 7 + h * 13) % 5;
                    db.ActivityHours.Add(new ActivityHour { Day = day, Hour = h, Sessions = busy + wobble, MobileSessions = (busy + wobble) / 4, Searches = (busy + wobble) * 2 });
                }
            }
            var i = 0;
            foreach (var p in people)
            {
                if (i++ % 10 >= 7) continue;
                var at = periods.Now.AddDays(-(i % 28)).AddHours(-(i % 9));
                db.Sessions.Add(new FactSession { SessionId = Stable($"rpt-session:{p.Id}"), UserId = p.Id, At = at, Mobile = i % 4 == 0 });
            }
            await Task.CompletedTask;
        }, ct);
    }

    /// <summary>Live-activity rows from the seeded facts (recent acknowledgments and approval decisions), keyed by the source row.</summary>
    private static async Task SeedFeedAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RptDbContext>();
        if (await db.Feed.AnyAsync(ct)) return;
        var docs = await db.Documents.AsNoTracking().ToDictionaryAsync(d => d.DocumentId, ct);
        var acks = await db.Attestations.AsNoTracking().Where(a => a.Status == "completed" && a.CompletedAt != null).OrderByDescending(a => a.CompletedAt).Take(8).ToListAsync(ct);
        var steps = await db.Steps.AsNoTracking().Where(s => s.DocumentId != null).OrderByDescending(s => s.DecidedAt).Take(6).ToListAsync(ct);
        var published = docs.Values.Where(d => d.PublishedAt != null).OrderByDescending(d => d.PublishedAt).Take(4).ToList();
        ActivityItem Item(Guid id, DateTimeOffset at, Guid? actor, string verb, string icon, string tone, FactDocument? d) => new()
        {
            Id = id, At = at, ActorId = actor, VerbKey = verb, Icon = icon, Tone = tone, ObjectType = "document", ObjectId = d?.DocumentId.ToString() ?? "",
            ObjectLabelEn = d?.TitleEn ?? d?.Code, ObjectLabelAr = d?.TitleAr ?? d?.TitleEn ?? d?.Code, ScopeDepartmentCode = d?.DepartmentCode, ScopeOwnerId = d?.OwnerId,
            Classification = d?.Classification ?? "internal", DocumentId = d?.DocumentId,
        };
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
        {
            foreach (var a in acks)
                db.Feed.Add(Item(FeedIds.Attestation(a.AttestationId), a.CompletedAt!.Value, a.UserId, "acknowledged", "check-circle-2", "t-green", docs.GetValueOrDefault(a.DocumentId)));
            foreach (var s in steps)
                db.Feed.Add(Item(FeedIds.Step(s.TaskId), s.DecidedAt, s.AssigneeId, "decided." + s.Decision, "stamp", s.Decision == "approve" ? "t-green" : "t-amber",
                    docs.GetValueOrDefault(s.DocumentId!.Value)));
            foreach (var d in published)
                db.Feed.Add(Item(Stable($"feed:pub:{d.DocumentId}"), d.PublishedAt!.Value, null, "published", "send", "t-green", d));
            await Task.CompletedTask;
        }, ct);
    }

    private static async Task SeedReportsAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RptDbContext>();
        if (await db.Reports.AnyAsync(ct)) return;
        var users = sp.GetRequiredService<IUserDirectory>();
        async Task<Guid?> ByEmail(string email) => (await users.FindAsync(email, 3, ct)).FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase))?.Id;
        var compliance = await ByEmail("omar.alzahrani@nour.example");
        var admin = await ByEmail("reem.aldosari@nour.example");
        if (compliance is null || admin is null) return; // only the demo tenant has the mockup's people
        var managers = (await sp.GetRequiredService<IOrgDirectory>().GroupsAsync(ct)).FirstOrDefault(g => g.NameEn == "People managers")?.Id;
        var periods = sp.GetRequiredService<Periods>();
        var now = periods.Now;
        SavedReport R(string key, string en, string ar, string source, string group, string[] fields, string chart, string tone, Guid owner) => new()
        {
            Id = Stable($"rpt:{tenant.Id}:{key}"), NameEn = en, NameAr = ar, Source = source, GroupBy = group, Fields = fields, Chart = chart, Tone = tone, OwnerId = owner,
            Filters = "{}", SharedWith = [], CreatedAt = now, UpdatedAt = now,
        };
        var board = R("board", "Board compliance pack — monthly", "حزمة الامتثال لمجلس الإدارة — شهرية", "attestations", "department",
            ["assigned", "completed", "overdue", "rate"], "bar", "t-navy", compliance.Value);
        var overdue = R("overdue", "Overdue attestations by manager", "الإقرارات المتأخرة حسب المدير", "attestations", "line_manager",
            ["assigned", "overdue", "rate"], "bar", "t-red", admin.Value);
        var expiring = R("expiring", "Exceptions expiring next 60 days", "الاستثناءات التي تنتهي خلال 60 يومًا", "exceptions", "document",
            ["exceptions", "expiring_60"], "table", "t-amber", compliance.Value);
        var noReview = R("noreview", "Documents without owner review", "وثائق دون مراجعة المالك", "reviews", "owner",
            ["scheduled", "overdue", "avg_days_overdue"], "table", "t-violet", admin.Value);
        var ai = R("ai", "AI questions by topic", "أسئلة المساعد حسب الموضوع", "ai_interactions", "topic", ["questions", "answered_pct"], "bar", "t-sky", compliance.Value);
        var tz = periods.Zone;
        var at = new TimeOnly(8, 0);
        ReportSchedule S(SavedReport r, string cadence, short? weekday, short? day, string format, Guid[] people, Guid[] groups) => new()
        {
            Id = Stable($"rpt-schedule:{r.Id}"), ReportId = r.Id, Cadence = cadence, Weekday = weekday, DayOfMonth = day, AtTime = at, Timezone = tz.Id, Format = format,
            RecipientUsers = people, RecipientGroups = groups, Active = true, CreatedBy = r.OwnerId, CreatedAt = now,
            NextRunAt = Cadence.NextRun(cadence, weekday, day, at, tz, now),
        };
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
        {
            db.Reports.AddRange(board, overdue, expiring, noReview, ai);
            db.Schedules.Add(S(board, Cadence.Monthly, null, 1, "pdf", [compliance.Value, admin.Value], []));
            db.Schedules.Add(S(overdue, Cadence.Weekly, 0, null, "xlsx", managers is null ? [admin.Value] : [], managers is { } m ? [m] : []));
            db.Schedules.Add(S(expiring, Cadence.Weekly, 0, null, "csv", [compliance.Value], []));
            await Task.CompletedTask;
        }, ct);
    }
}

/// <summary>
/// Monthly KPI history (SDC-24, <c>rpt.history</c>): legacy dashboards' monthly values so trends start with real history. Upsert by metric, key
/// and month; imported rows are never overwritten by snapshots.
/// </summary>
internal sealed class HistoryImporter(RptDbContext db, IAuditWriter audit, IUnitOfWork uow) : IImporter
{
    public static readonly string[] Metrics = ["attestation", "coverage", "approval_days", "sla", "reviews_on_time", "published", "retired", "acks",
        "published_total", "overdue_reviews", "approved", "mau", "ai_questions", "ai_answered", "att_dept"];

    public string Key => "rpt.history";
    public string LabelEn => "Reporting history (monthly KPIs)";
    public string LabelAr => "سجل التقارير (مؤشرات شهرية)";
    public string Permission => RptPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("metric", "Metric", "المؤشر", true, ImportFieldType.Text, "attestation", 40),
        new ImportField("key", "Key (department code for att_dept)", "المفتاح (رمز الإدارة لـ att_dept)", false, ImportFieldType.Text, "FIN", 40),
        new ImportField("month", "Month (yyyy-MM)", "الشهر (yyyy-MM)", true, ImportFieldType.Text, "2026-03", 7),
        new ImportField("value", "Value", "القيمة", true, ImportFieldType.Decimal, "84.5"),
    ]);

    private static DateOnly? Month(ImportRow row) =>
        DateOnly.TryParseExact((row.Get("month") ?? "") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m : null;

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (!Metrics.Contains(row.Get("metric"))) errors.Add(new RowError("metric", "metric_unknown", "Use one of the listed metrics.", "استخدم أحد المؤشرات المدرجة."));
        if (Month(row) is null) errors.Add(new RowError("month", "month_invalid", "Write the month as yyyy-MM.", "اكتب الشهر بالصيغة yyyy-MM."));
        if (row.Get("metric") == "att_dept" && string.IsNullOrWhiteSpace(row.Get("key")))
            errors.Add(new RowError("key", "key_required", "Give the department code.", "أدخل رمز الإدارة."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("metric")}|{row.Get("key") ?? ""}|{row.Get("month")}";

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var have = await db.Metrics.AsNoTracking().ToListAsync(ct);
        return rows.ToDictionary(NaturalKey, r =>
        {
            var m = Month(r);
            var row = have.FirstOrDefault(x => x.Metric == r.Get("metric") && x.Key == (r.Get("key") ?? "") && x.Month == m);
            var value = decimal.TryParse(r.Get("value"), CultureInfo.InvariantCulture, out var v) ? v : 0;
            return row is null ? RowOutcome.Create : row.Value == value ? RowOutcome.Unchanged : RowOutcome.Update;
        });
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var m = Month(r)!.Value;
            var metric = r.Get("metric")!;
            var key = r.Get("key") ?? "";
            var value = decimal.Parse(r.Get("value")!, CultureInfo.InvariantCulture);
            var row = await db.Metrics.FirstOrDefaultAsync(x => x.Metric == metric && x.Key == key && x.Month == m, c);
            if (row is null) { db.Metrics.Add(new MetricMonth { Metric = metric, Key = key, Month = m, Value = value, Source = "import" }); created++; }
            else if (row.Value == value && row.Source == "import") unchanged++;
            else { row.Value = value; row.Source = "import"; updated++; }
        }
        await db.SaveChangesAsync(c);
        audit.Record("report.history.imported", "report_history", "rpt.history", after: new { created, updated });
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}

public sealed record WeightsDto(int Attestation, int Reviews, int Coverage, int Sla);

/// <summary>Compliance-index weights (config.documents). They must total 100: 400 weights_must_total_100.</summary>
internal sealed class WeightsService(RptDbContext db, RptAccess access, WeightsReader reader, IAuditWriter audit, IUnitOfWork uow, IClock clock)
{
    public async Task<WeightsDto> GetAsync(CancellationToken ct)
    {
        if (!access.CanDashboard && !access.CanConfigureWeights) throw new ForbiddenException();
        var w = await reader.GetAsync(ct);
        return new WeightsDto(w.Attestation, w.Reviews, w.Coverage, w.Sla);
    }

    public async Task<WeightsDto> PutAsync(WeightsDto b, CancellationToken ct)
    {
        if (!access.CanConfigureWeights) throw new ForbiddenException();
        var w = new IndexWeights(b.Attestation, b.Reviews, b.Coverage, b.Sla);
        if (!w.IsValid) throw new EpmsProblemException(400, "weights_must_total_100");
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Weights.FirstOrDefaultAsync(c);
            var before = row is null ? null : new { row.Attestation, row.Reviews, row.Coverage, row.Sla };
            if (row is null) { row = new IndexWeightsRow(); db.Weights.Add(row); }
            (row.Attestation, row.Reviews, row.Coverage, row.Sla, row.UpdatedAt, row.UpdatedBy) =
                ((short)w.Attestation, (short)w.Reviews, (short)w.Coverage, (short)w.Sla, clock.UtcNow, access.Me);
            audit.Record("report.weights.changed", "index_weights", "tenant", before, new { w.Attestation, w.Reviews, w.Coverage, w.Sla });
        }, ct);
        return b;
    }
}
