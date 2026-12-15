using System.Text;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>Extracted attachment text as search content (G-M03-1, LIB-05).</summary>
internal static class AttachmentTexts
{
    public static async Task<IReadOnlyList<PublishedAttachment>> OfVersionAsync(AutDbContext db, Guid versionId, CancellationToken ct) =>
        (await db.Attachments.AsNoTracking().Where(a => a.VersionId == versionId && a.ExtractedText != null && a.ExtractedText != "")
            .OrderBy(a => a.Sort).ThenBy(a => a.AddedAt).ToListAsync(ct))
        .Select(a => new PublishedAttachment(a.FileId, a.FileName ?? a.TitleEn ?? a.TitleAr ?? "attachment", a.ExtractedText!)).ToList();

    /// <summary>Text of a Word, PDF or plain-text file; empty for anything else (images, spreadsheets) and for unreadable files.</summary>
    public static string Extract(ITextExtractor extractor, string name, byte[] bytes) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".docx" or ".pdf" => extractor.Extract(name, bytes),
            ".txt" or ".md" => PlainText(bytes),
            _ => "",
        };

    /// <summary>Same cap as the Word/PDF extractor: at most MaxChars characters, decoding only the bytes needed for them.</summary>
    internal const int MaxChars = 1_000_000;
    internal static string PlainText(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, MaxChars * 4));
        return text.Length > MaxChars ? text[..MaxChars] : text;
    }
}

/// <summary>
/// Reads the text of a draft's attachments once their file is clean (after the scan, or at once when the file was already clean when attached)
/// and re-indexes the document. Versions that left the draft state are content-locked (SDC-04) and keep what they had.
/// </summary>
internal sealed class AttachmentTextService(AutDbContext db, IUnitOfWork uow, IFileService files, ITextExtractor extractor, IVersionQueries versions,
    IDocumentIndexer indexer)
{
    public async Task ProcessAsync(Guid fileId, CancellationToken ct)
    {
        var pending = await db.Attachments.AsNoTracking().Where(a => a.FileId == fileId && a.ExtractedText == null).ToListAsync(ct);
        var open = new List<(Guid AttachmentId, Guid DocumentId)>();
        foreach (var a in pending)
            if (await versions.GetAsync(a.VersionId, ct) is { IsDraft: true } v) open.Add((a.Id, v.DocumentId));
        if (open.Count == 0) return;
        var f = await files.GetAsync(fileId, ct);
        if (f is not { Status: FileStatus.Clean }) return;
        var (stream, name, _) = await files.OpenReadAsync(fileId, ct);
        byte[] bytes;
        await using (stream) { using var ms = new MemoryStream(); await stream.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
        var text = AttachmentTexts.Extract(extractor, name, bytes);
        var ids = open.Select(o => o.AttachmentId).ToList();
        await uow.ExecuteAsync(async c =>
        {
            foreach (var a in await db.Attachments.Where(x => ids.Contains(x.Id)).ToListAsync(c)) { a.FileName = name; a.ExtractedText = text; }
            await db.SaveChangesAsync(c);
        }, ct);
        foreach (var d in open.Select(o => o.DocumentId).Distinct()) await indexer.ReindexAsync(d, ct);
    }
}
