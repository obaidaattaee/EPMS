using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Application;

public sealed record ReportInput(bool Anonymous, Guid? CategoryId, Guid? DocumentId, string? DocumentCode, string? Description, IReadOnlyList<Guid>? EvidenceFileIds);
public sealed record ReportReceipt(string Key, string KeyHint, bool Anonymous);
public sealed record CategoryDto(Guid Id, string Key, string NameEn, string NameAr, string Name, bool Active, int Sort);
public sealed record DocumentOption(Guid Id, string Code, string Title);
/// <param name="Purpose"><c>team</c>: investigator evidence (case managers only), kept as uploaded; anything else: reporter evidence.</param>
public sealed record UploadBegin(string Name, string? ContentType, long Size, string? Purpose = null);

/// <summary>Owner modules of channel uploads. Only reporter evidence is stripped of identifying metadata and limited to
/// formats that can be cleaned (kernel <c>Files:ScrubMetadataModules</c>, default "vio"); the team's evidence is kept intact.</summary>
public static class VioUploads
{
    public const string Reporter = "vio", Team = "vio.team";
    internal static bool IsChannel(string owner) => owner is Reporter or Team;
}
public sealed record UploadTicket(Guid FileId, string UploadUrl, DateTimeOffset ExpiresAt);
public sealed record UploadState(Guid FileId, string Name, long Size, string Status, string? RejectReason);

/// <summary>
/// Reports (VIO-01, VIO-02). Intake runs in system scope: the reporter isn't on the case team and must not be able to read the case
/// afterwards except through their key (or, for a named report, the My reports list). An anonymous report keeps no identity at all:
/// no reporter id, no IP or user agent, coarse times, an anonymous audit actor and uploads with no uploader.
/// </summary>
internal sealed class ReportService(VioDbContext db, VioScope scope, CaseCipher cipher, SettingsReader settings, IDocumentCatalogue documents,
    IUserDirectory users, IFileService files, IAuditWriter audit, IOutbox outbox, IClock clock, VioNotifier notify, PrivacyScope privacy)
{
    public Task<IReadOnlyList<CategoryDto>> CategoriesAsync(string lang, bool includeInactive, CancellationToken ct) =>
        scope.AsSystemAsync<IReadOnlyList<CategoryDto>>(async c => (await db.Categories.AsNoTracking()
            .Where(x => includeInactive || x.Active).OrderBy(x => x.Sort).ThenBy(x => x.NameEn).ToListAsync(c))
            .Select(x => new CategoryDto(x.Id, x.Key, x.NameEn, x.NameAr, x.Name(lang), x.Active, x.Sort)).ToList(), ct);

    public async Task<bool> AnonymousEnabledAsync(CancellationToken ct) => (await scope.AsSystemAsync(c => settings.GetAsync(c), ct)).AnonymousEnabled;

    /// <summary>Published, non-restricted documents (titles only) for the "Related policy" select — the same list signed in or not.</summary>
    public async Task<IReadOnlyList<DocumentOption>> DocumentsAsync(string lang, CancellationToken ct)
    {
        var briefs = await documents.ListBriefsAsync([DocumentStatuses.Published, DocumentStatuses.UnderRevision], null, ct);
        var info = (await documents.GetManyAsync(briefs.Select(b => b.Id).ToList(), ct)).ToDictionary(d => d.Id);
        return briefs.Where(b => info.TryGetValue(b.Id, out var d) && d.Classification != Classifications.Restricted)
            .OrderBy(b => b.Code, StringComparer.Ordinal).Select(b => new DocumentOption(b.Id, b.Code, b.Title(lang))).ToList();
    }

    public async Task<ReportReceipt> SubmitAsync(ReportInput input, Guid? signedInUser, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct);
        if (input.Anonymous && !s.AnonymousEnabled) throw new EpmsProblemException(422, "anonymous_reporting_disabled");
        if (!input.Anonymous && signedInUser is null) throw new EpmsProblemException(422, "anonymous_reporting_disabled");
        if (input.Anonymous) privacy.MakeAnonymous(); // from here on, nothing this request writes names the caller
        else if (!s.ExternalEnabled && signedInUser is { } u && (await users.GetAsync(u, ct))?.IsExternal == true)
            throw new EpmsProblemException(403, "external_reporting_disabled");

        var errors = new Dictionary<string, string[]>();
        var description = input.Description?.Trim() ?? "";
        if (description.Length == 0) errors["description"] = ["Describe what happened."];
        else if (description.Length > 10_000) errors["description"] = ["Keep the description under 10,000 characters."];
        Category? category = null;
        if (input.CategoryId is not { } catId) errors["categoryId"] = ["Choose a category."];
        else
        {
            category = await scope.AsSystemAsync(c => db.Categories.AsNoTracking().FirstOrDefaultAsync(x => x.Id == catId && x.Active, c), ct);
            if (category is null) errors["categoryId"] = ["Choose a category."];
        }
        DocumentInfo? doc = null;
        if (input.DocumentId is not null || !string.IsNullOrWhiteSpace(input.DocumentCode))
        {
            doc = input.DocumentId is { } did ? await documents.GetAsync(did, ct) : await documents.GetByCodeAsync(input.DocumentCode!.Trim(), ct);
            if (doc is null || !DocumentStatuses.PublishedSide.Contains(doc.Status) || doc.Status == DocumentStatuses.Retired
                || doc.Classification == Classifications.Restricted) errors["documentId"] = ["Choose a published policy."];
        }
        var fileIds = (input.EvidenceFileIds ?? []).Distinct().ToList();
        if (fileIds.Count > 10) errors["evidenceFileIds"] = ["Attach up to 10 files."];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        await CheckUploadsAsync(fileIds, ct);

        var key = CaseKeys.Generate();
        var normalised = CaseKeys.Normalise(key);
        var hash = KeyHashing.Hash(normalised); // Argon2 before the transaction: it takes tens of milliseconds
        var (lookupKeyId, lookupSecret) = await cipher.CurrentKeyAsync(ct);
        var blob = await cipher.EncryptAsync(description, ct);
        var now = clock.UtcNow;
        var at = input.Anonymous ? Coarse.Hour(now) : now;

        await scope.AsSystemAsync(async c =>
        {
            var row = new Case
            {
                Id = Guid.CreateVersion7(), Ref = await Codes.NextAsync(db, c), KeyHint = CaseKeys.Hint(key), KeyClear = input.Anonymous ? null : key,
                Anonymous = input.Anonymous, ReporterId = input.Anonymous ? null : signedInUser, CategoryId = category!.Id, DocumentId = doc?.Id,
                DocumentCode = doc?.Code, Description = blob, Status = CaseStatus.New, OpenedAt = at, LastActivityAt = at,
            };
            db.Cases.Add(row);
            db.Keys.Add(new CaseKey { CaseId = row.Id, LookupKeyId = lookupKeyId, Lookup = KeyHashing.Lookup(lookupSecret, normalised), KeyHash = hash, CreatedAt = at });
            db.History.Add(new StatusHistory { Id = Guid.CreateVersion7(), CaseId = row.Id, FromStatus = null, ToStatus = CaseStatus.New, ByUser = null, At = at });
            foreach (var f in fileIds)
                db.Evidence.Add(new Evidence { Id = Guid.CreateVersion7(), CaseId = row.Id, FileId = f, UploadedBySide = "reporter", CreatedAt = at });
            var intake = s.IntakeUserIds.Distinct().ToList();
            foreach (var m in intake)
                db.Members.Add(new CaseMember { CaseId = row.Id, UserId = m, Role = CaseRoles.Member, AddedBy = null, AddedAt = now });
            audit.Record("case.created", "violation_case", row.Id.ToString(), after: new { row.Ref, row.Anonymous, category = category.Key, document = doc?.Code, evidence = fileIds.Count });
            outbox.Publish(new CaseCreated(row.Id, row.CategoryId, row.DocumentId));
            await notify.CaseAsync("violation.received", intake, row, $"vio:received:{row.Id}", c);
            return true;
        }, ct);
        return new ReportReceipt(key, CaseKeys.Hint(key), input.Anonymous);
    }

    /// <summary>Evidence must be an upload of this channel for the same side (no uploader, not on a case yet) and clean (SDC-12).</summary>
    internal async Task CheckUploadsAsync(IReadOnlyList<Guid> fileIds, CancellationToken ct, string owner = VioUploads.Reporter)
    {
        if (fileIds.Count == 0) return;
        var used = await scope.AsSystemAsync(c => db.Evidence.AsNoTracking().Where(e => fileIds.Contains(e.FileId)).AnyAsync(c), ct);
        foreach (var id in fileIds)
        {
            var f = await files.GetAsync(id, ct);
            if (f is null || f.OwnerModule != owner || f.OwnerRef is not null || used)
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["evidenceFileIds"] = ["An attachment wasn't found."] });
            if (f.Status == "rejected") throw new EpmsProblemException(422, "evidence_rejected");
            if (f.Status != "clean") throw new EpmsProblemException(409, "evidence_not_ready");
        }
    }

    public Task<IReadOnlyList<MyReport>> MyReportsAsync(Guid me, CancellationToken ct) => scope.AsUserAsync<IReadOnlyList<MyReport>>(me, async c =>
    {
        var rows = await db.Cases.AsNoTracking().Where(x => x.ReporterId == me && !x.Anonymous).OrderByDescending(x => x.OpenedAt).ToListAsync(c);
        var cats = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, c);
        return rows.Select(x => new MyReport(x.KeyClear ?? x.DisplayKey, x.Ref, x.CategoryId, cats.GetValueOrDefault(x.CategoryId)?.NameEn ?? "",
            cats.GetValueOrDefault(x.CategoryId)?.NameAr ?? "", x.DocumentCode, x.OpenedAt, x.Status)).ToList();
    }, ct);

    // ── Uploads for reports and the reporter's follow-up: no uploader recorded, served from a private path (no IP, no user agent) ──

    public async Task<UploadTicket> BeginUploadAsync(UploadBegin body, string basePath, CancellationToken ct, bool team = false)
    {
        privacy.MakeAnonymous();
        var t = await files.BeginUploadAsync(new BeginUploadRequest(team ? VioUploads.Team : VioUploads.Reporter, null, body.Name, body.ContentType ?? "application/octet-stream", body.Size), ct);
        var query = t.UploadUrl[(t.UploadUrl.IndexOf('?') + 1)..];
        return new UploadTicket(t.FileId, $"{basePath}/{t.FileId}/content?{query}", t.ExpiresAt);
    }

    public async Task CompleteUploadAsync(Guid fileId, CancellationToken ct)
    {
        privacy.MakeAnonymous();
        var f = await files.GetAsync(fileId, ct);
        if (f is null || !VioUploads.IsChannel(f.OwnerModule) || f.OwnerRef is not null) throw new NotFoundException();
        await files.CompleteAsync(fileId, ct);
    }

    /// <summary>The file name of a channel upload (reporter view); null if it is gone.</summary>
    internal async Task<string?> UploadNameAsync(Guid fileId, CancellationToken ct) => (await files.GetAsync(fileId, ct))?.Name;

    public async Task<UploadState> UploadStateAsync(Guid fileId, CancellationToken ct)
    {
        var f = await files.GetAsync(fileId, ct);
        if (f is null || !VioUploads.IsChannel(f.OwnerModule) || f.OwnerRef is not null) throw new NotFoundException();
        return new UploadState(f.Id, f.Name, f.Size, f.Status, f.RejectReason);
    }
}

internal sealed class MyReportsQuery(ReportService reports) : IMyReportsQuery
{
    public Task<IReadOnlyList<MyReport>> ListNamedAsync(Guid userId, CancellationToken ct) => reports.MyReportsAsync(userId, ct);
}
