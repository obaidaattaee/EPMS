using System.Text.Json.Nodes;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>M05's port onto the content store: clause projections, the canonical snapshot that is hashed, and the copy used by restore.</summary>
internal sealed class VersionContentSource(AutDbContext db, IUnitOfWork uow, IClock clock, IFileService files) : IVersionContentSource
{
    public async Task<IReadOnlyList<VersionClause>> GetClausesAsync(Guid versionId, string language, CancellationToken ct)
    {
        var variants = await db.Variants.AsNoTracking().Where(v => v.VersionId == versionId)
            .Select(v => new { v.Id, v.Language, v.IsMaster }).ToListAsync(ct);
        var variant = variants.FirstOrDefault(v => v.Language == language) ?? variants.OrderByDescending(v => v.IsMaster).FirstOrDefault();
        if (variant is null) return [];
        return await db.Clauses.AsNoTracking().Where(c => c.VariantId == variant.Id).OrderBy(c => c.Order)
            .Select(c => new VersionClause(c.StableKey, c.Number, c.TextPlain, c.IsHeading, c.SectionKey, c.Order)).ToListAsync(ct);
    }

    public async Task<VersionContentSnapshot> GetSnapshotAsync(Guid versionId, CancellationToken ct)
    {
        var variants = await db.Variants.AsNoTracking().Where(v => v.VersionId == versionId).ToListAsync(ct);
        var list = new List<VariantSnapshot>();
        foreach (var v in variants)
        {
            // Comment anchors are review furniture, not content: they never change the hash.
            var content = ContentModel.WithoutComments(JsonNode.Parse(v.ContentJson)!.AsObject()).ToJsonString();
            var sourceSha = v.SourceFileId is { } f ? (await files.GetAsync(f, ct))?.Sha256 ?? $"file:{f}" : null;
            list.Add(new VariantSnapshot(v.Language, v.IsMaster, content, v.SourceMode, sourceSha, v.SourceText));
        }
        var attachments = new List<AttachmentSnapshot>();
        foreach (var a in await db.Attachments.AsNoTracking().Where(a => a.VersionId == versionId).OrderBy(a => a.Sort).ToListAsync(ct))
            attachments.Add(new AttachmentSnapshot(a.FileId, (await files.GetAsync(a.FileId, ct))?.Sha256));
        return new VersionContentSnapshot(list, attachments);
    }

    public async Task<IReadOnlyList<string>> GetLanguagesAsync(Guid versionId, CancellationToken ct) =>
        await db.Variants.AsNoTracking().Where(v => v.VersionId == versionId).OrderByDescending(v => v.IsMaster).ThenBy(v => v.Language)
            .Select(v => v.Language).ToListAsync(ct);

    public Task CopyAsync(Guid fromVersionId, Guid toVersionId, Guid documentId, CancellationToken ct) =>
        ContentCopy.CopyAsync(db, uow, clock, fromVersionId, toVersionId, documentId, ct);

    public async Task<IReadOnlyList<PublishedAttachment>> GetSourceTextsAsync(Guid versionId, CancellationToken ct) =>
        [
            .. (await db.Variants.AsNoTracking().Where(v => v.VersionId == versionId && v.SourceFileId != null && v.SourceText != null)
                .OrderBy(v => v.Language).ToListAsync(ct))
                .Select(v => new PublishedAttachment(v.SourceFileId!.Value, $"source.{v.Language}", v.SourceText!)),
            .. await AttachmentTexts.OfVersionAsync(db, versionId, ct),
        ];
}
