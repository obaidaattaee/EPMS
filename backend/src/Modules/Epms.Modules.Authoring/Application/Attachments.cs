using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

public sealed record AttachmentDto(Guid Id, Guid FileId, string Name, string? TitleEn, string? TitleAr, string Kind, long Size, string ContentType,
    string Status, string? DownloadUrl, string? RejectReason, DateTimeOffset AddedAt);
public sealed record AddAttachmentRequest(Guid? FileId, string? TitleEn, string? TitleAr, string? Kind);
public sealed record PatchAttachmentRequest(string? TitleEn, string? TitleAr, string? Kind, int? Sort);

/// <summary>Attachments per draft (AUT-06): uploaded through the kernel flow, scanned, and downloadable only once clean.</summary>
internal sealed class AttachmentService(AutDbContext db, IUnitOfWork uow, AutAccess access, IVersionQueries versions, IFileService files,
    SettingsService settings, IAuditWriter audit, IOutbox outbox, IClock clock, AttachmentTextService texts) : IAttachmentReader
{
    public async Task<IReadOnlyList<AttachmentDto>> ListForUserAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        await access.ViewableAsync(v.DocumentId, v, ct);
        return await DtosAsync(versionId, ct);
    }

    private async Task<IReadOnlyList<AttachmentDto>> DtosAsync(Guid versionId, CancellationToken ct)
    {
        var list = await db.Attachments.AsNoTracking().Where(a => a.VersionId == versionId).OrderBy(a => a.Sort).ThenBy(a => a.AddedAt).ToListAsync(ct);
        var result = new List<AttachmentDto>(list.Count);
        foreach (var a in list)
        {
            var f = await files.GetAsync(a.FileId, ct);
            if (f is null) continue;
            // A download link only for clean files (never offered while scanning or after a rejection).
            result.Add(new AttachmentDto(a.Id, a.FileId, f.Name, a.TitleEn, a.TitleAr, a.Kind, f.Size, f.ContentType, f.Status,
                f.Status == FileStatus.Clean ? f.DownloadUrl : null, f.RejectReason, a.AddedAt));
        }
        return result;
    }

    public async Task<AttachmentDto> AddAsync(Guid versionId, AddAttachmentRequest r, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = await access.EditableAsync(v.DocumentId, v, ct);
        var f = r.FileId is { } fid ? await files.GetAsync(fid, ct) : null;
        if (f is null || f.OwnerModule != "aut") throw new ValidationFailedException(new Dictionary<string, string[]> { ["fileId"] = ["required"] });
        var max = (await settings.CurrentAsync(ct)).MaxAttachmentMb;
        if (f.Size > max * 1024L * 1024L) throw new EpmsProblemException(413, "file_too_large", detail: $"{max} MB");
        var kind = r.Kind ?? "other";
        if (!AttachmentKinds.All.Contains(kind)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["kind"] = ["unknown"] });
        if (await db.Attachments.AnyAsync(a => a.VersionId == versionId && a.FileId == f.Id, ct)) throw new ConflictException("duplicate_attachment");
        var a = new Attachment
        {
            Id = Guid.CreateVersion7(), VersionId = versionId, FileId = f.Id, TitleEn = Trim(r.TitleEn), TitleAr = Trim(r.TitleAr), Kind = kind,
            Sort = await db.Attachments.CountAsync(x => x.VersionId == versionId, ct), AddedBy = access.Me, AddedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(_ =>
        {
            db.Attachments.Add(a);
            audit.Record("aut.attachment.added", "lib.document", d.Code, after: new { file = f.Id, name = f.Name, kind });
            outbox.Publish(new AttachmentAdded(versionId, a.Id, f.Id));
            return Task.CompletedTask;
        }, ct);
        // Already scanned (attached after the upload finished): read its text for search now; otherwise the scan event does it.
        if (f.Status == FileStatus.Clean) await texts.ProcessAsync(f.Id, ct);
        return (await DtosAsync(versionId, ct)).First(x => x.Id == a.Id);
    }

    public async Task<AttachmentDto> PatchAsync(Guid attachmentId, PatchAttachmentRequest r, CancellationToken ct)
    {
        var (a, _) = await EditableAsync(attachmentId, ct);
        if (r.Kind is { } k && !AttachmentKinds.All.Contains(k)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["kind"] = ["unknown"] });
        await uow.ExecuteAsync(async c =>
        {
            var x = await db.Attachments.FirstAsync(y => y.Id == a.Id, c);
            if (r.TitleEn is not null) x.TitleEn = Trim(r.TitleEn);
            if (r.TitleAr is not null) x.TitleAr = Trim(r.TitleAr);
            if (r.Kind is not null) x.Kind = r.Kind;
            if (r.Sort is { } s) x.Sort = s;
        }, ct);
        return (await DtosAsync(a.VersionId, ct)).First(x => x.Id == a.Id);
    }

    public async Task RemoveAsync(Guid attachmentId, CancellationToken ct)
    {
        var (a, code) = await EditableAsync(attachmentId, ct);
        await uow.ExecuteAsync(async c =>
        {
            db.Attachments.Remove(await db.Attachments.FirstAsync(x => x.Id == a.Id, c));
            audit.Record("aut.attachment.removed", "lib.document", code, after: new { file = a.FileId });
            outbox.Publish(new AttachmentRemoved(a.VersionId, a.Id, a.FileId));
        }, ct);
    }

    private async Task<(Attachment, string)> EditableAsync(Guid attachmentId, CancellationToken ct)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId, ct) ?? throw new NotFoundException();
        var v = await versions.GetAsync(a.VersionId, ct) ?? throw new NotFoundException();
        var d = await access.EditableAsync(v.DocumentId, v, ct);
        return (a, d.Code);
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ── IAttachmentReader (trusted callers check visibility themselves) ──────────────────────────────────────────

    public async Task<IReadOnlyList<AttachmentInfo>> ListAsync(Guid versionId, CancellationToken ct) =>
        (await DtosAsync(versionId, ct)).Select(a => new AttachmentInfo(a.Id, versionId, a.FileId, a.Name, a.TitleEn, a.TitleAr, a.Kind, a.Size, a.ContentType, a.Status)).ToList();

    public async Task<string?> SignedUrlAsync(Guid attachmentId, CancellationToken ct)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId, ct);
        return a is null ? null : await files.GetAsync(a.FileId, ct) is { Status: FileStatus.Clean } f ? f.DownloadUrl : null;
    }
}
