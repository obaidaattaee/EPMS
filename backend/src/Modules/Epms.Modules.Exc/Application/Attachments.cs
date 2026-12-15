using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Kernel.Time;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

public sealed record ExcAttachmentView(Guid FileId, string Name, string ContentType, long Size, Guid AddedBy, DateTimeOffset AddedAt, bool CanRemove);
public sealed record AttachRequest(Guid? FileId);

/// <summary>
/// Supporting evidence on an exception (M14 §4 `exception_attachment`, SDC-12). The requester adds and removes files while the request is a draft
/// or pending, from uploads of their own that passed the malware scan (kernel file service, owner module `exc`). Everyone who can see the
/// exception (requester, approvers on its route, document owner, exc.view all) can download them. Each change is audited.
/// </summary>
internal sealed class ExceptionAttachments(ExcDbContext db, IUnitOfWork uow, ExcAccess access, IFileService files, IApprovalReader reader,
    IAuditWriter audit, IClock clock)
{
    public const string OwnerModule = "exc";
    public const int MaxPerException = 10;

    /// <summary>The requester changes evidence until a decision is made.</summary>
    public static bool Editable(string status) => status is ExceptionStatuses.Draft or ExceptionStatuses.Pending;

    public async Task<IReadOnlyList<ExcAttachmentView>> ListAsync(ExceptionRecord e, CancellationToken ct)
    {
        var rows = await db.Attachments.AsNoTracking().Where(a => a.ExceptionId == e.Id).OrderBy(a => a.AddedAt).ToListAsync(ct);
        var canRemove = e.RequesterId == access.MeOrNull && Editable(e.Status);
        var list = new List<ExcAttachmentView>(rows.Count);
        foreach (var a in rows)
        {
            if (await files.GetAsync(a.FileId, ct) is not { } f) continue; // purged with the file (retention)
            list.Add(new ExcAttachmentView(a.FileId, f.Name, f.ContentType, f.Size, a.AddedBy, a.AddedAt, canRemove));
        }
        return list;
    }

    public Task<ExcAttachmentView> AddAsync(Guid exceptionId, AttachRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var e = await OwnAsync(exceptionId, c);
            if (r.FileId is not { } fileId) throw new ValidationFailedException(new Dictionary<string, string[]> { ["fileId"] = ["required"] });
            // Only the caller's own upload to this module, and only once it is clean (a file id alone never grants anything).
            var f = await files.GetOwnUploadAsync(fileId, c);
            if (f is null || f.OwnerModule != OwnerModule) throw new NotFoundException("file_not_found");
            if (f.Status != FileStatus.Clean) throw new EpmsProblemException(422, f.Status == FileStatus.Rejected ? "file_rejected" : "file_not_scanned");
            if (await db.Attachments.AnyAsync(a => a.FileId == fileId, c)) throw new ConflictException("file_already_attached");
            if (await db.Attachments.CountAsync(a => a.ExceptionId == e.Id, c) >= MaxPerException) throw new EpmsProblemException(422, "too_many_attachments");
            var row = new ExceptionAttachment { ExceptionId = e.Id, FileId = fileId, AddedBy = access.Me, AddedAt = clock.UtcNow };
            db.Attachments.Add(row);
            await db.SaveChangesAsync(c);
            audit.Record("exception.attachment_added", "exception", e.Code, null, new { fileId, f.Name, f.Size });
            return new ExcAttachmentView(fileId, f.Name, f.ContentType, f.Size, row.AddedBy, row.AddedAt, true);
        }, ct);

    public Task RemoveAsync(Guid exceptionId, Guid fileId, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var e = await OwnAsync(exceptionId, c);
            var row = await db.Attachments.FirstOrDefaultAsync(a => a.ExceptionId == e.Id && a.FileId == fileId, c) ?? throw new NotFoundException("attachment_not_found");
            db.Attachments.Remove(row);
            await db.SaveChangesAsync(c);
            audit.Record("exception.attachment_removed", "exception", e.Code, new { fileId }, null);
        }, ct);

    /// <summary>The file of an attachment, for anyone who may see the exception (the same rule as its detail page; others get 404).</summary>
    public async Task<(Stream Content, string Name, string ContentType)> OpenAsync(string codeOrId, Guid fileId, CancellationToken ct)
    {
        var e = await db.Exceptions.AsNoTracking().FirstOrDefaultAsync(x => x.Code == codeOrId || x.Id.ToString() == codeOrId, ct)
            ?? throw new NotFoundException("exception_not_found");
        var me = access.Me;
        if (!access.SeesAll && e.RequesterId != me && e.DocumentOwnerId != me)
        {
            var route = e.WorkflowInstanceId is { } wf ? await reader.RouteAsync(wf, ct) : [];
            if (!route.Any(s => s.Tasks.Any(t => t.AssigneeId == me || t.DelegatedFrom == me))) throw new NotFoundException("exception_not_found");
        }
        if (!await db.Attachments.AsNoTracking().AnyAsync(a => a.ExceptionId == e.Id && a.FileId == fileId, ct)) throw new NotFoundException("attachment_not_found");
        return await files.OpenReadAsync(fileId, ct);
    }

    private async Task<ExceptionRecord> OwnAsync(Guid id, CancellationToken ct)
    {
        var e = await db.Exceptions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("exception_not_found");
        if (e.RequesterId != access.Me) throw new NotFoundException("exception_not_found");
        if (!Editable(e.Status)) throw new ConflictException("invalid_transition");
        return e;
    }
}
