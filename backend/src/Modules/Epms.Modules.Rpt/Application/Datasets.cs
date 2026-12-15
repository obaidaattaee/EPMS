using System.Globalization;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Flags;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rpt.Application;

/// <summary>How a dataset maps to SQL over the rpt read model (or to an in-memory contract read for exceptions).</summary>
internal sealed record DatasetSql(string From, Func<ReportScope, string> Base, string? DateColumn, IReadOnlyDictionary<string, (string Sql, string Kind)> Groups,
    IReadOnlyDictionary<string, string> Measures);

/// <summary>
/// The dataset registry (IReportDataset, docs/14): attestations, documents, reviews, approvals (workflow), exceptions and AI interactions. Fields are
/// validated here (400 unknown_field); rows are always computed in the caller's reporting scope, never the report author's (RPT-03).
/// </summary>
internal sealed class DatasetRegistry(RptSql sql, ScopeResolver scopes, Periods periods, Names names, IFeatureFlags flags, IExceptionQuery exceptions,
    IDocumentTypeCatalogue types, DocGuard guard, RptDbContext db) : IReportDataset
{
    private static DatasetField G(string key, string en, string ar) => new(key, en, ar, "text", true, false);
    private static DatasetField M(string key, string en, string ar, string type = "number") => new(key, en, ar, type, false, true);

    public static readonly IReadOnlyList<DatasetDefinition> All =
    [
        new("attestations", "Attestations", "الإقرارات",
        [
            G("department", "Department", "الإدارة"), G("document", "Document", "الوثيقة"), G("month", "Month assigned", "شهر الإسناد"),
            G("status", "Status", "الحالة"), G("line_manager", "Line manager", "المدير المباشر"),
            M("assigned", "Assigned", "المُسند"), M("completed", "Completed", "المكتمل"), M("in_progress", "In progress", "قيد التنفيذ"),
            M("overdue", "Overdue", "المتأخر"), M("declined", "Declined", "المرفوض"), M("rate", "Rate %", "النسبة %", "percent"),
        ], "Manager: assignments of their direct and indirect reports. Owner: assignments on documents they own. Employee: their own. Org: all."),
        new("documents", "Documents", "الوثائق",
        [
            G("type", "Type", "النوع"), G("status", "Status", "الحالة"), G("classification", "Classification", "التصنيف"),
            G("department", "Department", "الإدارة"), G("owner", "Owner", "المالك"), G("language", "Master language", "اللغة الأساسية"),
            M("documents", "Documents", "الوثائق"), M("published", "Published", "المنشورة"), M("overdue_reviews", "Overdue reviews", "مراجعات متأخرة"),
            M("outdated_translations", "Outdated translations", "ترجمات غير محدّثة"),
        ], "Manager: documents owned by their team. Owner: documents they own. Org: all."),
        new("reviews", "Reviews", "المراجعات",
        [
            G("owner", "Owner", "المالك"), G("department", "Department", "الإدارة"), G("month", "Review month", "شهر المراجعة"), G("type", "Type", "النوع"),
            M("scheduled", "Scheduled", "المجدولة"), M("overdue", "Overdue", "المتأخرة"), M("due_90d", "Due in 90 days", "مستحقة خلال 90 يومًا"),
            M("avg_days_overdue", "Avg. days overdue", "متوسط أيام التأخير"),
        ], "Same as documents."),
        new("workflow", "Approvals", "الاعتمادات",
        [
            G("step", "Step", "الخطوة"), G("assignee", "Approver", "المعتمِد"), G("month", "Month decided", "شهر القرار"), G("decision", "Decision", "القرار"),
            G("document", "Document", "الوثيقة"),
            M("steps", "Steps", "الخطوات"), M("avg_days", "Avg. days", "متوسط الأيام"), M("within_sla_pct", "Within SLA %", "ضمن المهلة %", "percent"),
            M("returned", "Returned or rejected", "المُعادة أو المرفوضة"), M("self_approved", "Self-approved", "اعتماد ذاتي"),
        ], "Manager: steps decided by their team. Owner: steps on documents they own. Org: all."),
        new("exceptions", "Exceptions", "الاستثناءات",
        [
            G("risk", "Risk level", "مستوى الخطر"), G("status", "Status", "الحالة"), G("department", "Department", "الإدارة"), G("document", "Document", "الوثيقة"),
            G("month", "Month requested", "شهر الطلب"),
            M("exceptions", "Exceptions", "الاستثناءات"), M("avg_score", "Avg. risk score", "متوسط درجة الخطر"), M("expiring_60", "Expiring in 60 days", "تنتهي خلال 60 يومًا"),
        ], "The caller's exception register scope (exc.view: all; otherwise their own requests)."),
        new("ai_interactions", "AI interactions", "تفاعلات المساعد الذكي",
        [
            G("month", "Month", "الشهر"), G("topic", "Topic", "الموضوع"),
            M("questions", "Questions", "الأسئلة"), M("answered_pct", "Answered %", "نسبة الإجابة %", "percent"),
        ], "Org only; hidden while the AI assistant is off.", KernelFlags.AiAssistant),
    ];

    private static string Pct(string num, string den) => $"round(100.0 * ({num}) / nullif({den}, 0))";

    private static readonly Dictionary<string, DatasetSql> Sql = new()
    {
        ["attestations"] = new("rpt.fact_attestation a LEFT JOIN rpt.fact_document d ON d.document_id = a.document_id",
            s => $"a.status <> 'cancelled' AND {RptSql.Att(s)}", "a.assigned_at",
            new Dictionary<string, (string, string)>
            {
                ["department"] = ("a.department_code", "unit"), ["document"] = ("a.document_id::text", "document"),
                ["month"] = ("to_char(date_trunc('month', a.assigned_at AT TIME ZONE @tz), 'YYYY-MM')", "text"), ["status"] = ("a.status", "text"),
                ["line_manager"] = ("a.manager_id::text", "person"),
            },
            new Dictionary<string, string>
            {
                ["assigned"] = $"count(*) FILTER (WHERE a.status IN {RptSql.Current})", ["completed"] = "count(*) FILTER (WHERE a.status = 'completed')",
                ["in_progress"] = "count(*) FILTER (WHERE a.status IN ('assigned', 'in_progress') AND a.due_at >= @now)",
                ["overdue"] = "count(*) FILTER (WHERE a.status = 'overdue' OR (a.status IN ('assigned', 'in_progress') AND a.due_at < @now))",
                ["declined"] = "count(*) FILTER (WHERE a.status = 'declined')",
                ["rate"] = Pct("count(*) FILTER (WHERE a.status = 'completed')", $"count(*) FILTER (WHERE a.status IN {RptSql.Current})"),
            }),
        ["documents"] = new("rpt.fact_document d", s => RptSql.Doc(s), null,
            new Dictionary<string, (string, string)>
            {
                ["type"] = ("d.type_code", "type"), ["status"] = ("d.status", "text"), ["classification"] = ("d.classification", "text"),
                ["department"] = ("d.department_code", "unit"), ["owner"] = ("d.owner_id::text", "person"), ["language"] = ("d.master_language", "text"),
            },
            new Dictionary<string, string>
            {
                ["documents"] = "count(*)", ["published"] = "count(*) FILTER (WHERE d.status = 'published')",
                ["overdue_reviews"] = "count(*) FILTER (WHERE d.is_review_overdue)", ["outdated_translations"] = "count(*) FILTER (WHERE d.translation_status = 'outdated')",
            }),
        ["reviews"] = new("rpt.fact_document d", s => $"d.next_review_date IS NOT NULL AND d.status IN ('published', 'under_revision') AND {RptSql.Doc(s)}", null,
            new Dictionary<string, (string, string)>
            {
                ["owner"] = ("d.owner_id::text", "person"), ["department"] = ("d.department_code", "unit"),
                ["month"] = ("to_char(d.next_review_date, 'YYYY-MM')", "text"), ["type"] = ("d.type_code", "type"),
            },
            new Dictionary<string, string>
            {
                ["scheduled"] = "count(*)", ["overdue"] = "count(*) FILTER (WHERE d.is_review_overdue)",
                ["due_90d"] = "count(*) FILTER (WHERE NOT d.is_review_overdue AND d.next_review_date <= (@now AT TIME ZONE @tz)::date + 90)",
                ["avg_days_overdue"] = "coalesce(round(avg(d.days_overdue) FILTER (WHERE d.is_review_overdue), 1), 0)",
            }),
        ["workflow"] = new("rpt.fact_workflow_step w LEFT JOIN rpt.fact_document d ON d.document_id = w.document_id", s => RptSql.Step(s), "w.decided_at",
            new Dictionary<string, (string, string)>
            {
                ["step"] = ("CASE WHEN @lang = 'ar' THEN w.step_name_ar ELSE w.step_name_en END", "text"), ["assignee"] = ("w.assignee_id::text", "person"),
                ["month"] = ("to_char(date_trunc('month', w.decided_at AT TIME ZONE @tz), 'YYYY-MM')", "text"), ["decision"] = ("w.decision", "text"),
                ["document"] = ("coalesce(w.document_id::text, w.subject_kind)", "document"),
            },
            new Dictionary<string, string>
            {
                ["steps"] = "count(*)", ["avg_days"] = "round(avg(w.hours) / 24.0, 1)",
                ["within_sla_pct"] = Pct("count(*) FILTER (WHERE w.within_sla)", "count(*)"),
                ["returned"] = "count(*) FILTER (WHERE w.decision IN ('return', 'reject'))", ["self_approved"] = "count(*) FILTER (WHERE w.sod_disabled)",
            }),
    };

    public IReadOnlyList<DatasetDefinition> Definitions => All;

    public async Task<IReadOnlyList<DatasetDefinition>> AvailableAsync(CancellationToken ct)
    {
        var list = new List<DatasetDefinition>();
        foreach (var d in All) if (d.Flag is null || await flags.IsEnabledAsync(d.Flag, ct)) list.Add(d);
        return list;
    }

    /// <summary>Checks a query against the registry: 400 unknown_source / unknown_group_by / unknown_field.</summary>
    public static DatasetDefinition Validate(DatasetQuery q)
    {
        var def = All.FirstOrDefault(d => d.Key == q.Source) ?? throw new EpmsProblemException(400, "unknown_source");
        if (!def.Fields.Any(f => f.Key == q.GroupBy && f.Groupable)) throw new EpmsProblemException(400, "unknown_group_by");
        if (q.Fields.Count == 0) throw new EpmsProblemException(400, "fields_required");
        foreach (var f in q.Fields)
            if (def.Fields.All(x => x.Key != f)) throw new EpmsProblemException(400, "unknown_field");
        return def;
    }

    public async Task<DatasetResult> QueryAsync(DatasetQuery query, CancellationToken ct) =>
        await QueryAsync(query, await scopes.ResolveAsync(null, RptAccess.DatasetScopes, ct), ct);

    public async Task<DatasetResult> QueryAsync(DatasetQuery query, ReportScope s, CancellationToken ct)
    {
        var def = Validate(query);
        if (def.Flag is not null && !await flags.IsEnabledAsync(def.Flag, ct)) throw new EpmsProblemException(404, "feature_disabled");
        var measures = query.Fields.Where(f => def.Fields.First(x => x.Key == f).Measure).ToList();
        var limit = Math.Clamp(query.Limit, 1, 1000);
        var filters = query.Filters ?? new Dictionary<string, string>();
        var period = filters.TryGetValue("period", out var pk) && !string.IsNullOrEmpty(pk)
            ? periods.Resolve(pk, Date(filters, "from"), Date(filters, "to")) : null;

        List<(string Key, Dictionary<string, object?> Values)> groups;
        if (query.Source == "exceptions") groups = await ExceptionsAsync(query.GroupBy, measures, filters, period, ct);
        else if (query.Source == "ai_interactions") groups = []; // M22 feeds this dataset; empty until then.
        else
        {
            var map = Sql[query.Source];
            var (groupSql, _) = map.Groups[query.GroupBy];
            var where = new List<string> { map.Base(s) };
            var ps = new List<(string, object?)>(RptSql.Params(s, period ?? new ReportPeriod("all", DateTimeOffset.MinValue, DateTimeOffset.MaxValue), periods.Now))
                { ("tz", periods.Zone.Id), ("lang", s.Language), ("lim", limit + 1) };
            if (period is not null && map.DateColumn is not null) where.Add($"{map.DateColumn} >= @from AND {map.DateColumn} < @to");
            if (filters.TryGetValue("status", out var st) && !string.IsNullOrEmpty(st))
            {
                where.Add(query.Source == "attestations" ? "a.status = ANY(@fstatus)" : query.Source == "workflow" ? "w.decision = ANY(@fstatus)" : "d.status = ANY(@fstatus)");
                ps.Add(("fstatus", st.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            }
            if (filters.TryGetValue("department", out var dep) && !string.IsNullOrEmpty(dep))
            {
                where.Add(query.Source == "attestations" ? "a.department_code = @fdept" : "d.department_code = @fdept");
                ps.Add(("fdept", dep));
            }
            var cols = string.Join(", ", measures.Select(m => $"{map.Measures[m]} AS \"{m}\""));
            var text = $"SELECT {groupSql} AS g{(cols.Length > 0 ? ", " + cols : "")} FROM {map.From} WHERE {string.Join(" AND ", where)} GROUP BY 1 ORDER BY 1 NULLS LAST LIMIT @lim";
            groups = await sql.ListAsync(text, r =>
            {
                var values = new Dictionary<string, object?>();
                for (var i = 0; i < measures.Count; i++) values[measures[i]] = r.IsDBNull(i + 1) ? 0m : RptSql.Dec(r, i + 1);
                return (r.IsDBNull(0) ? "" : Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture) ?? "", values);
            }, ct, [.. ps]);
        }

        var truncated = groups.Count > limit;
        var kind = query.Source is "exceptions" or "ai_interactions" ? KindOf(query.GroupBy) : Sql[query.Source].Groups[query.GroupBy].Kind;
        var typeNames = kind == "type" ? (await types.ListAsync(true, ct)).ToDictionary(t => t.Code, t => s.Language == "ar" ? t.NameAr : t.NameEn) : [];
        var docs = kind == "document"
            ? await db.Documents.AsNoTracking().Where(d => groups.Select(g => g.Key).Contains(d.DocumentId.ToString()))
                .ToDictionaryAsync(d => d.DocumentId.ToString(), d => (d.DocumentId, d.Code, d.Classification), ct)
            : [];
        if (kind == "person") await names.PreloadAsync(groups.Select(g => Guid.TryParse(g.Key, out var id) ? id : Guid.Empty).Where(i => i != Guid.Empty), ct);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var (key, values) in groups.Take(limit))
        {
            var label = kind switch
            {
                "unit" => await names.UnitAsync(key, s.Language, ct),
                "person" => Guid.TryParse(key, out var id) ? (await names.PersonAsync(id, s.Language, ct))?.Name ?? "—" : "—",
                "type" => typeNames.GetValueOrDefault(key, key),
                // Codes of Confidential / Restricted documents only for people who may see them (SDC-05).
                "document" => docs.TryGetValue(key, out var doc)
                    ? await guard.CanSeeAsync(s.UserId, doc.DocumentId, doc.Classification, ct) ? doc.Code : DocGuard.Redacted(s.Language)
                    : Guid.TryParse(key, out _) ? DocGuard.Redacted(s.Language) : key,
                _ => key,
            };
            var row = new Dictionary<string, object?> { ["key"] = key, [query.GroupBy] = label };
            foreach (var f in query.Fields.Where(f => f != query.GroupBy))
                row[f] = values.GetValueOrDefault(f) ?? (def.Fields.First(x => x.Key == f).Measure ? 0m : null);
            rows.Add(row);
        }
        return new DatasetResult(query.Source, query.GroupBy, [query.GroupBy, .. query.Fields.Where(f => f != query.GroupBy)], rows, truncated);
    }

    private static string KindOf(string group) => group switch { "department" => "unit", _ => "text" };

    private static DateOnly? Date(IReadOnlyDictionary<string, string> f, string k) =>
        f.TryGetValue(k, out var v) && DateOnly.TryParse(v, CultureInfo.InvariantCulture, out var d) ? d : null;

    private async Task<List<(string, Dictionary<string, object?>)>> ExceptionsAsync(string groupBy, IReadOnlyList<string> measures,
        IReadOnlyDictionary<string, string> filters, ReportPeriod? period, CancellationToken ct)
    {
        var list = await exceptions.ListAsync(new ExceptionFilter(Status: filters.GetValueOrDefault("status"), Department: filters.GetValueOrDefault("department")), ct);
        if (period is not null) list = list.Where(e => e.CreatedAt >= period.From && e.CreatedAt < period.To).ToList();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(periods.Now, periods.Zone).DateTime);
        string Key(ExceptionSummary e) => groupBy switch
        {
            "risk" => e.RiskLevel, "status" => e.Status, "department" => e.Department ?? "", "document" => e.DocumentCode,
            _ => TimeZoneInfo.ConvertTime(e.CreatedAt, periods.Zone).ToString("yyyy-MM", CultureInfo.InvariantCulture),
        };
        return list.GroupBy(Key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var v = new Dictionary<string, object?>();
            foreach (var m in measures)
                v[m] = m switch
                {
                    "exceptions" => (decimal)g.Count(),
                    "avg_score" => Math.Round((decimal)g.Average(e => e.RiskScore), 1),
                    _ => (decimal)g.Count(e => e.Status == "approved" && e.ExpiryDate >= today && e.ExpiryDate.DayNumber - today.DayNumber <= 60),
                };
            return (g.Key, v);
        }).ToList();
    }
}

public sealed record ScheduleSummaryDto(Guid Id, string Cadence, int? Weekday, int? DayOfMonth, string At, string Format, bool Active, int Recipients,
    DateTimeOffset NextRunAt, DateTimeOffset? LastRunAt, string? LastStatus);
public sealed record SavedReportDto(Guid Id, string Name, string? NameEn, string? NameAr, string Source, string GroupBy, IReadOnlyList<string> Fields,
    IReadOnlyDictionary<string, string> Filters, string Chart, string Tone, PersonRef? Owner, IReadOnlyList<string> SharedWith, ScheduleSummaryDto? Schedule,
    DateTimeOffset? LastRunAt, bool CanEdit);
public sealed record SavedReportRequest(string? NameEn, string? NameAr, string Source, string GroupBy, IReadOnlyList<string> Fields,
    Dictionary<string, string>? Filters, string Chart, IReadOnlyList<string>? SharedWith, string? Tone);

/// <summary>Saved custom reports (RPT-04). Viewing needs rpt.view (all); creating, editing and deleting need rpt.build (or being the owner, for delete).</summary>
internal sealed class SavedReports(RptDbContext db, RptAccess access, Names names, DatasetRegistry registry, ScopeResolver scopes, IAuditWriter audit,
    IUnitOfWork uow, IClock clock)
{
    public static readonly string[] Charts = ["bar", "line", "doughnut", "table"];

    public async Task<IReadOnlyList<SavedReportDto>> ListAsync(CancellationToken ct)
    {
        access.RequireAnalytics();
        var available = (await registry.AvailableAsync(ct)).Select(d => d.Key).ToHashSet();
        var reports = await db.Reports.AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(ct);
        var schedules = await db.Schedules.AsNoTracking().Where(x => x.ReportId != null).ToListAsync(ct);
        await names.PreloadAsync(reports.Select(r => r.OwnerId), ct);
        var list = new List<SavedReportDto>();
        foreach (var r in reports.Where(r => available.Contains(r.Source)))
            list.Add(await DtoAsync(r, schedules.FirstOrDefault(x => x.ReportId == r.Id), ct));
        return list;
    }

    public async Task<SavedReportDto> GetAsync(Guid id, CancellationToken ct)
    {
        access.RequireAnalytics();
        var r = await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("report_not_found");
        return await DtoAsync(r, await db.Schedules.AsNoTracking().FirstOrDefaultAsync(x => x.ReportId == id, ct), ct);
    }

    private async Task<SavedReportDto> DtoAsync(SavedReport r, ReportSchedule? s, CancellationToken ct) =>
        new(r.Id, r.Name(access.Language), r.NameEn, r.NameAr, r.Source, r.GroupBy, r.Fields, Filters(r.Filters), r.Chart, r.Tone,
            await names.PersonAsync(r.OwnerId, access.Language, ct), r.SharedWith, s is null ? null : Schedules.Summary(s), r.LastRunAt,
            access.CanBuild || r.OwnerId == access.Me);

    public static Dictionary<string, string> Filters(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonSerializerOptions.Web) ?? [];

    private static void Check(SavedReportRequest b)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(b.NameEn) && string.IsNullOrWhiteSpace(b.NameAr)) errors["nameEn"] = ["name_required"];
        if ((b.NameEn?.Length ?? 0) > 200 || (b.NameAr?.Length ?? 0) > 200) errors["nameEn"] = ["too_long"];
        if (!Charts.Contains(b.Chart)) errors["chart"] = ["chart_invalid"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        DatasetRegistry.Validate(new DatasetQuery(b.Source, b.GroupBy, b.Fields));
    }

    public async Task<SavedReportDto> CreateAsync(SavedReportRequest b, CancellationToken ct)
    {
        if (!access.CanBuild) throw new ForbiddenException();
        Check(b);
        var now = clock.UtcNow;
        var r = new SavedReport
        {
            Id = Guid.CreateVersion7(), NameEn = Trim(b.NameEn), NameAr = Trim(b.NameAr), Source = b.Source, GroupBy = b.GroupBy, Fields = [.. b.Fields.Distinct()],
            Filters = JsonSerializer.Serialize(b.Filters ?? [], JsonSerializerOptions.Web), Chart = b.Chart, Tone = b.Tone ?? "t-navy", OwnerId = access.Me,
            SharedWith = [.. b.SharedWith ?? []], CreatedAt = now, UpdatedAt = now,
        };
        await uow.ExecuteAsync(async c =>
        {
            if (await db.Reports.AnyAsync(x => (x.NameEn ?? x.NameAr)!.ToLower() == (r.NameEn ?? r.NameAr)!.ToLower(), c)) throw new ConflictException("report_name_taken");
            db.Reports.Add(r);
            audit.Record("report.created", "saved_report", r.Id.ToString(), after: new { r.Source, r.GroupBy, r.Fields, r.Chart });
        }, ct);
        return await GetAsync(r.Id, ct);
    }

    public async Task<SavedReportDto> UpdateAsync(Guid id, SavedReportRequest b, CancellationToken ct)
    {
        if (!access.CanBuild) throw new ForbiddenException();
        Check(b);
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Reports.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("report_not_found");
            (r.NameEn, r.NameAr, r.Source, r.GroupBy, r.Fields, r.Chart) = (Trim(b.NameEn), Trim(b.NameAr), b.Source, b.GroupBy, [.. b.Fields.Distinct()], b.Chart);
            (r.Filters, r.SharedWith, r.Tone, r.UpdatedAt) = (JsonSerializer.Serialize(b.Filters ?? [], JsonSerializerOptions.Web), [.. b.SharedWith ?? []], b.Tone ?? r.Tone, clock.UtcNow);
            audit.Record("report.updated", "saved_report", id.ToString(), after: new { r.Source, r.GroupBy, r.Fields, r.Chart });
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) => await uow.ExecuteAsync(async c =>
    {
        var r = await db.Reports.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("report_not_found");
        if (!access.CanBuild && r.OwnerId != access.Me) throw new ForbiddenException();
        db.Reports.Remove(r);
        audit.Record("report.deleted", "saved_report", id.ToString(), before: new { r.NameEn, r.Source });
    }, ct);

    /// <summary>Runs a saved report in the viewer's scope (never the author's).</summary>
    public async Task<DatasetResult> RunAsync(Guid id, ReportScope scope, CancellationToken ct)
    {
        var r = await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("report_not_found");
        var result = await registry.QueryAsync(new DatasetQuery(r.Source, r.GroupBy, r.Fields, Filters(r.Filters)), scope, ct);
        await uow.ExecuteAsync(async c => { await db.Reports.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastRunAt, clock.UtcNow), c); }, ct);
        return result;
    }

    public async Task<DatasetResult> PreviewAsync(SavedReportRequest b, CancellationToken ct)
    {
        if (!access.CanBuild) throw new ForbiddenException();
        var q = new DatasetQuery(b.Source, b.GroupBy, b.Fields, b.Filters);
        DatasetRegistry.Validate(q);
        return await registry.QueryAsync(q, await scopes.ResolveAsync(null, RptAccess.DatasetScopes, ct), ct);
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>IReportQuery (docs/14) for M12 and M10: personal and team attestation numbers from the read model.</summary>
internal sealed class ReportQuery(RptSql sql, IUserDirectory users, IClock clock) : IReportQuery
{
    public async Task<MyAttestationRate> MyAttestationRateAsync(Guid userId, CancellationToken ct)
    {
        var r = await sql.OneAsync($"""
            SELECT count(*) FILTER (WHERE a.status = 'completed'), count(*) FILTER (WHERE a.status IN ('assigned', 'in_progress') AND a.due_at >= @now),
                   count(*) FILTER (WHERE a.status = 'overdue' OR (a.status IN ('assigned', 'in_progress') AND a.due_at < @now))
            FROM rpt.fact_attestation a WHERE a.user_id = @u AND a.status IN {RptSql.Current}
            """, x => (RptSql.Int(x, 0), RptSql.Int(x, 1), RptSql.Int(x, 2)), ct, ("u", userId), ("now", clock.UtcNow));
        return new MyAttestationRate(r.Item1, r.Item2, r.Item3, ComplianceIndex.Pct(r.Item1, r.Item1 + r.Item2 + r.Item3));
    }

    public async Task<IReadOnlyList<TeamMemberStatus>> TeamStatusAsync(Guid managerId, CancellationToken ct)
    {
        var team = (await users.ReportsOfAsync(managerId, ct)).ToArray();
        var rows = await sql.ListAsync($"""
            SELECT a.user_id, count(*) FILTER (WHERE a.status = 'completed'), count(*) FILTER (WHERE a.status IN ('assigned', 'in_progress') AND a.due_at >= @now),
                   count(*) FILTER (WHERE a.status = 'overdue' OR (a.status IN ('assigned', 'in_progress') AND a.due_at < @now))
            FROM rpt.fact_attestation a WHERE a.user_id = ANY(@team) AND a.status IN {RptSql.Current} GROUP BY 1
            """, x => new TeamMemberStatus(x.GetGuid(0), RptSql.Int(x, 1), RptSql.Int(x, 2), RptSql.Int(x, 3),
                ComplianceIndex.Pct(RptSql.Int(x, 1), RptSql.Int(x, 1) + RptSql.Int(x, 2) + RptSql.Int(x, 3))), ct, ("team", team), ("now", clock.UtcNow));
        return rows;
    }
}
