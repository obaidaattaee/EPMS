using System.Globalization;
using System.Net;
using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

/// <summary>
/// Evidence export (ATT-10, PRT-07). CSV: UTF-8 with BOM (Excel opens Arabic correctly), one row per (person, document version), columns in
/// <see cref="EvidenceRow"/> order. PDF: branded, paginated, rendered by Gotenberg with the statement hash per row.
/// </summary>
internal sealed class EvidenceService(AttDbContext db, IDocumentCatalogue docs, IUserDirectory users, IOrgDirectory org, ITenantCalendar calendar,
    ITenantContext tenant, IBranding branding, EvidencePdf pdf) : IAttestationEvidence
{
    public const int SyncLimit = 5000;

    public async Task<IReadOnlyList<EvidenceRow>> RowsAsync(string scope, string id, CancellationToken ct)
    {
        IQueryable<Attestation> q = db.Attestations.AsNoTracking();
        q = scope switch
        {
            EvidenceScopes.Document => Guid.TryParse(id, out var d) ? q.Where(a => a.DocumentId == d) : await ByCodeAsync(q, id, ct),
            EvidenceScopes.Version => Guid.TryParse(id, out var v) ? q.Where(a => a.VersionId == v) : throw new EpmsProblemException(422, "scope_id_invalid"),
            EvidenceScopes.Campaign => Guid.TryParse(id, out var c) ? q.Where(a => a.CampaignId == c) : throw new EpmsProblemException(422, "scope_id_invalid"),
            EvidenceScopes.User => Guid.TryParse(id, out var u) ? q.Where(a => a.UserId == u) : throw new EpmsProblemException(422, "scope_id_invalid"),
            EvidenceScopes.OrgUnit => await ByUnitAsync(q, id, ct),
            _ => throw new EpmsProblemException(422, "scope_invalid"),
        };
        return await MapAsync(q, ct);
    }

    /// <summary>One record (My Acknowledgments → download single evidence).</summary>
    public Task<IReadOnlyList<EvidenceRow>> OneAsync(Guid attestationId, CancellationToken ct) =>
        MapAsync(db.Attestations.AsNoTracking().Where(a => a.Id == attestationId), ct);

    private async Task<IReadOnlyList<EvidenceRow>> MapAsync(IQueryable<Attestation> q, CancellationToken ct)
    {
        var rows = await q.OrderBy(a => a.DocumentId).ThenBy(a => a.AssignedAt).Take(200_000).ToListAsync(ct);
        var docMap = (await docs.GetManyAsync(rows.Select(r => r.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
        var people = new Dictionary<Guid, UserSummary>();
        foreach (var chunk in rows.Select(r => r.UserId).Distinct().Chunk(2000))
            foreach (var u in await users.GetManyAsync(chunk, ct)) people[u.Id] = u;
        return rows.Select(a =>
        {
            var u = people.GetValueOrDefault(a.UserId);
            var d = docMap.GetValueOrDefault(a.DocumentId);
            return new EvidenceRow(u?.NameEn ?? "", u?.Email ?? "", null, u?.OrgUnitCode, d?.Code ?? "", d?.TitleEn ?? "", a.VersionLabel, a.Language, a.Status,
                a.AssignedAt, a.DueAt, a.CompletedAt, a.Ip?.ToString(), a.QuizScore, a.Offline, a.StatementHash, a.CancelReason, a.DeclineReason);
        }).ToList();
    }

    private async Task<IQueryable<Attestation>> ByCodeAsync(IQueryable<Attestation> q, string code, CancellationToken ct)
    {
        var d = await docs.GetByCodeAsync(code, ct) ?? throw new NotFoundException("document_not_found");
        return q.Where(a => a.DocumentId == d.Id);
    }

    private async Task<IQueryable<Attestation>> ByUnitAsync(IQueryable<Attestation> q, string code, CancellationToken ct)
    {
        var codes = (await org.DescendantsAsync(code, ct)).Select(u => u.Code).Append(code).ToHashSet();
        var ids = (await users.PeopleAsync(null, ct)).Where(p => p.OrgUnitCode is { } c && codes.Contains(c)).Select(p => p.Id).ToList();
        return q.Where(a => ids.Contains(a.UserId));
    }

    public async Task<(byte[] Content, string FileName, string ContentType)> ExportAsync(string scope, string id, string format, string language, CancellationToken ct)
    {
        var rows = await RowsAsync(scope, id, ct);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        if (format == "csv") return (Csv(rows), $"attestation-{scope}-{stamp}.csv", "text/csv; charset=utf-8");
        if (format != "pdf") throw new EpmsProblemException(422, "format_invalid");
        if (rows.Count > SyncLimit) throw new EpmsProblemException(422, "too_many_rows_for_pdf");
        var title = language == "ar" ? "سجل أدلة الإقرار" : "Attestation evidence";
        return (await PdfAsync(title, $"{ScopeLabel(scope, language)}: {id}", rows, language, ct), $"attestation-{scope}-{stamp}.pdf", "application/pdf");
    }

    public static readonly string[] CsvColumns =
    [
        "user", "email", "employee_no", "org_unit", "document_id", "document_title", "version", "language", "status", "assigned_at", "due_at",
        "completed_at", "ip", "quiz_score", "offline", "statement_hash", "cancel_reason", "decline_reason",
    ];

    public static byte[] Csv(IReadOnlyList<EvidenceRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendJoin(',', CsvColumns).Append("\r\n");
        static string Esc(string? v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            // Formula injection guard for spreadsheet apps.
            if (v[0] is '=' or '+' or '-' or '@') v = "'" + v;
            return v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        }
        static string T(DateTimeOffset? t) => t?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? "";
        foreach (var r in rows)
            sb.AppendJoin(',', Esc(r.UserName), Esc(r.Email), Esc(r.EmployeeNo), Esc(r.OrgUnit), Esc(r.DocumentCode), Esc(r.DocumentTitle), Esc(r.Version),
                Esc(r.Language), Esc(r.Status), T(r.AssignedAt), T(r.DueAt), T(r.CompletedAt), Esc(r.Ip), r.QuizScore?.ToString(CultureInfo.InvariantCulture) ?? "",
                r.Offline ? "true" : "false", Esc(r.StatementHash), Esc(r.CancelReason), Esc(r.DeclineReason)).Append("\r\n");
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static string ScopeLabel(string scope, string lang) => (scope, lang) switch
    {
        (EvidenceScopes.Document, "ar") => "الوثيقة", (EvidenceScopes.Version, "ar") => "الإصدار", (EvidenceScopes.Campaign, "ar") => "الحملة",
        (EvidenceScopes.OrgUnit, "ar") => "الوحدة", (EvidenceScopes.User, "ar") => "الشخص",
        (EvidenceScopes.OrgUnit, _) => "Org unit", _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(scope),
    };

    /// <summary>The PDF body: header band with the tenant name, a table with one row per record and the statement hash under it.</summary>
    public async Task<byte[]> PdfAsync(string title, string subtitle, IReadOnlyList<EvidenceRow> rows, string lang, CancellationToken ct)
    {
        var ar = lang == "ar";
        var brand = await branding.GetAsync(ct);
        await calendar.GetAsync(ct);
        string E(string? v) => WebUtility.HtmlEncode(v ?? "");
        string When(DateTimeOffset? t) => t is { } x ? TimeZoneInfo.ConvertTime(x, calendar.TimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
        string L(string en, string arText) => ar ? arText : en;
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"").Append(ar ? "ar" : "en").Append("\" dir=\"").Append(ar ? "rtl" : "ltr").Append("\"><head><meta charset=\"utf-8\"><style>")
          .Append(EvidencePdf.FontCss)
          .Append("body{font-family:").Append(ar ? "'Almarai','Figtree'" : "'Figtree','Almarai'").Append(",sans-serif;color:#0F172A;font-size:10px;margin:0}")
          .Append(".band{background:").Append(brand.PrimaryColorDark).Append(";color:#fff;padding:14px 18px;border-radius:8px;margin-bottom:12px}")
          .Append(".band h1{margin:0;font-size:18px}.band p{margin:4px 0 0;opacity:.85}")
          .Append("table{width:100%;border-collapse:collapse}th{text-align:start;background:#F1F5F9;padding:6px;font-size:9px;text-transform:uppercase}")
          .Append("td{padding:6px;border-bottom:1px solid #E2E8F0;vertical-align:top}tr{page-break-inside:avoid}.mono{font-family:monospace;font-size:8px;color:#475569;direction:ltr;unicode-bidi:isolate}")
          .Append(".ltr{direction:ltr;unicode-bidi:isolate}.tag{display:inline-block;padding:1px 6px;border-radius:9px;background:#E2E8F0;font-size:8px}")
          .Append("</style></head><body>");
        sb.Append("<div class=\"band\"><h1>").Append(E(title)).Append("</h1><p>").Append(E(ar ? tenant.Tenant?.NameAr : tenant.Tenant?.NameEn)).Append(" · ").Append(E(subtitle))
          .Append(" · ").Append(L("Generated", "أُنشئ في")).Append(' ').Append(E(When(DateTimeOffset.UtcNow))).Append("</p></div>");
        sb.Append("<table><thead><tr><th>").Append(L("Person", "الشخص")).Append("</th><th>").Append(L("Document", "الوثيقة")).Append("</th><th>")
          .Append(L("Version", "الإصدار")).Append("</th><th>").Append(L("Language", "اللغة")).Append("</th><th>").Append(L("Status", "الحالة")).Append("</th><th>")
          .Append(L("Acknowledged", "تاريخ الإقرار")).Append("</th><th>").Append(L("Quiz", "الاختبار")).Append("</th></tr></thead><tbody>");
        string Status(string st) => st switch
        {
            "completed" => L("Acknowledged", "تم الإقرار"), "declined" => L("Declined", "مرفوض"), "overdue" => L("Overdue", "متأخر"),
            "in_progress" => L("In progress", "قيد التنفيذ"), "assigned" => L("Assigned", "مُسند"), "cancelled" => L("Cancelled", "ملغى"), _ => st,
        };
        // Newest acknowledgment first, then open items by due date.
        foreach (var r in rows.OrderByDescending(x => x.CompletedAt.HasValue).ThenByDescending(x => x.CompletedAt).ThenBy(x => x.DueAt))
        {
            var language = r.Language switch { "ar" => "العربية", "en" => "English", _ => "—" };
            sb.Append("<tr><td>").Append(E(r.UserName)).Append("<br><span class=\"mono\">").Append(E(r.Email)).Append("</span></td><td><span class=\"ltr\">")
              .Append(E(r.DocumentCode)).Append("</span><br>").Append(E(r.DocumentTitle)).Append("</td><td class=\"ltr\">").Append(E(r.Version)).Append("</td><td>")
              .Append(language).Append(r.Offline ? " <span class=\"tag\">" + L("Offline", "ورقي") + "</span>" : "").Append("</td><td>").Append(E(Status(r.Status)))
              .Append("</td><td class=\"ltr\">").Append(E(When(r.CompletedAt))).Append("</td><td>").Append(r.QuizScore is { } s ? s + "%" : "—").Append("</td></tr>");
            if (r.StatementHash is not null)
                sb.Append("<tr><td colspan=\"7\" class=\"mono\">SHA-256 ").Append(E(r.StatementHash)).Append(r.Ip is null ? "" : " · IP " + E(r.Ip)).Append("</td></tr>");
        }
        if (rows.Count == 0) sb.Append("<tr><td colspan=\"7\">").Append(L("No records.", "لا توجد سجلات.")).Append("</td></tr>");
        sb.Append("</tbody></table></body></html>");
        var footer = "<html><head><style>body{font-family:sans-serif;font-size:8px;color:#64748B;width:100%;box-sizing:border-box;margin:0;padding:0 12mm;display:flex;justify-content:space-between}</style></head><body><span>" +
                     E(ar ? brand.ExportFooterAr ?? "" : brand.ExportFooterEn ?? "") + "</span><span><span class=\"pageNumber\"></span> / <span class=\"totalPages\"></span></span></body></html>";
        return await pdf.RenderAsync(sb.ToString(), footer, ct);
    }
}
