using System.Globalization;
using System.Net;
using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Imports;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Cmp.Contracts;

namespace Epms.Modules.Cmp.Application;

/// <summary>The single-control evidence pack (CMP-09): PDF or CSV of the control's texts and mapped documents with status, approval, next review
/// and attestation. M18 builds signed multi-control packs from <see cref="IControlEvidenceProvider"/>; this is the one-control download.</summary>
internal sealed class EvidenceExport(CoverageReads reads, CmpAccess access, IAuditWriter audit, Epms.Kernel.Data.IUnitOfWork uow, IPdfRenderer pdf, IBranding branding, ITenantContext tenant,
    ITenantCalendar calendar)
{
    public async Task<(byte[] Content, string Name, string Type)> ExportAsync(string idOrCode, string format, CancellationToken ct)
    {
        access.RequireCoverage();
        if (!access.CanExportEvidence) throw new ForbiddenException();
        var page = await reads.ControlPageAsync(idOrCode, ct);
        var ev = await reads.BuildAsync(page.Control.Id, null, ct) ?? throw new NotFoundException("control_not_found");
        var lang = access.Language;
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var safe = new string(ev.Control.Code.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' ? ch : '-').ToArray());
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("export.control_evidence", "control", ev.Control.Id.ToString(), null, new { ev.Control.Code, format, documents = ev.Documents.Count });
            return Task.CompletedTask;
        }, ct);
        if (format == "csv") return (Csv(ev), $"control-evidence-{safe}-{stamp}.csv", "text/csv; charset=utf-8");
        return (await PdfAsync(page, ev, lang, ct), $"control-evidence-{safe}-{stamp}.pdf", "application/pdf");
    }

    public static byte[] Csv(ControlEvidence ev)
    {
        var rows = new List<IReadOnlyList<string?>>
        {
            new[] { "control_code", "framework", "domain", "control_title_en", "control_title_ar", "coverage", "document_code", "document_title_en", "document_title_ar",
                "version", "status", "approved_on", "next_review", "attestation_pct", "mapping_coverage", "clause", "external_refs" },
        };
        string D(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        foreach (var d in ev.Documents)
            rows.Add([ev.Control.Code, ev.Control.FrameworkShort, ev.DomainName, ev.Control.TitleEn, ev.Control.TitleAr, ev.Control.Coverage, d.Code, d.TitleEn, d.TitleAr,
                d.Version, d.Status, D(d.ApprovedOn), D(d.NextReview), d.AttestationPct?.ToString(CultureInfo.InvariantCulture), d.Coverage, d.ClauseNumber,
                string.Join(' ', d.ExternalRefs)]);
        if (ev.Documents.Count == 0)
            rows.Add([ev.Control.Code, ev.Control.FrameworkShort, ev.DomainName, ev.Control.TitleEn, ev.Control.TitleAr, ev.Control.Coverage, .. Enumerable.Repeat<string?>("", 11)]);
        return Tabular.WriteCsv(rows);
    }

    private async Task<byte[]> PdfAsync(ControlPage page, ControlEvidence ev, string lang, CancellationToken ct)
    {
        var ar = lang == "ar";
        var brand = await branding.GetAsync(ct);
        await calendar.GetAsync(ct);
        string E(string? v) => WebUtility.HtmlEncode(v ?? "");
        string L(string en, string arText) => ar ? arText : en;
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";
        string Cov(string c) => c switch { "full" => L("Full", "كاملة"), "partial" => L("Partial", "جزئية"), _ => L("None", "لا توجد") };
        string Status(string s) => s switch
        {
            "published" => L("Published", "منشورة"), "under_revision" => L("Under revision", "قيد التعديل"), "approved" => L("Approved", "معتمدة"),
            "draft" => L("Draft", "مسودة"), "in_review" => L("In review", "قيد المراجعة"), "retired" => L("Retired", "مسحوبة"), "archived" => L("Archived", "مؤرشفة"), _ => s,
        };
        var c = ev.Control;
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"").Append(ar ? "ar" : "en").Append("\" dir=\"").Append(ar ? "rtl" : "ltr").Append("\"><head><meta charset=\"utf-8\"><style>")
          .Append(pdf.FontCss)
          .Append("body{font-family:").Append(ar ? "'Almarai','Figtree'" : "'Figtree','Almarai'").Append(",sans-serif;color:#0F172A;font-size:10px;margin:0}")
          .Append(".band{background:").Append(brand.PrimaryColorDark).Append(";color:#fff;padding:14px 18px;border-radius:8px;margin-bottom:12px}")
          .Append(".band h1{margin:0;font-size:18px}.band p{margin:4px 0 0;opacity:.85}.grid{display:flex;gap:10px;margin-bottom:12px}")
          .Append(".box{flex:1;border:1px solid #E2E8F0;border-radius:8px;padding:10px}.box b{display:block;font-size:9px;color:#64748B;margin-bottom:4px}")
          .Append("table{width:100%;border-collapse:collapse}th{text-align:start;background:#F1F5F9;padding:6px;font-size:9px;text-transform:uppercase}")
          .Append("td{padding:6px;border-bottom:1px solid #E2E8F0;vertical-align:top}tr{page-break-inside:avoid}.ltr{direction:ltr;unicode-bidi:isolate}")
          .Append(".tag{display:inline-block;padding:1px 6px;border-radius:9px;background:#E2E8F0;font-size:8px}</style></head><body>");
        sb.Append("<div class=\"band\"><h1><span class=\"ltr\">").Append(E(c.Code)).Append("</span> · ").Append(E(ar ? c.TitleAr ?? c.TitleEn : c.TitleEn ?? c.TitleAr))
          .Append("</h1><p>").Append(E(ar ? page.FrameworkNameAr ?? page.FrameworkName : page.FrameworkName)).Append(" · ")
          .Append(E(ar ? page.DomainNameAr ?? page.DomainNameEn : page.DomainNameEn ?? page.DomainNameAr)).Append(" · ").Append(L("Coverage", "التغطية")).Append(": ")
          .Append(Cov(c.Coverage)).Append(" · ").Append(E(ar ? tenant.Tenant?.NameAr : tenant.Tenant?.NameEn)).Append(" · ").Append(L("Generated", "أُنشئ في")).Append(' ')
          .Append(E(TimeZoneInfo.ConvertTime(ev.GeneratedAt, calendar.TimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))).Append("</p></div>");
        sb.Append("<div class=\"grid\"><div class=\"box\" dir=\"ltr\"><b>EN</b>").Append(E(c.TextEn ?? c.TitleEn ?? "—"))
          .Append("</div><div class=\"box\" dir=\"rtl\" lang=\"ar\"><b>AR</b>").Append(E(c.TextAr ?? c.TitleAr ?? "—")).Append("</div></div>");
        sb.Append("<table><thead><tr><th>").Append(L("Document", "الوثيقة")).Append("</th><th>").Append(L("Status", "الحالة")).Append("</th><th>")
          .Append(L("Approved", "تاريخ الاعتماد")).Append("</th><th>").Append(L("Next review", "المراجعة القادمة")).Append("</th><th>").Append(L("Attestation", "الإقرار"))
          .Append("</th><th>").Append(L("Coverage", "التغطية")).Append("</th></tr></thead><tbody>");
        foreach (var d in ev.Documents)
        {
            sb.Append("<tr><td>").Append(E(ar ? d.TitleAr ?? d.TitleEn : d.TitleEn ?? d.TitleAr)).Append("<br><span class=\"ltr\">").Append(E(d.Code))
              .Append(d.Version is null ? "" : " · " + E(d.Version)).Append("</span>");
            if (d.ClauseNumber is not null) sb.Append(" <span class=\"tag\">§<span class=\"ltr\">").Append(E(d.ClauseNumber)).Append("</span></span>");
            foreach (var r in d.ExternalRefs) sb.Append(" <span class=\"tag ltr\">").Append(E(r)).Append("</span>");
            sb.Append("</td><td>").Append(E(Status(d.Status))).Append("</td><td class=\"ltr\">").Append(Day(d.ApprovedOn)).Append("</td><td class=\"ltr\">")
              .Append(Day(d.NextReview)).Append("</td><td>").Append(d.AttestationPct is { } p ? p + "%" : "—").Append("</td><td>").Append(Cov(d.Coverage)).Append("</td></tr>");
        }
        if (ev.Documents.Count == 0) sb.Append("<tr><td colspan=\"6\">").Append(L("No document covers this control.", "لا توجد وثيقة تغطي هذا الضابط.")).Append("</td></tr>");
        sb.Append("</tbody></table></body></html>");
        var footer = "<html><head><style>body{font-family:sans-serif;font-size:8px;color:#64748B;width:100%;box-sizing:border-box;margin:0;padding:0 12mm;display:flex;justify-content:space-between}</style></head><body><span>" +
                     E(ar ? brand.ExportFooterAr ?? "" : brand.ExportFooterEn ?? "") + "</span><span><span class=\"pageNumber\"></span> / <span class=\"totalPages\"></span></span></body></html>";
        return await pdf.RenderAsync(sb.ToString(), footer, ct);
    }
}
