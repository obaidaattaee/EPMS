using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Versions.Application;

/// <summary>Seed and migration path for historical versions: each step is saved on its own so the database transition guard checks it.</summary>
internal sealed class VersionSeeding(VerDbContext db, IUnitOfWork uow, IVersionContentSource content) : IVersionSeeding
{
    public async Task<DocumentVersionInfo> FreezeAsync(Guid versionId, SeedVersionSpec spec, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException("version_not_found");
            if (v.Status != VersionStatuses.Draft) throw new EpmsProblemException(409, "invalid_version_transition");
            var number = VersionNumbering.Parse(spec.Label) ?? throw new EpmsProblemException(422, "invalid_label");
            v.ChangeClass = spec.ChangeClass;
            v.ChangeSummaryEn = spec.SummaryEn; v.ChangeSummaryAr = spec.SummaryAr;
            v.WhatChangedEn = spec.WhatChangedEn; v.WhatChangedAr = spec.WhatChangedAr;
            v.WhatChangedAiInteractionId = spec.WhatChangedAiInteractionId; v.WhatChangedConfirmedBy = spec.WhatChangedConfirmedBy;
            (v.Major, v.Minor) = number;
            v.Label = $"{number.Major}.{number.Minor}";
            v.ContentHash = VersionHash.Compute(await content.GetSnapshotAsync(v.Id, c), v.ChangeClass);
            v.HashAlgo = VersionHash.Algorithm;
            v.Status = VersionStatuses.InReview; v.SubmitCount = 1; v.SubmittedAt = spec.At.AddDays(-7);
            if (v.Editors.Count == 0) v.Editors = [v.AuthorId];
            v.CreatedAt = spec.At.AddDays(-14); v.LastSavedAt = spec.At.AddDays(-7);
            await db.SaveChangesAsync(c);
            await WalkAsync(v, spec.Status, spec.At, spec.ViaRetired, c);
            return VersionService.Map(v);
        }, ct);

    public async Task<DocumentVersionInfo> MoveAsync(Guid versionId, string status, DateTimeOffset at, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException("version_not_found");
            await WalkAsync(v, status, at, false, c);
            return VersionService.Map(v);
        }, ct);

    private async Task WalkAsync(DocumentVersion v, string target, DateTimeOffset at, bool viaRetired, CancellationToken ct)
    {
        while (v.Status != target)
        {
            switch (v.Status)
            {
                case VersionStatuses.InReview:
                    v.Status = VersionStatuses.Approved; v.ApprovedAt = at.AddDays(-2); v.ApprovalRecordId = Guid.CreateVersion7();
                    break;
                case VersionStatuses.Approved:
                    var previous = await db.Versions.FirstOrDefaultAsync(x => x.DocumentId == v.DocumentId && x.Status == VersionStatuses.Published && x.Id != v.Id, ct);
                    if (previous is not null)
                    {
                        previous.Status = VersionStatuses.Superseded; previous.SupersededAt = at;
                        await db.SaveChangesAsync(ct);
                    }
                    v.EffectiveDate = DateOnly.FromDateTime(at.UtcDateTime);
                    v.Status = VersionStatuses.Published; v.PublishedAt = at;
                    break;
                case VersionStatuses.Published:
                    if (viaRetired || target == VersionStatuses.Retired) { v.Status = VersionStatuses.Retired; v.RetiredAt = at; }
                    else { v.Status = VersionStatuses.Superseded; v.SupersededAt = at; }
                    break;
                case VersionStatuses.Superseded or VersionStatuses.Retired:
                    v.Status = VersionStatuses.Archived; v.ArchivedAt = at;
                    break;
                default:
                    throw new EpmsProblemException(409, "invalid_version_transition", detail: $"{v.Status} → {target}");
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
