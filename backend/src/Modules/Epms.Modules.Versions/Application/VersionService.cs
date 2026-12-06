using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Versions.Application;

internal sealed class VersionService(VerDbContext db, IUnitOfWork uow, IOutbox outbox, IClock clock) : IVersionQueries, IVersionCommands
{
    private static DocumentVersionInfo Map(DocumentVersion v) => new(v.Id, v.DocumentId, v.Status, v.ProvisionalLabel, v.BasedOnVersionId, v.BasedOnLabel,
        v.AuthorId, v.CoAuthorIds, v.Editors, v.CreatedAt, v.LastSavedAt, v.Version);

    public async Task<DocumentVersionInfo?> GetAsync(Guid versionId, CancellationToken ct) =>
        await db.Versions.AsNoTracking().Where(v => v.Id == versionId).Select(v => Map(v)).FirstOrDefaultAsync(ct);

    public async Task<DocumentVersionInfo?> GetDraftAsync(Guid documentId, CancellationToken ct) =>
        await db.Versions.AsNoTracking().Where(v => v.DocumentId == documentId && v.Status == VersionStatuses.Draft).Select(v => Map(v)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<DocumentVersionInfo>> ListAsync(Guid documentId, CancellationToken ct) =>
        await db.Versions.AsNoTracking().Where(v => v.DocumentId == documentId).OrderByDescending(v => v.CreatedAt).Select(v => Map(v)).ToListAsync(ct);

    public async Task<DocumentVersionInfo> CreateDraftAsync(Guid documentId, Guid authorId, string? currentLabel, Guid? basedOnVersionId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            if (await db.Versions.AnyAsync(v => v.DocumentId == documentId && v.Status == VersionStatuses.Draft, c))
                throw new EpmsProblemException(409, "draft_exists");
            var v = new DocumentVersion
            {
                Id = Guid.CreateVersion7(), DocumentId = documentId, ProvisionalLabel = $"v{ProvisionalLabels.Next(currentLabel)} draft",
                BasedOnVersionId = basedOnVersionId, BasedOnLabel = string.IsNullOrWhiteSpace(currentLabel) ? null : currentLabel, AuthorId = authorId,
                CreatedAt = clock.UtcNow,
            };
            db.Versions.Add(v);
            outbox.Publish(new VersionCreated(v.Id, documentId, v.ProvisionalLabel, basedOnVersionId));
            return Map(v);
        }, ct);

    public async Task<IReadOnlyList<Guid>> RecordEditorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, DateTimeOffset savedAt, CancellationToken ct) =>
        await uow.ExecuteAsync<IReadOnlyList<Guid>>(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException();
            var added = userIds.Where(u => !v.Editors.Contains(u)).Distinct().ToList();
            if (added.Count > 0) v.Editors = [.. v.Editors, .. added];
            v.LastSavedAt = savedAt;
            return added;
        }, ct);

    public async Task SetCoAuthorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException();
            if (v.Status != VersionStatuses.Draft) throw new EpmsProblemException(409, "version_locked");
            v.CoAuthorIds = userIds.Where(u => u != v.AuthorId).Distinct().ToList();
            v.Version++;
        }, ct);
}
