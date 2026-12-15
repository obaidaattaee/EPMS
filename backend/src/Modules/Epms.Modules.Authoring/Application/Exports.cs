using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Authoring.Application;

public static class Watermarks
{
    public const string Draft = "draft", ControlledCopy = "controlled_copy", None = "none";
    public static readonly string[] All = [Draft, ControlledCopy, None];
}

/// <summary>Everything an export needs, resolved before rendering.</summary>
public sealed record ExportModel(string Lang, string Format, string Watermark, string TenantName, string Code, string Title, string VersionLabel,
    string Status, DateOnly? EffectiveDate, string? Classification, string FooterText, string? WatermarkText, byte[]? Logo, string? LogoType,
    JsonObject Content, IReadOnlyDictionary<string, string> Images);

/// <summary>
/// Branded PDF/DOCX export (AUT-07). A request becomes a job; results are cached per (content, language, format, watermark, branding
/// version), so a repeat export of unchanged content returns the same file.
/// </summary>
internal sealed class ExportService(AutDbContext db, IUnitOfWork uow, AutAccess access, IVersionQueries versions, IJobScheduler jobs,
    ITenantContext tenant, IBranding branding, IAuditWriter audit, IFileService files, IClock clock) : IExportService
{
    /// <summary>Bumped whenever the export layout changes, so files cached with the old layout are rebuilt.</summary>
    private const int LayoutVersion = 4;

    public async Task<ExportStatus> RequestAsync(ExportRequest r, CancellationToken ct)
    {
        if (r.Language is not ("en" or "ar")) throw new ValidationFailedException(new Dictionary<string, string[]> { ["lang"] = ["unknown"] });
        if (r.Format is not ("pdf" or "docx")) throw new ValidationFailedException(new Dictionary<string, string[]> { ["format"] = ["unknown"] });
        DocumentVersionInfo? v = null;
        if (r.VersionId is { } vid)
        {
            v = await versions.GetAsync(vid, ct) ?? throw new NotFoundException();
            if (v.DocumentId != r.DocumentId) throw new NotFoundException();
        }
        var d = await access.ViewableAsync(r.DocumentId, v, ct);
        // Drafts always carry "Draft"; published views carry "Controlled copy". Only "none" may be asked for on top (e.g. M18 packs).
        var watermark = v is not null ? Watermarks.Draft : r.Watermark is Watermarks.None ? Watermarks.None : Watermarks.ControlledCopy;
        string contentTag;
        if (v is not null)
        {
            var variant = await db.Variants.AsNoTracking().Where(x => x.VersionId == v.Id).OrderByDescending(x => x.Language == r.Language)
                .ThenByDescending(x => x.IsMaster).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("no_variant");
            contentTag = $"{variant.Id}:{variant.Etag}";
        }
        else
        {
            if (d.Status is not (DocumentStatuses.Published or DocumentStatuses.UnderRevision or DocumentStatuses.Retired)) throw new NotFoundException("no_published_version");
            contentTag = $"published:{d.CurrentVersionLabel}:{d.Version}";
        }
        var brand = await branding.GetAsync(ct);
        var cacheKey = $"{d.Id}|{contentTag}|{r.Language}|{r.Format}|{watermark}|b{brand.Version}|{d.Status}|l{LayoutVersion}";
        var cached = await db.Exports.AsNoTracking().Where(e => e.CacheKey == cacheKey && e.Status == "done").OrderByDescending(e => e.CreatedAt).FirstOrDefaultAsync(ct);
        var job = new ExportJob
        {
            Id = Guid.CreateVersion7(), DocumentId = d.Id, VersionId = v?.Id, Language = r.Language, Format = r.Format, Watermark = watermark,
            CacheKey = cacheKey, RequestedBy = access.Me, CreatedAt = clock.UtcNow,
        };
        if (cached?.FileId is { } cachedFile && await files.GetAsync(cachedFile, ct) is { Status: FileStatus.Clean })
        {
            job.Status = "done"; job.FileId = cachedFile; job.FinishedAt = clock.UtcNow;
        }
        await uow.ExecuteAsync(_ =>
        {
            db.Exports.Add(job);
            audit.Record("aut.export.requested", "lib.document", d.Code,
                after: new { version = v?.DisplayLabel ?? d.CurrentVersionLabel, lang = r.Language, format = r.Format, watermark, cached = job.Status == "done" });
            return Task.CompletedTask;
        }, ct);
        if (job.Status != "done") jobs.EnqueueForTenant<ExportJobRunner>(tenant.TenantId, $"export:{job.Id}", new ExportJobRunner.Args(job.Id));
        return await GetAsync(job.Id, ct);
    }

    public async Task<ExportStatus> GetAsync(Guid exportId, CancellationToken ct)
    {
        var job = await db.Exports.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exportId, ct) ?? throw new NotFoundException();
        if (job.RequestedBy != access.Me) throw new NotFoundException();
        var url = job.FileId is { } f && await files.GetAsync(f, ct) is { Status: FileStatus.Clean } file ? file.DownloadUrl : null;
        return new ExportStatus(job.Id, job.Status, job.FileId, url, job.Error);
    }

    /// <summary>Resolves the export model of a job (used by the runner, which has no user).</summary>
    internal static async Task<ExportModel> BuildModelAsync(ExportJob job, AutDbContext db, IDocumentCatalogue docs, IVersionQueries versions,
        IPublishedContentProvider published, IBranding branding, ITenantContext tenant, IFileService files, CancellationToken ct)
    {
        var d = await docs.GetAsync(job.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var lang = job.Language;
        JsonObject content;
        string label;
        var attachmentsVersion = job.VersionId;
        if (job.VersionId is { } vid)
        {
            var v = await versions.GetAsync(vid, ct) ?? throw new NotFoundException();
            var variant = await db.Variants.AsNoTracking().Where(x => x.VersionId == vid).OrderByDescending(x => x.Language == lang)
                .ThenByDescending(x => x.IsMaster).FirstAsync(ct);
            content = JsonNode.Parse(variant.ContentJson)!.AsObject();
            label = v.DisplayLabel;
        }
        else
        {
            content = PublishedDocuments.ToJson(await published.GetAsync(d.Id, ct), lang);
            label = string.IsNullOrWhiteSpace(d.CurrentVersionLabel) ? "" : $"v{d.CurrentVersionLabel}";
        }
        content = ContentModel.WithoutComments(content); // comments never appear in exports
        var brand = await branding.GetAsync(ct);
        byte[]? logo = null;
        string? logoType = null;
        if (brand.LogoFileId is { } logoId && await files.GetAsync(logoId, ct) is { Status: FileStatus.Clean })
        {
            var (s, _, type) = await files.OpenReadAsync(logoId, ct);
            await using (s) { using var ms = new MemoryStream(); await s.CopyToAsync(ms, ct); logo = ms.ToArray(); logoType = type; }
        }
        var images = new Dictionary<string, string>();
        foreach (var fid in ImageFileIds(content).Distinct())
        {
            if (!Guid.TryParse(fid, out var g) || await files.GetAsync(g, ct) is not { Status: FileStatus.Clean }) continue;
            var (s, _, type) = await files.OpenReadAsync(g, ct);
            await using (s) { using var ms = new MemoryStream(); await s.CopyToAsync(ms, ct); images[fid] = $"data:{type};base64,{Convert.ToBase64String(ms.ToArray())}"; }
        }
        var tenantName = lang == "ar" ? tenant.Tenant?.NameAr ?? tenant.Tenant?.NameEn ?? "" : tenant.Tenant?.NameEn ?? "";
        // A footer set in Branding is the whole line; otherwise "Uncontrolled when printed · <tenant>".
        var footer = (lang == "ar" ? brand.ExportFooterAr : brand.ExportFooterEn) is { Length: > 0 } custom ? custom : $"{ExportText.Get(lang, "uncontrolled")} · {tenantName}";
        return new ExportModel(lang, job.Format, job.Watermark, tenantName, d.Code, d.Title(lang), label, d.Status, d.EffectiveDate, d.Classification,
            footer, lang == "ar" ? brand.WatermarkTextAr : brand.WatermarkTextEn, logo, logoType, content, images);
    }

    private static IEnumerable<string> ImageFileIds(JsonNode? n)
    {
        if (n is not JsonObject o) yield break;
        if ((string?)o["type"] == "image" && ContentModel.Attr(o, "fileId") is { } id) yield return id;
        foreach (var c in ContentModel.Children(o)) foreach (var x in ImageFileIds(c)) yield return x;
    }
}

/// <summary>Renders one export in the background and stores the file (owner module "aut").</summary>
public sealed class ExportJobRunner(AutDbContext db, IUnitOfWork uow, IDocumentCatalogue docs, IVersionQueries versions, IPublishedContentProvider published,
    IBranding branding, ITenantContext tenant, IFileService files, IDocumentRenderer renderer, IOutbox outbox, IClock clock, ILogger<ExportJobRunner> log) : ITenantJob
{
    public sealed record Args(Guid ExportId);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var id = context.ArgsAs<Args>()!.ExportId;
        // Each state change loads and saves the job inside its own transaction (the unit of work saves contexts it opened).
        var job = await SetAsync(id, j => j.Status = "running", ct);
        if (job is null) return;
        try
        {
            var model = await ExportService.BuildModelAsync(job, db, docs, versions, published, branding, tenant, files, ct);
            byte[] bytes;
            string contentType;
            if (job.Format == "pdf")
            {
                var (html, header, footer) = ExportHtml.Compose(model);
                bytes = await renderer.HtmlToPdfAsync(html, header, footer, ct);
                contentType = "application/pdf";
            }
            else
            {
                bytes = DocxWriter.Write(model);
                contentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            }
            var name = $"{model.Code} {model.VersionLabel}".Trim().Replace(' ', '_') + (job.Format == "pdf" ? ".pdf" : ".docx");
            var fileId = await files.StoreGeneratedAsync("aut", job.Id.ToString(), name, contentType, bytes, ct);
            await SetAsync(id, j =>
            {
                j.Status = "done"; j.FileId = fileId; j.FinishedAt = clock.UtcNow;
                outbox.Publish(new ExportReady(j.Id, j.DocumentId, j.Format, fileId));
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Export {ExportId} failed", id);
            await SetAsync(id, j => { j.Status = "failed"; j.Error = e is Infrastructure.PdfUnavailableException ? "pdf_unavailable" : "export_failed"; j.FinishedAt = clock.UtcNow; }, CancellationToken.None);
        }
    }

    private Task<ExportJob?> SetAsync(Guid id, Action<ExportJob> change, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var j = await db.Exports.FirstOrDefaultAsync(e => e.Id == id, c);
            if (j is null || j.Status is "done" or "failed") return null;
            change(j);
            return j;
        }, ct);
}

/// <summary>Fixed export wording in both languages (server-generated documents).</summary>
public static class ExportText
{
    private static readonly Dictionary<string, (string En, string Ar)> T = new()
    {
        ["uncontrolled"] = ("Uncontrolled when printed", "نسخة غير خاضعة للرقابة عند الطباعة"),
        ["draft"] = ("DRAFT", "مسودة"),
        ["controlled_copy"] = ("Controlled copy", "نسخة خاضعة للرقابة"),
        ["effective"] = ("Effective", "تاريخ السريان"),
        ["not_effective"] = ("Not yet effective", "غير سارية بعد"),
        ["page"] = ("Page", "صفحة"),
        ["of"] = ("of", "من"),
        ["classification"] = ("Classification", "التصنيف"),
        ["footnotes"] = ("Notes", "الحواشي"),
        ["st.draft"] = ("Draft", "مسودة"), ["st.in_review"] = ("In review", "قيد المراجعة"), ["st.approved"] = ("Approved", "معتمدة"),
        ["st.published"] = ("Published", "منشورة"), ["st.under_revision"] = ("Under revision", "قيد التعديل"), ["st.retired"] = ("Retired", "موقوفة"),
        ["st.archived"] = ("Archived", "مؤرشفة"),
        ["cls.public"] = ("Public", "عام"), ["cls.internal"] = ("Internal", "داخلي"), ["cls.confidential"] = ("Confidential", "سري"),
        ["cls.restricted"] = ("Restricted", "مقيد"),
    };

    public static string Get(string lang, string key) => T.TryGetValue(key, out var v) ? (lang == "ar" ? v.Ar : v.En) : key;

    public static string Date(string lang, DateOnly? d) => d is { } x
        ? x.ToString("d MMMM yyyy", lang == "ar" ? new System.Globalization.CultureInfo("ar-SA") { DateTimeFormat = { Calendar = new System.Globalization.GregorianCalendar() } }
            : System.Globalization.CultureInfo.GetCultureInfo("en-GB"))
        : Get(lang, "not_effective");
}

/// <summary>The PDF's HTML: body (with the diagonal watermark), header and footer for Gotenberg (Chromium).</summary>
public static class ExportHtml
{
    public static (string Body, string Header, string Footer) Compose(ExportModel m)
    {
        var dir = m.Lang == "ar" ? "rtl" : "ltr";
        var fonts = ExportFonts.FontFaceCss();
        var status = ExportText.Get(m.Lang, $"st.{m.Status}");
        var headerLine = string.Join(" · ", new[] { m.TenantName, m.Code, m.VersionLabel, status }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(E));
        var effective = $"{E(ExportText.Get(m.Lang, "effective"))}: {E(ExportText.Date(m.Lang, m.EffectiveDate))}";
        var mark = m.Watermark switch
        {
            Watermarks.Draft => ExportText.Get(m.Lang, "draft"),
            Watermarks.ControlledCopy => m.WatermarkText ?? ExportText.Get(m.Lang, "controlled_copy"),
            _ => null,
        };
        var body = Html.Document(m.Content, new Html.Options(m.Lang, id => m.Images.GetValueOrDefault(id)));
        var logo = m.Logo is { } l ? $"<img class=\"logo\" src=\"data:{m.LogoType};base64,{Convert.ToBase64String(l)}\" alt=\"\">" : "";
        var css = $$"""
            {{fonts}}
            @page { size: A4; } /* margins come from the renderer, leaving room for the running header and footer */
            html, body { margin: 0; padding: 0; }
            body { font-family: 'Figtree', 'Almarai', sans-serif; font-size: 11pt; line-height: 1.75; color: #0f172a; }
            body[dir=rtl] { font-family: 'Almarai', 'Figtree', sans-serif; }
            .id, .num, code { font-family: 'Source Code Pro', monospace; unicode-bidi: isolate; }
            .title { font-size: 20pt; font-weight: 700; margin: 0 0 4pt; line-height: 1.3; }
            .meta { color: #475569; font-size: 9.5pt; margin-bottom: 18pt; }
            h2 { font-size: 13.5pt; margin: 18pt 0 6pt; color: #0b1f3a; }
            h3, h4 { font-size: 11.5pt; margin: 12pt 0 4pt; }
            h2 .num { color: #0f766e; }
            p.clause { margin: 0 0 6pt; }
            p.clause .num { color: #0f766e; font-size: 9.5pt; margin-inline-end: 6pt; }
            .callout { background: #f1f5f9; border-inline-start: 3px solid #0f766e; padding: 6pt 10pt; margin: 8pt 0; border-radius: 4pt; }
            .callout-warning { border-inline-start-color: #b45309; }
            blockquote { border-inline-start: 3px solid #cbd5e1; margin: 8pt 0; padding-inline-start: 10pt; color: #334155; }
            table { border-collapse: collapse; width: 100%; margin: 8pt 0; }
            th, td { border: 1px solid #cbd5e1; padding: 4pt 6pt; text-align: start; vertical-align: top; }
            th { background: #f1f5f9; }
            img { max-width: 100%; }
            .footnotes { font-size: 9pt; color: #475569; border-top: 1px solid #e2e8f0; padding-top: 6pt; margin-top: 18pt; }
            .wm { position: fixed; top: 45%; inset-inline: 0; text-align: center; transform: rotate(-35deg); font-size: 96pt; font-weight: 700;
                  color: rgba(185, 28, 28, 0.10); letter-spacing: 6pt; z-index: -1; white-space: nowrap; }
            .wm.cc { color: rgba(15, 118, 110, 0.08); font-size: 52pt; }
            """;
        var wm = mark is null ? "" : $"<div class=\"wm{(m.Watermark == Watermarks.ControlledCopy ? " cc" : "")}\" aria-hidden=\"true\">{E(mark)}</div>";
        var html = $"""
            <!doctype html><html lang="{m.Lang}" dir="{dir}"><head><meta charset="utf-8"><title>{E(m.Code)}</title><style>{css}</style></head>
            <body dir="{dir}">{wm}<div class="title" dir="auto">{E(m.Title)}</div>
            <div class="meta"><span class="id">{E(m.Code)}</span> · {E(m.VersionLabel)} · {E(status)} · {effective}{(m.Classification is { } c ? $" · {E(ExportText.Get(m.Lang, $"cls.{c}"))}" : "")}</div>
            {body}</body></html>
            """;
        // Chromium drops the header/footer template's <html>/<body> and places its children in its own flex box, so everything
        // (direction, padding, the two rows) lives on one wrapper. The padding matches the page margins set by the renderer.
        var hf = $$"""
            {{fonts}}
            .hf { font-family: 'Figtree', 'Almarai', sans-serif; font-size: 8pt; color: #475569; width: 100%; padding: 0 0.75in; box-sizing: border-box;
                  display: flex; flex-direction: column; gap: 2pt; -webkit-print-color-adjust: exact; }
            .hf[dir=rtl] { font-family: 'Almarai', 'Figtree', sans-serif; }
            .row { display: flex; align-items: center; justify-content: space-between; gap: 8pt; }
            .logo { height: 14pt; }
            .id { font-family: 'Source Code Pro', monospace; unicode-bidi: isolate; }
            """;
        var header = $"""
            <!doctype html><html><head><meta charset="utf-8"><style>{hf}</style></head><body>
            <div class="hf" dir="{dir}"><div class="row"><span>{logo}</span><span>{headerLine}</span></div><div class="row"><span></span><span>{effective}</span></div></div>
            </body></html>
            """;
        var footer = $"""
            <!doctype html><html><head><meta charset="utf-8"><style>{hf}</style></head><body>
            <div class="hf" dir="{dir}"><div class="row"><span>{E(m.FooterText)}</span><span>{E(ExportText.Get(m.Lang, "page"))} <span class="pageNumber"></span> {E(ExportText.Get(m.Lang, "of"))} <span class="totalPages"></span></span></div></div>
            </body></html>
            """;
        return (html, header, footer);
    }

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
}
