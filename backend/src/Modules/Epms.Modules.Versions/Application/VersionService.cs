using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Epms.Modules.Versions.Application;

/// <summary>Version records, change info and the state machine (VER-01, VER-02, VER-04, SRS §6.3).</summary>
internal sealed class VersionService(VerDbContext db, IUnitOfWork uow, IOutbox outbox, IClock clock, IAuditWriter audit,
    IVersionContentSource content, ICurrentUser me, ITenantContext tenant, IServiceProvider services, IServiceScopeFactory scopes, ILogger<VersionService> log)
    : IVersionQueries, IVersionCommands, IVersionLifecycle
{
    // Resolved on use: Lib's document service indexes drafts through IVersionQueries, so a constructor dependency would be a cycle.
    private IDocumentCatalogue docs => services.GetRequiredService<IDocumentCatalogue>();
    private IDocumentLifecycle lifecycle => services.GetRequiredService<IDocumentLifecycle>();

    internal static DocumentVersionInfo Map(DocumentVersion v) => new(v.Id, v.DocumentId, v.Status, v.ProvisionalLabel, v.BasedOnVersionId, v.BasedOnLabel,
        v.AuthorId, v.CoAuthorIds, v.Editors, v.CreatedAt, v.LastSavedAt, v.Version)
    {
        Label = v.Label, ChangeClass = v.ChangeClass, ChangeSummaryEn = v.ChangeSummaryEn, ChangeSummaryAr = v.ChangeSummaryAr,
        WhatChangedEn = v.WhatChangedEn, WhatChangedAr = v.WhatChangedAr, WhatChangedAiSourced = v.WhatChangedAiInteractionId is not null,
        WhatChangedConfirmed = v.WhatChangedConfirmedBy is not null, RestoredFromVersionId = v.RestoredFromVersionId,
        ContentHash = v.ContentHash is { } h ? VersionHash.Hex(h) : null, ApprovalRecordId = v.ApprovalRecordId, SubmitCount = v.SubmitCount,
        SubmittedAt = v.SubmittedAt, ApprovedAt = v.ApprovedAt, PublishedAt = v.PublishedAt, EffectiveDate = v.EffectiveDate,
        SupersededAt = v.SupersededAt, RetiredAt = v.RetiredAt, ArchivedAt = v.ArchivedAt, PurgedAt = v.PurgedAt,
    };

    // ── Queries ─────────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<DocumentVersionInfo?> GetAsync(Guid versionId, CancellationToken ct) =>
        await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == versionId, ct) is { } v ? Map(v) : null;

    public async Task<DocumentVersionInfo?> GetDraftAsync(Guid documentId, CancellationToken ct) =>
        await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.DocumentId == documentId && v.Status == VersionStatuses.Draft, ct) is { } v ? Map(v) : null;

    public async Task<DocumentVersionInfo?> GetPublishedAsync(Guid documentId, CancellationToken ct) =>
        await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.DocumentId == documentId && v.Status == VersionStatuses.Published, ct) is { } v ? Map(v) : null;

    public async Task<IReadOnlyList<DocumentVersionInfo>> ListByStatusAsync(string status, CancellationToken ct) =>
        (await db.Versions.AsNoTracking().Where(v => v.Status == status).OrderBy(v => v.ApprovedAt ?? v.CreatedAt).ToListAsync(ct)).Select(Map).ToList();

    public async Task<IReadOnlyList<DocumentVersionInfo>> ListAsync(Guid documentId, CancellationToken ct) =>
        (await db.Versions.AsNoTracking().Where(v => v.DocumentId == documentId).ToListAsync(ct))
            .OrderByDescending(v => v.Major ?? int.MaxValue).ThenByDescending(v => v.Minor ?? int.MaxValue).ThenByDescending(v => v.CreatedAt)
            .Select(Map).ToList();

    public async Task<IReadOnlyList<Guid>> GetEditorsAsync(Guid versionId, CancellationToken ct) =>
        (await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == versionId, ct) ?? throw new NotFoundException("version_not_found")).Editors;

    // ── Commands ────────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<DocumentVersionInfo> CreateDraftAsync(Guid documentId, Guid authorId, string? currentLabel, Guid? basedOnVersionId, CancellationToken ct) =>
        await CreateAsync(documentId, authorId, currentLabel, basedOnVersionId, null, ct);

    internal Task<DocumentVersionInfo> CreateRestoredAsync(Guid documentId, Guid authorId, string? currentLabel, Guid restoredFrom, CancellationToken ct) =>
        CreateAsync(documentId, authorId, currentLabel, null, restoredFrom, ct);

    private async Task<DocumentVersionInfo> CreateAsync(Guid documentId, Guid authorId, string? currentLabel, Guid? basedOnVersionId, Guid? restoredFrom,
        CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            if (await db.Versions.AnyAsync(v => v.DocumentId == documentId && (v.Status == VersionStatuses.Draft || v.Status == VersionStatuses.InReview), c))
                throw new EpmsProblemException(409, "draft_exists");
            // A revision starts from the version in force unless the caller says otherwise.
            var published = await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.DocumentId == documentId && v.Status == VersionStatuses.Published, c);
            var v = new DocumentVersion
            {
                Id = Guid.CreateVersion7(), DocumentId = documentId, ProvisionalLabel = $"v{ProvisionalLabels.Next(published?.Label ?? currentLabel)} draft",
                BasedOnVersionId = basedOnVersionId ?? published?.Id, BasedOnLabel = published?.Label ?? (string.IsNullOrWhiteSpace(currentLabel) ? null : currentLabel),
                AuthorId = authorId, CreatedAt = clock.UtcNow, RestoredFromVersionId = restoredFrom,
            };
            db.Versions.Add(v);
            outbox.Publish(new VersionCreated(v.Id, documentId, v.ProvisionalLabel, v.BasedOnVersionId, restoredFrom));
            return Map(v);
        }, ct);

    public async Task<IReadOnlyList<Guid>> RecordEditorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, DateTimeOffset savedAt, CancellationToken ct) =>
        await uow.ExecuteAsync<IReadOnlyList<Guid>>(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException();
            if (v.Status != VersionStatuses.Draft) throw new EpmsProblemException(409, "version_locked");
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

    public async Task<DocumentVersionInfo> SetChangeInfoAsync(Guid versionId, ChangeInfo info, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException("version_not_found");
            if (v.Status != VersionStatuses.Draft) throw new EpmsProblemException(409, "version_locked");
            var errors = new Dictionary<string, string[]>();
            if (info.ChangeClass is not null && !ChangeClasses.IsValid(info.ChangeClass)) errors["changeClass"] = ["invalid"];
            foreach (var (k, s) in new[] { ("summaryEn", info.SummaryEn), ("summaryAr", info.SummaryAr), ("whatChangedEn", info.WhatChangedEn), ("whatChangedAr", info.WhatChangedAr) })
                if (s is { Length: > 2000 }) errors[k] = ["too_long"];
            if (errors.Count > 0) throw new ValidationFailedException(errors);
            var before = new { v.ChangeClass, v.ChangeSummaryEn, v.ChangeSummaryAr, v.WhatChangedEn, v.WhatChangedAr };
            v.ChangeClass = info.ChangeClass;
            v.ChangeSummaryEn = Trim(info.SummaryEn); v.ChangeSummaryAr = Trim(info.SummaryAr);
            var whatChanged = (Trim(info.WhatChangedEn), Trim(info.WhatChangedAr));
            // Editing the note by hand after an AI draft keeps the AI origin; the author confirms the final text (VER-07).
            if (whatChanged != (v.WhatChangedEn, v.WhatChangedAr) || (!string.IsNullOrWhiteSpace(info.WhatChangedAiInteractionId) && info.WhatChangedAiInteractionId != v.WhatChangedAiInteractionId))
                v.WhatChangedConfirmedBy = null;
            (v.WhatChangedEn, v.WhatChangedAr) = whatChanged;
            v.WhatChangedAiInteractionId = string.IsNullOrWhiteSpace(info.WhatChangedAiInteractionId) ? v.WhatChangedAiInteractionId : info.WhatChangedAiInteractionId;
            if (info.WhatChangedConfirmed && v.WhatChangedAiInteractionId is not null) v.WhatChangedConfirmedBy = CurrentUser();
            v.Version++;
            var d = await docs.GetAsync(v.DocumentId, c);
            audit.Record("ver.change_info.set", "lib.document", d?.Code ?? v.DocumentId.ToString(), before,
                new { version = v.Id, v.ChangeClass, v.ChangeSummaryEn, v.ChangeSummaryAr, v.WhatChangedEn, v.WhatChangedAr, aiSourced = v.WhatChangedAiInteractionId is not null, confirmed = v.WhatChangedConfirmedBy is not null });
            outbox.Publish(new VersionChangeInfoSet(v.Id, v.DocumentId, v.ChangeClass));
            return Map(v);
        }, ct);

    private Guid CurrentUser() => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ── Lifecycle (called in-process by M08, M09, M13) ─────────────────────────────────────────────────────────────

    private async Task<DocumentVersion> LoadForMoveAsync(Guid versionId, string to, CancellationToken ct)
    {
        var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, ct) ?? throw new NotFoundException("version_not_found");
        if (!VersionStatuses.CanMove(v.Status, to)) throw new EpmsProblemException(409, "invalid_version_transition", detail: $"{v.Status} → {to}");
        return v;
    }

    public async Task<DocumentVersionInfo> SubmitAsync(Guid versionId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await LoadForMoveAsync(versionId, VersionStatuses.InReview, c);
            var d = await docs.GetAsync(v.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            if (!ChangeClasses.IsValid(v.ChangeClass)) throw new EpmsProblemException(422, "change_class_required");
            var masterSummary = d.MasterLanguage == "ar" ? v.ChangeSummaryAr : v.ChangeSummaryEn;
            if (string.IsNullOrWhiteSpace(masterSummary)) throw new EpmsProblemException(422, "change_summary_required");
            if (v.WhatChangedAiInteractionId is not null && v.WhatChangedConfirmedBy is null) throw new EpmsProblemException(422, "what_changed_unconfirmed");

            // The number counts from the version this draft was based on (the one in force when it started).
            var basePublished = v.BasedOnVersionId is { } b
                ? await db.Versions.AsNoTracking().Where(x => x.Id == b).Select(x => new { x.Major, x.Minor }).FirstOrDefaultAsync(c)
                : null;
            var number = VersionNumbering.Next(v.ChangeClass!, basePublished is { Major: { } mj, Minor: { } mn } ? (mj, mn) : null);
            if (await db.Versions.AnyAsync(x => x.DocumentId == v.DocumentId && x.Id != v.Id && x.Status != VersionStatuses.Draft && x.Major == number.Major && x.Minor == number.Minor, c))
                throw new EpmsProblemException(409, "version_number_taken", detail: $"{number.Major}.{number.Minor}");
            var snapshot = await content.GetSnapshotAsync(v.Id, c);
            var hash = VersionHash.Compute(snapshot, v.ChangeClass);
            (v.Major, v.Minor) = number;
            v.Label = $"{number.Major}.{number.Minor}";
            if (v.Editors.Count == 0) v.Editors = [v.AuthorId]; // the author counts as an editor even without a recorded save (SoD)
            v.ContentHash = hash; v.HashAlgo = VersionHash.Algorithm;
            v.Status = VersionStatuses.InReview;
            v.SubmitCount++;
            v.SubmittedAt = clock.UtcNow;
            v.Version++;
            if (d.Status == DocumentStatuses.Draft) await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.InReview, "submitted", "ver", c);
            audit.Record("ver.version.submitted", "lib.document", d.Code, null,
                new { version = v.Id, label = v.Label, changeClass = v.ChangeClass, hash = VersionHash.Hex(hash), algo = v.HashAlgo, editors = v.Editors });
            outbox.Publish(new VersionSubmitted(v.Id, v.DocumentId, v.Label, v.ChangeClass!, VersionHash.Hex(hash), v.Editors));
            return Map(v);
        }, ct);

    public async Task<DocumentVersionInfo> ReturnToDraftAsync(Guid versionId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await LoadForMoveAsync(versionId, VersionStatuses.Draft, c);
            if (v.Status != VersionStatuses.InReview) throw new EpmsProblemException(409, "invalid_version_transition");
            var d = await docs.GetAsync(v.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            // The reserved number is released with the draft; resubmitting recomputes it from the change class then chosen.
            v.Status = VersionStatuses.Draft;
            v.Major = null; v.Minor = null; v.Label = null; v.ContentHash = null; v.HashAlgo = null;
            v.ProvisionalLabel = d.EverApproved ? v.ProvisionalLabel : ProvisionalLabels.NeverPublished(v.SubmitCount);
            v.Version++;
            if (d.Status == DocumentStatuses.InReview) await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.Draft, "returned", "ver", c);
            audit.Record("ver.version.returned", "lib.document", d.Code, null, new { version = v.Id });
            outbox.Publish(new VersionReturned(v.Id, v.DocumentId));
            return Map(v);
        }, ct);

    public async Task<DocumentVersionInfo> ApproveAsync(Guid versionId, Guid approvalRecordId, string expectedHash, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await LoadForMoveAsync(versionId, VersionStatuses.Approved, c);
            var d = await docs.GetAsync(v.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            await VerifyHashAsync(v, d, expectedHash, "approve", c);
            v.Status = VersionStatuses.Approved;
            v.ApprovalRecordId = approvalRecordId;
            v.ApprovedAt = clock.UtcNow;
            v.Version++;
            if (d.Status == DocumentStatuses.InReview) await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.Approved, "approved", "ver", c);
            audit.Record("ver.version.approved", "lib.document", d.Code, null, new { version = v.Id, label = v.Label, approvalRecordId, hashVerified = true });
            outbox.Publish(new VersionApproved(v.Id, v.DocumentId, v.Label!, approvalRecordId));
            return Map(v);
        }, ct);

    /// <summary>Recomputes the hash from the stored content: a mismatch is refused (409 hash_mismatch), logged as an error and audited.</summary>
    private async Task VerifyHashAsync(DocumentVersion v, DocumentInfo d, string? expected, string step, CancellationToken ct)
    {
        var actual = VersionHash.Hex(VersionHash.Compute(await content.GetSnapshotAsync(v.Id, ct), v.ChangeClass));
        var stored = v.ContentHash is { } h ? VersionHash.Hex(h) : null;
        if (stored == actual && (expected is null || string.Equals(expected, stored, StringComparison.OrdinalIgnoreCase))) return;
        log.LogError("Version hash mismatch on {Step} for {Code} version {VersionId}: stored {Stored}, expected {Expected}, actual {Actual}",
            step, d.Code, v.Id, stored, expected, actual);
        // Recorded outside the refused transaction so the evidence survives the rollback.
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (tenant.Tenant is { } t) scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(t);
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
            {
                sp.GetRequiredService<IAuditWriter>().Record("ver.hash_mismatch", "lib.document", d.Code, null, new { version = v.Id, step, stored, expected, actual });
                return Task.CompletedTask;
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Could not audit the hash mismatch of {VersionId}", v.Id);
        }
        throw new EpmsProblemException(409, "hash_mismatch");
    }

    public async Task<PublishResult> MarkPublishedAsync(Guid versionId, DateOnly effectiveDate, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            // Lock first, then read: a second publisher waits here and then sees the version already published (409).
            var documentId = await db.Versions.AsNoTracking().Where(x => x.Id == versionId).Select(x => (Guid?)x.DocumentId).FirstOrDefaultAsync(c)
                ?? throw new NotFoundException("version_not_found");
            await LockDocumentAsync(documentId, c);
            var v = await LoadForMoveAsync(versionId, VersionStatuses.Published, c);
            var d = await docs.GetAsync(v.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            await VerifyHashAsync(v, d, null, "publish", c);
            var previous = await db.Versions.FirstOrDefaultAsync(x => x.DocumentId == v.DocumentId && x.Status == VersionStatuses.Published, c);
            var now = clock.UtcNow;
            if (previous is not null) { previous.Status = VersionStatuses.Superseded; previous.SupersededAt = now; }
            try
            {
                await db.SaveChangesAsync(c); // supersede first: the one-published index admits a single row at a time
                v.Status = VersionStatuses.Published; v.PublishedAt = now; v.EffectiveDate = effectiveDate;
                await db.SaveChangesAsync(c);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                throw new EpmsProblemException(409, "already_published_concurrently");
            }
            if (d.Status is DocumentStatuses.Approved or DocumentStatuses.UnderRevision)
                await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.Published, "published", "ver", c);
            await lifecycle.SetVersionAsync(d.Id, v.Label, v.Id, c, effectiveDate);
            audit.Record("ver.version.published", "lib.document", d.Code, previous is null ? null : new { version = previous.Id, label = previous.Label, status = VersionStatuses.Published },
                new { version = v.Id, label = v.Label, effectiveDate, supersededVersion = previous?.Id, hashVerified = true });
            return new PublishResult(v.Id, previous?.Id, v.ChangeClass ?? ChangeClasses.Major);
        }, ct);

    /// <summary>Serialises publishes of one document (VER-04): the second caller waits, then finds the new published version.</summary>
    private async Task LockDocumentAsync(Guid documentId, CancellationToken ct) =>
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended({0}::text, 5))", [documentId.ToString()], ct);

    public async Task<DocumentVersionInfo> WithdrawAsync(Guid versionId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await LoadForMoveAsync(versionId, VersionStatuses.Draft, c);
            if (v.Status != VersionStatuses.Approved) throw new EpmsProblemException(409, "invalid_version_transition");
            var d = await docs.GetAsync(v.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            v.Status = VersionStatuses.Draft;
            v.Major = null; v.Minor = null; v.Label = null; v.ContentHash = null; v.HashAlgo = null; v.ApprovalRecordId = null; v.ApprovedAt = null;
            v.Version++;
            if (d.Status == DocumentStatuses.Approved) await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.Draft, "withdrawn", "ver", c);
            audit.Record("ver.version.withdrawn", "lib.document", d.Code, null, new { version = v.Id });
            return Map(v);
        }, ct);

    public async Task<DocumentVersionInfo> MarkRetiredAsync(Guid versionId, CancellationToken ct) =>
        await MoveAsync(versionId, VersionStatuses.Retired, v => v.RetiredAt = clock.UtcNow, DocumentStatuses.Published, DocumentStatuses.Retired, ct);

    public async Task<DocumentVersionInfo> ArchiveAsync(Guid versionId, CancellationToken ct) =>
        await MoveAsync(versionId, VersionStatuses.Archived, v => v.ArchivedAt = clock.UtcNow, DocumentStatuses.Retired, DocumentStatuses.Archived, ct);

    public async Task<DocumentVersionInfo> MarkPurgedAsync(Guid versionId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.Versions.FirstOrDefaultAsync(x => x.Id == versionId, c) ?? throw new NotFoundException("version_not_found");
            if (v.Status != VersionStatuses.Archived) throw new EpmsProblemException(409, "invalid_version_transition");
            if (v.PurgedAt is null)
            {
                v.PurgedAt = clock.UtcNow;
                var d = await docs.GetAsync(v.DocumentId, c);
                audit.Record("ver.version.purged", "lib.document", d?.Code ?? v.DocumentId.ToString(), after: new { version = v.Id, label = v.Label });
            }
            return Map(v);
        }, ct);

    private async Task<DocumentVersionInfo> MoveAsync(Guid versionId, string to, Action<DocumentVersion> stamp, string docFrom, string docTo, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var v = await LoadForMoveAsync(versionId, to, c);
            var d = await docs.GetAsync(v.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            var from = v.Status;
            v.Status = to; stamp(v);
            // Retiring the version in force retires the document; archiving a superseded version leaves the document alone.
            if (from == VersionStatuses.Published || (from == VersionStatuses.Retired && d.Status == docFrom))
                if (d.Status == docFrom) await lifecycle.RequestStatusAsync(d.Id, docTo, to, "ver", c);
            audit.Record($"ver.version.{to}", "lib.document", d.Code, new { status = from }, new { version = v.Id, label = v.Label, status = to });
            return Map(v);
        }, ct);
}
