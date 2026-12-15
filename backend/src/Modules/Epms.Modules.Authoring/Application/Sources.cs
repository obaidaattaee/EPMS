using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Authoring.Application;

public sealed record ConvertResult(string Html, IReadOnlyList<string> Warnings);
public sealed record PreviewResult(string? Url, string Status);

/// <summary>Uploaded Word/PDF as the authoritative source (AUT-02): text extraction for search, a PDF preview, and DOCX conversion.</summary>
internal static class SourceFiles
{
    public static bool IsSupported(string name) =>
        name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Content sniffing: a .docx must be a ZIP package and a .pdf must start with %PDF (a renamed .exe is refused).</summary>
    public static bool MatchesType(string name, ReadOnlySpan<byte> head) =>
        name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) ? head.StartsWith("PK"u8)
        : name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && head.StartsWith("%PDF"u8);

    /// <summary>Checks a clean source file's bytes against its extension.</summary>
    public static async Task SniffAsync(IFileService files, FileInfoDto f, CancellationToken ct)
    {
        if (f.Status != FileStatus.Clean) throw new EpmsProblemException(409, "file_not_ready");
        var (stream, name, _) = await files.OpenReadAsync(f.Id, ct);
        await using (stream)
        {
            var head = new byte[8];
            var read = await stream.ReadAtLeastAsync(head, head.Length, false, ct);
            if (!MatchesType(name, head.AsSpan(0, read))) throw new EpmsProblemException(422, "file_type_mismatch");
        }
    }

    public static async Task<string?> PreviewUrlAsync(IFileService files, FileInfoDto source, Guid? previewFileId, CancellationToken ct)
    {
        if (source.Status != FileStatus.Clean) return null;
        if (source.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return source.DownloadUrl;
        return previewFileId is { } p && await files.GetAsync(p, ct) is { Status: FileStatus.Clean } f ? f.DownloadUrl : null;
    }
}

/// <summary>Plain text and HTML out of Word/PDF files (search and "Convert to editable").</summary>
public interface ITextExtractor
{
    string Extract(string name, byte[] content);
    ConvertResult ToHtml(byte[] docx);
}

/// <summary>HTML → PDF and DOCX → PDF (Gotenberg: Chromium shapes Arabic correctly, NFR-LOC-01).</summary>
public interface IDocumentRenderer
{
    Task<byte[]> HtmlToPdfAsync(string html, string header, string footer, CancellationToken ct);
    Task<byte[]> DocxToPdfAsync(byte[] docx, string name, CancellationToken ct);
}

internal sealed class SourceService(AutDbContext db, IUnitOfWork uow, IFileService files, IDocumentRenderer renderer, ITextExtractor extractor,
    IDocumentIndexer indexer, AutAccess access, IVersionQueries versions, IAuditWriter audit, SettingsService settings, ILogger<SourceService> log)
{
    /// <summary>After the scan: extract the text (search) and render a .docx to PDF for the in-browser preview.</summary>
    public async Task ProcessAsync(Guid fileId, CancellationToken ct)
    {
        var variants = await db.Variants.Where(v => v.SourceFileId == fileId).ToListAsync(ct);
        if (variants.Count == 0) return;
        var (stream, name, _) = await files.OpenReadAsync(fileId, ct);
        byte[] bytes;
        await using (stream) { using var ms = new MemoryStream(); await stream.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
        var text = extractor.Extract(name, bytes);
        Guid? previewId = null;
        if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var pdf = await renderer.DocxToPdfAsync(bytes, name, ct);
                previewId = await files.StoreGeneratedAsync("aut", fileId.ToString(), Path.ChangeExtension(name, ".pdf"), "application/pdf", pdf, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                log.LogWarning(e, "Rendering the preview of source {FileId} failed", fileId);
            }
        }
        await uow.ExecuteAsync(async c =>
        {
            foreach (var v in await db.Variants.Where(v => v.SourceFileId == fileId).ToListAsync(c))
            {
                v.SourceText = text;
                v.SourcePreviewFileId = previewId ?? v.SourcePreviewFileId;
                v.WordCount = text.Split((char[])[' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            }
        }, ct);
        foreach (var d in variants.Select(v => v.DocumentId).Distinct()) await indexer.ReindexAsync(d, ct);
    }

    public async Task<PreviewResult> PreviewAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var (variant, _) = await VariantAsync(versionId, lang, false, ct);
        if (variant.SourceFileId is not { } fid || await files.GetAsync(fid, ct) is not { } f) throw new NotFoundException("no_source");
        return new PreviewResult(await SourceFiles.PreviewUrlAsync(files, f, variant.SourcePreviewFileId, ct), f.Status);
    }

    /// <summary>Replaces the authoritative file of an uploaded-source draft.</summary>
    public async Task ReplaceAsync(Guid versionId, string lang, Guid fileId, CancellationToken ct)
    {
        var (variant, code) = await VariantAsync(versionId, lang, true, ct);
        var f = await files.GetAsync(fileId, ct);
        if (f is null || f.OwnerModule != "aut") throw new ValidationFailedException(new Dictionary<string, string[]> { ["fileId"] = ["required"] });
        if (!SourceFiles.IsSupported(f.Name)) throw new EpmsProblemException(422, "unsupported_source");
        await SourceFiles.SniffAsync(files, f, ct);
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Variants.FirstAsync(x => x.Id == variant.Id, c);
            v.SourceFileId = f.Id; v.SourceMode = SourceModes.Uploaded; v.SourceText = null; v.SourcePreviewFileId = null; v.Etag++;
            audit.Record("aut.source.uploaded", "lib.document", code, after: new { file = f.Id, name = f.Name });
        }, ct);
        await ProcessAsync(f.Id, ct);
    }

    /// <summary>DOCX → HTML (best effort, with warnings). The editor loads the HTML and the draft switches to editor mode.</summary>
    public async Task<ConvertResult> ConvertAsync(Guid versionId, string lang, CancellationToken ct)
    {
        if (!(await settings.CurrentAsync(ct)).AllowDocxConvert) throw new EpmsProblemException(409, "conversion_disabled");
        var (variant, code) = await VariantAsync(versionId, lang, true, ct);
        if (variant.SourceFileId is not { } fid || await files.GetAsync(fid, ct) is not { Status: FileStatus.Clean } f
            || !f.Name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            throw new EpmsProblemException(409, "not_convertible");
        var (stream, _, _) = await files.OpenReadAsync(fid, ct);
        byte[] bytes;
        await using (stream) { using var ms = new MemoryStream(); await stream.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
        var result = extractor.ToHtml(bytes);
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Variants.FirstAsync(x => x.Id == variant.Id, c);
            v.SourceMode = SourceModes.Editor; v.Etag++;
            audit.Record("aut.source.converted", "lib.document", code, after: new { file = fid, warnings = result.Warnings.Count });
        }, ct);
        return result;
    }

    private async Task<(ContentVariant Variant, string Code)> VariantAsync(Guid versionId, string lang, bool edit, CancellationToken ct)
    {
        var ver = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = edit ? await access.EditableAsync(ver.DocumentId, ver, ct) : await access.ViewableAsync(ver.DocumentId, ver, ct);
        var v = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == versionId && x.Language == lang, ct)
            ?? await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == versionId && x.IsMaster, ct)
            ?? throw new NotFoundException("no_variant");
        return (v, d.Code);
    }
}

/// <summary>Kernel.FileScanned for files owned by "aut": process uploaded sources and read attachment text once they are clean.</summary>
internal sealed class SourceScannedHandler(SourceService sources, AttachmentTextService attachments) : IIntegrationEventHandler<FileScanned>
{
    public async Task HandleAsync(FileScanned e, CancellationToken ct)
    {
        if (e.OwnerModule != "aut") return;
        await sources.ProcessAsync(e.FileId, ct);
        await attachments.ProcessAsync(e.FileId, ct);
    }
}
