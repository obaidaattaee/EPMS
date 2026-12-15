using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Rpt.Application;

/// <summary>
/// IExportRenderer (shared with M18): PDF through Gotenberg from print-styled HTML with the tenant branding and the embedded Figtree/Almarai fonts
/// (Chromium shapes Arabic), XLSX with one sheet per table plus a "Filters" sheet (ClosedXML), CSV with a BOM and one block per table.
/// </summary>
internal sealed class ExportRenderer(IPdfRenderer pdf, IBranding branding, IFileService files, ITenantContext tenant, IClock clock) : IExportRenderer
{
    public async Task<(byte[] Content, string ContentType, string Extension)> RenderAsync(ExportDocument doc, string format, CancellationToken ct) => format switch
    {
        "csv" => (Csv(doc), "text/csv; charset=utf-8", "csv"),
        "xlsx" => (Xlsx(doc), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx"),
        "pdf" => (await PdfAsync(doc, ct), "application/pdf", "pdf"),
        _ => throw new EpmsProblemException(400, "format_invalid"),
    };

    public static string Cell(object? v) => v switch
    {
        null => "",
        DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "✓" : "",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    /// <summary>Text cells are neutralised against formula injection; numbers, dates and booleans are formatted, never prefixed.</summary>
    private static string CsvCell(object? v) => v is string str ? Epms.Kernel.Imports.CellSafety.Csv(str) : Plain(Cell(v));

    private static string Plain(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : s;

    public static byte[] Csv(ExportDocument doc)
    {
        var sb = new StringBuilder();
        var single = doc.Tables.Count == 1;
        foreach (var t in doc.Tables)
        {
            if (!single) sb.Append(Epms.Kernel.Imports.CellSafety.Csv(t.Title)).Append("\r\n");
            sb.Append(string.Join(',', t.Columns.Select(Epms.Kernel.Imports.CellSafety.Csv))).Append("\r\n");
            foreach (var r in t.Rows) sb.Append(string.Join(',', r.Select(CsvCell))).Append("\r\n");
            if (!single) sb.Append("\r\n");
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    public static byte[] Xlsx(ExportDocument doc)
    {
        using var wb = new XLWorkbook();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string SheetName(string title)
        {
            var clean = new string(title.Where(c => !"[]:*?/\\".Contains(c)).ToArray()).Trim();
            if (clean.Length == 0) clean = "Sheet";
            if (clean.Length > 28) clean = clean[..28];
            var name = clean;
            for (var i = 2; !used.Add(name); i++) name = $"{clean} {i}";
            return name;
        }
        var rtl = doc.Language == "ar";
        foreach (var t in doc.Tables)
        {
            var ws = wb.Worksheets.Add(SheetName(t.Title));
            ws.RightToLeft = rtl;
            for (var c = 0; c < t.Columns.Count; c++) ws.Cell(1, c + 1).Value = Epms.Kernel.Imports.CellSafety.Neutralize(t.Columns[c]);
            ws.Row(1).Style.Font.Bold = true;
            for (var r = 0; r < t.Rows.Count; r++)
                for (var c = 0; c < t.Rows[r].Count; c++) ws.Cell(r + 2, c + 1).Value = Value(t.Rows[r][c]);
            ws.Columns().AdjustToContents(1, Math.Min(t.Rows.Count + 1, 200));
        }
        var f = wb.Worksheets.Add(SheetName(doc.Language == "ar" ? "عوامل التصفية" : "Filters"));
        f.RightToLeft = rtl;
        for (var i = 0; i < doc.Filters.Count; i++) { f.Cell(i + 1, 1).Value = Epms.Kernel.Imports.CellSafety.Neutralize(doc.Filters[i].Label); f.Cell(i + 1, 2).Value = Epms.Kernel.Imports.CellSafety.Neutralize(doc.Filters[i].Value); }
        f.Column(1).Style.Font.Bold = true;
        f.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static XLCellValue Value(object? v) => v switch
    {
        null => Blank.Value,
        string s => Epms.Kernel.Imports.CellSafety.Neutralize(s),
        bool b => b,
        int i => i,
        long l => l,
        decimal d => (double)d,
        double d => d,
        DateTimeOffset d => d.UtcDateTime,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        _ => Epms.Kernel.Imports.CellSafety.Neutralize(Cell(v)),
    };

    public const string DefaultColor = "#00684A";

    /// <summary>The brand colour goes into CSS that Gotenberg renders: only a plain #RRGGBB passes, anything else falls back (no CSS/HTML injection).</summary>
    public static string SafeColor(string? c) =>
        c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit) ? c : DefaultColor;

    private async Task<byte[]> PdfAsync(ExportDocument doc, CancellationToken ct)
    {
        var ar = doc.Language == "ar";
        var brand = await branding.GetAsync(ct);
        string? logo = null;
        if (brand.LogoFileId is { } logoId)
        {
            try
            {
                var (stream, _, type) = await files.OpenReadAsync(logoId, ct);
                await using (stream)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct);
                    // Only raster image types go into the data URL (never a type string that could break out of the attribute).
                    logo = type is "image/png" or "image/jpeg" or "image/webp" or "image/gif" ? $"data:{type};base64,{Convert.ToBase64String(ms.ToArray())}" : null;
                }
            }
            catch (EpmsProblemException) { logo = null; }
            catch (InvalidOperationException) { logo = null; }
        }
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var color = SafeColor(brand.PrimaryColor);
        var name = tenant.Tenant is { } t ? (ar ? t.NameAr : t.NameEn) : "";
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"").Append(ar ? "ar" : "en").Append("\" dir=\"").Append(ar ? "rtl" : "ltr").Append("\"><head><meta charset=\"utf-8\"><style>")
          .Append(pdf.FontCss)
          .Append("body{font-family:").Append(ar ? "Almarai,Figtree" : "Figtree,Almarai").Append(",sans-serif;color:#001E2B;font-size:10.5px;margin:0}")
          .Append(".hd{display:flex;align-items:center;gap:12px;border-bottom:3px solid ").Append(color).Append(";padding-bottom:10px;margin-bottom:12px}")
          .Append(".hd img{height:32px}.hd .n{font-weight:700;font-size:14px}.hd .g{margin-inline-start:auto;color:#5C6C7A;font-size:9.5px;text-align:end}")
          .Append("h1{font-size:18px;margin:4px 0 8px}h2{font-size:12.5px;margin:16px 0 6px;color:").Append(color).Append("}")
          .Append(".f{display:flex;flex-wrap:wrap;gap:4px 16px;color:#5C6C7A;font-size:9.5px;margin-bottom:6px}.f b{color:#001E2B}")
          .Append("table{width:100%;border-collapse:collapse;page-break-inside:auto}tr{page-break-inside:avoid}th,td{border-bottom:1px solid #E8EDEB;padding:4px 6px;text-align:start;font-variant-numeric:tabular-nums}")
          .Append("th{background:#F9FBFA;font-weight:700;font-size:9.5px;color:#3D4F5B}")
          .Append("</style></head><body><div class=\"hd\">");
        if (logo is not null) sb.Append("<img src=\"").Append(logo).Append("\" alt=\"\">");
        sb.Append("<span class=\"n\">").Append(E(name)).Append("</span><span class=\"g\">")
          .Append(E(ar ? "أُنشئ في " : "Generated ")).Append(E(clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))).Append("</span></div>")
          .Append("<h1>").Append(E(doc.Title)).Append("</h1><div class=\"f\">");
        foreach (var (label, value) in doc.Filters) sb.Append("<span>").Append(E(label)).Append(": <b>").Append(E(value)).Append("</b></span>");
        sb.Append("</div>");
        foreach (var table in doc.Tables)
        {
            sb.Append("<h2>").Append(E(table.Title)).Append("</h2><table><thead><tr>");
            foreach (var c in table.Columns) sb.Append("<th>").Append(E(c)).Append("</th>");
            sb.Append("</tr></thead><tbody>");
            foreach (var r in table.Rows.Take(5000))
            {
                sb.Append("<tr>");
                foreach (var v in r) sb.Append("<td>").Append(E(Cell(v))).Append("</td>");
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table>");
        }
        sb.Append("</body></html>");
        var footer = "<html><head><style>body{font-family:sans-serif;font-size:8px;color:#64748B;width:100%;box-sizing:border-box;margin:0;padding:0 12mm;display:flex;justify-content:space-between}</style></head><body><span>" +
                     E(ar ? brand.ExportFooterAr ?? name : brand.ExportFooterEn ?? name) + "</span><span><span class=\"pageNumber\"></span> / <span class=\"totalPages\"></span></span></body></html>";
        return await pdf.RenderAsync(sb.ToString(), footer, ct);
    }
}

/// <summary>Server-side labels for export titles and headers (the UI uses packages/i18n; exports are rendered without the browser).</summary>
internal static class ExportText
{
    private static readonly Dictionary<string, (string En, string Ar)> T = new(StringComparer.Ordinal)
    {
        ["dashboard"] = ("Compliance dashboard", "لوحة الامتثال"), ["scope"] = ("Scope", "النطاق"), ["period"] = ("Period", "الفترة"),
        ["generated"] = ("Generated", "تاريخ الإنشاء"), ["by"] = ("Generated by", "أنشأه"), ["filters"] = ("Filters", "عوامل التصفية"),
        ["scope.org"] = ("All departments", "كل الإدارات"), ["scope.team"] = ("My team", "فريقي"), ["scope.own"] = ("Documents I own", "الوثائق التي أملكها"),
        ["scope.self"] = ("Myself", "أنا"), ["p.30d"] = ("Last 30 days", "آخر 30 يومًا"), ["p.qtr"] = ("Quarter", "الربع"), ["p.ytd"] = ("Year to date", "منذ بداية العام"),
        ["p.custom"] = ("Custom", "مخصصة"), ["p.all"] = ("All time", "كل الفترات"),
        ["summary"] = ("Compliance index and KPIs", "مؤشر الامتثال والمؤشرات"), ["trend"] = ("Attestation & coverage trend", "اتجاه الإقرار والتغطية"),
        ["status"] = ("Documents by status", "الوثائق حسب الحالة"), ["departments"] = ("Attestation by department", "الإقرار حسب الإدارة"),
        ["frameworks"] = ("Framework readiness", "جاهزية الأطر"), ["pipeline"] = ("Approval pipeline", "مسار الاعتماد"),
        ["risk"] = ("Exceptions risk matrix", "مصفوفة مخاطر الاستثناءات"), ["attention"] = ("Needs attention", "يحتاج إلى متابعة"),
        ["metric"] = ("Metric", "المؤشر"), ["value"] = ("Value", "القيمة"), ["kpis"] = ("Indicators", "المؤشرات"),
        ["a.attestation"] = ("Attestation", "الإقرارات"), ["a.reviews"] = ("Reviews", "المراجعات"), ["a.approvals"] = ("Approval performance", "أداء الاعتماد"),
        ["a.exceptions"] = ("Exceptions", "الاستثناءات"), ["a.coverage"] = ("Control coverage", "تغطية الضوابط"), ["a.inventory"] = ("Inventory", "الجرد"),
        ["a.violations"] = ("Violation trends", "اتجاهات المخالفات"), ["a.activity"] = ("User activity", "نشاط المستخدمين"),
        ["drill"] = ("Underlying records", "السجلات التفصيلية"), ["index"] = ("Compliance index", "مؤشر الامتثال"),
    };

    public static string Get(string key, string lang) => T.TryGetValue(key, out var v) ? (lang == "ar" ? v.Ar : v.En) : key;
}

public sealed record ExportRequest(string Target, string Format, string? Period, DateOnly? From, DateOnly? To, string? Scope);
public sealed record ExportJobDto(Guid Id, string Target, string Format, string Status, string? FileName, int? RowCount, string? DownloadUrl, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, string? Error);

/// <summary>Turns a target (dashboard, analytics:{section}, report:{id}, drill:{section}:{widget}:{key}) into tables, in the current user's scope.</summary>
internal sealed class ExportBuilder(DashboardQueries dash, AnalyticsQueries analytics, SavedReports reports, RptDbContext db, RptAccess access, Periods periods,
    ScopeResolver scopes, ICurrentUser me)
{
    private static List<IReadOnlyList<object?>> R(params object?[][] rows) => rows.Select(r => (IReadOnlyList<object?>)r).ToList();

    public async Task<ExportDocument> BuildAsync(string target, ReportPeriod p, string? scopeKind, CancellationToken ct)
    {
        var lang = access.Language;
        string T(string k) => ExportText.Get(k, lang);
        var parts = target.Split(':');
        ReportScope s;
        string title;
        var tables = new List<ExportTable>();
        switch (parts[0])
        {
            case "dashboard":
            {
                access.RequireDashboard();
                s = await scopes.ResolveAsync(scopeKind, RptAccess.DashboardScopes, ct);
                title = T("dashboard");
                var sum = await dash.SummaryAsync(s, p, ct);
                tables.Add(new ExportTable(T("summary"), [T("metric"), T("value")],
                    [(IReadOnlyList<object?>)[T("index"), sum.Index], .. sum.Hero.Select(h => (IReadOnlyList<object?>)[h.Key, h.Value]),
                        .. sum.Kpis.Select(k => (IReadOnlyList<object?>)[k.Key, k.Value])]));
                var trend = await dash.TrendAsync(s, p, ct);
                tables.Add(new ExportTable(T("trend"), ["month", "attestation", "coverage"], trend.Months.Select((m, i) => (IReadOnlyList<object?>)[m, trend.Attestation[i], trend.Coverage[i]]).ToList()));
                tables.Add(new ExportTable(T("status"), ["status", "count"], (await dash.StatusMixAsync(s, p, ct)).Select(x => (IReadOnlyList<object?>)[x.Status, x.Count]).ToList()));
                tables.Add(new ExportTable(T("departments"), ["key", "label", "completed", "in_progress", "overdue", "completed_pct"],
                    (await dash.DepartmentsAsync(s, p, ct)).Select(x => (IReadOnlyList<object?>)[x.Key, x.Label, x.Completed, x.InProgress, x.Overdue, x.CompletedPct]).ToList()));
                if (sum.Caps.Frameworks)
                    tables.Add(new ExportTable(T("frameworks"), ["framework", "mapped", "controls", "pct", "gaps"],
                        (await dash.FrameworksAsync(lang, ct)).Select(f => (IReadOnlyList<object?>)[f.Name, f.Mapped, f.Controls, f.Pct, f.Gaps]).ToList()));
                var pipe = await dash.PipelineAsync(s, p, ct);
                tables.Add(new ExportTable(T("pipeline"), [T("metric"), T("value")], R(["draft", pipe.Draft], ["in_review", pipe.InReview], ["approved", pipe.Approved],
                    ["published", pipe.Published], ["avg_days_to_approve", pipe.AvgDaysToApprove], ["steps_within_sla_pct", pipe.StepsWithinSlaPct], ["fast_track_in_flight", pipe.FastTrackInFlight])));
                var risk = await dash.RiskMatrixAsync(ct);
                if (!risk.Hidden)
                    tables.Add(new ExportTable(T("risk"), ["likelihood", "impact", "count"], risk.Cells.Select(c => (IReadOnlyList<object?>)[c.Likelihood, c.Impact, c.Count]).ToList()));
                tables.Add(new ExportTable(T("attention"), ["document", "title", "issue", "due", "owner", "department"],
                    (await dash.AttentionAsync(s, p, ct)).Select(a => (IReadOnlyList<object?>)[a.Code, a.Title, a.Issue, a.Due, a.Owner?.Name, a.Department]).ToList()));
                break;
            }
            case "analytics" when parts.Length == 2:
            {
                access.RequireAnalytics();
                s = await scopes.ResolveAsync(scopeKind ?? ReportScopes.Org, [ReportScopes.Org], ct);
                var sec = await analytics.SectionAsync(parts[1], s, p, ct);
                title = T("a." + parts[1]);
                if (sec.Kpis.Count > 0) tables.Add(new ExportTable(T("kpis"), [T("metric"), T("value")], sec.Kpis.Select(k => (IReadOnlyList<object?>)[k.Key, k.Value]).ToList()));
                tables.AddRange(sec.Widgets.Select(w => new ExportTable(w.Key, w.Columns, w.Rows)));
                break;
            }
            case "report" when parts.Length == 2 && Guid.TryParse(parts[1], out var reportId):
            {
                s = await scopes.ResolveAsync(scopeKind, RptAccess.DatasetScopes, ct);
                var r = await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == reportId, ct) ?? throw new NotFoundException("report_not_found");
                title = r.Name(lang);
                var result = await reports.RunAsync(reportId, s, ct);
                tables.Add(new ExportTable(title, result.Fields, result.Rows.Select(row => (IReadOnlyList<object?>)result.Fields.Select(f => row.GetValueOrDefault(f)).ToList()).ToList()));
                break;
            }
            case "drill" when parts.Length >= 4:
            {
                var section = parts[1];
                if (section == "dashboard") access.RequireDashboard(); else access.RequireAnalytics();
                s = section == "dashboard" ? await scopes.ResolveAsync(scopeKind, RptAccess.DashboardScopes, ct) : await scopes.ResolveAsync(scopeKind ?? ReportScopes.Org, [ReportScopes.Org], ct);
                var key = string.Join(':', parts.Skip(3));
                title = T("drill");
                var first = await analytics.DrillAsync(section, parts[2], key, 1, s, p, ct);
                var rows = new List<IReadOnlyList<object?>>(first.Rows);
                for (var page = 2; rows.Count < first.Total && page <= 4000; page++) rows.AddRange((await analytics.DrillAsync(section, parts[2], key, page, s, p, ct)).Rows);
                tables.Add(new ExportTable($"{section} · {parts[2]} · {key}", first.Columns, rows));
                break;
            }
            default:
                throw new EpmsProblemException(400, "target_invalid");
        }
        var filters = new List<(string, string)>
        {
            (T("scope"), T("scope." + s.Kind)),
            (T("period"), $"{T("p." + p.Key)} ({Local(p.From)} – {Local(p.To)})"),
            (T("generated"), periods.Now.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)),
            (T("by"), me.DisplayName ?? ""),
        };
        return new ExportDocument(title, lang, filters, tables);
    }

    private string Local(DateTimeOffset d) =>
        d == DateTimeOffset.MinValue || d == DateTimeOffset.MaxValue ? "—" : TimeZoneInfo.ConvertTime(d, periods.Zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Runs work as a given user in a fresh tenant scope (exports and per-recipient schedule renders): the scope, permissions and language are theirs.</summary>
internal sealed class RunAs(ITenantScopeFactory scopes, ITenantContext tenant)
{
    public async Task<T?> ExecuteAsync<T>(Guid userId, string actor, Func<IServiceProvider, Task<T>> work, CancellationToken ct)
    {
        await using var scope = await scopes.CreateAsync(tenant.TenantId, actor, ct);
        var sp = scope.ServiceProvider;
        var principal = await sp.GetRequiredService<IPrincipalResolver>().ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, userId.ToString()), ct);
        if (principal is null || principal.Status != "active") return default;
        sp.GetRequiredService<CurrentUser>().SignIn(principal, new IdentityClaim(new PrincipalRef(PrincipalRefKind.UserId, userId.ToString()), null, actor));
        return await work(sp);
    }
}

/// <summary>Async exports (RPT-02): 202 with a job id, rendered by a worker job in the requester's scope, file kept 7 days, audited export.report.</summary>
internal sealed class ExportService(RptDbContext db, RptAccess access, ScopeResolver scopes, Periods periods, IJobScheduler jobs, ITenantContext tenant,
    IAuditWriter audit, IUnitOfWork uow, IFileService files, IClock clock)
{
    public static readonly string[] Formats = ["pdf", "xlsx", "csv"];
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    public async Task<ExportJobDto> RequestAsync(ExportRequest b, CancellationToken ct)
    {
        if (!Formats.Contains(b.Format)) throw new EpmsProblemException(400, "format_invalid");
        var parts = b.Target.Split(':');
        // The view permission of the target (and its scope) is checked now, so a forbidden export never queues.
        switch (parts[0])
        {
            case "dashboard": access.RequireDashboard(); await scopes.ResolveAsync(b.Scope, RptAccess.DashboardScopes, ct); break;
            case "analytics" when parts.Length == 2 && AnalyticsQueries.Sections.Contains(parts[1]): access.RequireAnalytics(); break;
            case "report" when parts.Length == 2 && Guid.TryParse(parts[1], out var id):
                access.RequireAnalytics();
                if (!await db.Reports.AnyAsync(r => r.Id == id, ct)) throw new NotFoundException("report_not_found");
                break;
            case "drill" when parts.Length >= 4:
                if (parts[1] == "violations") throw new NotFoundException("drill_unavailable");
                if (parts[1] == "dashboard") { access.RequireDashboard(); await scopes.ResolveAsync(b.Scope, RptAccess.DashboardScopes, ct); } else access.RequireAnalytics();
                break;
            default: throw new EpmsProblemException(400, "target_invalid");
        }
        var p = periods.Resolve(b.Period, b.From, b.To);
        var job = new ExportJob
        {
            Id = Guid.CreateVersion7(), RequestedBy = access.Me, Target = b.Target, Format = b.Format, Status = "queued", CreatedAt = clock.UtcNow,
            ExpiresAt = clock.UtcNow + Keep,
            Params = JsonSerializer.Serialize(new ExportParams(p.Key, b.From, b.To, b.Scope, access.Language), JsonSerializerOptions.Web),
        };
        await uow.ExecuteAsync(async c =>
        {
            db.Exports.Add(job);
            audit.Record("export.report", "report_export", job.Id.ToString(), after: new { job.Target, job.Format, period = p.Key, scope = b.Scope });
            await Task.CompletedTask;
        }, ct);
        var tenantId = tenant.TenantId;
        uow.AfterCommit(() => jobs.EnqueueForTenant<ExportJobRunner>(tenantId, $"rpt.export:{job.Id}", new ExportArgs(job.Id)));
        return Dto(job);
    }

    public async Task<ExportJobDto> GetAsync(Guid id, CancellationToken ct) => Dto(await Mine(id, ct));

    private async Task<ExportJob> Mine(Guid id, CancellationToken ct) =>
        await db.Exports.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id && j.RequestedBy == access.Me, ct) ?? throw new NotFoundException("export_not_found");

    public async Task<(Stream Content, string Name, string ContentType)> OpenAsync(Guid id, CancellationToken ct)
    {
        var job = await Mine(id, ct);
        if (job.Status != "ready" || job.FileId is null) throw new ConflictException("export_not_ready");
        if (job.ExpiresAt < clock.UtcNow) throw new EpmsProblemException(410, "export_expired");
        var (content, _, type) = await files.OpenReadAsync(job.FileId.Value, ct);
        return (content, job.FileName ?? "export", type);
    }

    public static ExportJobDto Dto(ExportJob j) => new(j.Id, j.Target, j.Format, j.Status, j.FileName, j.RowCount,
        j.Status == "ready" ? $"/api/v1/reports/exports/{j.Id}/file" : null, j.CreatedAt, j.ExpiresAt, j.Error);
}

public sealed record ExportParams(string Period, DateOnly? From, DateOnly? To, string? Scope, string Language);
public sealed record ExportArgs(Guid JobId);
public sealed record RenderedFile(Guid FileId, string Name, int Rows);

/// <summary>Worker job: renders one export as its requester (their scope, permissions and language), stores the file, notifies for large exports.</summary>
internal sealed class ExportJobRunner(RptDbContext db, RunAs runAs, IUnitOfWork uow, IClock clock, ILogger<ExportJobRunner> log) : ITenantJob
{
    /// <summary>Over this many rows the requester also gets a notification with the link (M17-US-05).</summary>
    public const int NotifyAboveRows = 50_000;

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<ExportArgs>() ?? throw new InvalidOperationException("Export job without arguments.");
        var job = await db.Exports.AsNoTracking().FirstOrDefaultAsync(j => j.Id == args.JobId, ct);
        if (job is null || job.Status is "ready") return;
        await SetAsync(job.Id, j => j.Status = "running", ct);
        try
        {
            var p = JsonSerializer.Deserialize<ExportParams>(job.Params, JsonSerializerOptions.Web)!;
            var done = await runAs.ExecuteAsync(job.RequestedBy, "rpt.export", sp => RenderAsync(sp, job, p, ct), ct);
            if (done is null) { await SetAsync(job.Id, j => { j.Status = "failed"; j.Error = "requester_inactive"; }, ct); return; }
            await SetAsync(job.Id, j => { j.Status = "ready"; j.FileId = done.FileId; j.FileName = done.Name; j.RowCount = done.Rows; j.CompletedAt = clock.UtcNow; }, ct);
            if (done.Rows > NotifyAboveRows)
                await runAs.ExecuteAsync(job.RequestedBy, "rpt.export", async sp =>
                {
                    await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<INotifier>().RaiseAsync(new NotificationRequest("report.export_ready",
                        [job.RequestedBy], new NotificationObject("report_export", job.Id.ToString()), new Dictionary<string, string> { ["report.name"] = done.Name },
                        $"rpt-export:{job.Id}"), c), ct);
                    return true;
                }, ct);
        }
        catch (EpmsProblemException e)
        {
            await SetAsync(job.Id, j => { j.Status = "failed"; j.Error = e.Code; }, CancellationToken.None);
        }
        // Anything else (renderer down, storage error) ends the job as failed instead of leaving it "running" while the worker retries (FS-M17-2).
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Report export {ExportId} failed", job.Id);
            await SetAsync(job.Id, j => { j.Status = "failed"; j.Error = "export_failed"; }, CancellationToken.None);
        }
    }

    internal static async Task<RenderedFile> RenderAsync(IServiceProvider sp, ExportJob job, ExportParams p, CancellationToken ct)
    {
        var period = sp.GetRequiredService<Periods>().Resolve(p.Period, p.From, p.To);
        var doc = await sp.GetRequiredService<ExportBuilder>().BuildAsync(job.Target, period, p.Scope, ct);
        var (bytes, type, ext) = await sp.GetRequiredService<IExportRenderer>().RenderAsync(doc, job.Format, ct);
        var safe = new string(doc.Title.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        var name = $"{(safe.Length == 0 ? "report" : safe)}-{sp.GetRequiredService<IClock>().UtcNow:yyyyMMdd-HHmm}.{ext}";
        var fileId = await sp.GetRequiredService<IFileService>().StoreGeneratedAsync("rpt", job.Id.ToString(), name, type, bytes, ct);
        return new RenderedFile(fileId, name, doc.Tables.Sum(t => t.Rows.Count));
    }

    private Task SetAsync(Guid id, Action<ExportJob> change, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var j = await db.Exports.FirstAsync(x => x.Id == id, c);
        change(j);
    }, ct);
}
