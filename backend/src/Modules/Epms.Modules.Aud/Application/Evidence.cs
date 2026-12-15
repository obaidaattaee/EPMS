using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rpt.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Aud.Application;

public sealed record PackRequestBody(string? ScopeType, IReadOnlyList<string>? ScopeRefs, DateOnly? From, DateOnly? To, IReadOnlyList<string>? Contents, string? Language,
    string? Preset);
public sealed record PackDto(Guid Id, string Name, string ScopeType, IReadOnlyList<string> ScopeRefs, DateOnly From, DateOnly To, IReadOnlyList<string> Contents,
    string Language, string? Preset, string Status, int Progress, string? Error, PersonDto? RequestedBy, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt,
    DateTimeOffset ExpiresAt, long SizeBytes, string? ManifestSha256, string? PdfSha256, string? ZipSha256, bool Mine, string? PdfUrl, string? ZipUrl);
public sealed record PackPageDto(IReadOnlyList<PackDto> Items, string? NextCursor);
public sealed record PresetDto(string Key, string ScopeType, IReadOnlyList<string> Contents, string Language);
public sealed record PersonalBody(DateOnly? From, DateOnly? To, string? Format);
internal sealed record PackArgs(Guid PackId);

/// <summary>Evidence packs (AUD-05, ATT-10, CMP-09): queue, history (90 days), status with signed 5-minute URLs for the requester, presets, retry.</summary>
internal sealed class EvidenceService(AudDbContext db, AudAccess access, EvidenceScopeResolver resolver, IJobScheduler jobs, ITenantContext tenant, IAuditWriter audit,
    IUnitOfWork uow, IFileService files, IUserDirectory users, TenantTime time, IClock clock) : IEvidencePackService
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(90);

    public static readonly PresetDto[] Presets =
    [
        new("framework_readiness", EvidenceScopeTypes.Framework, [EvidenceContents.Versions, EvidenceContents.Approvals, EvidenceContents.Attestations, EvidenceContents.Exceptions, EvidenceContents.Mappings], "en"),
        new("campaign_evidence", EvidenceScopeTypes.Campaign, [EvidenceContents.Attestations], "en"),
        new("document_versions", EvidenceScopeTypes.Documents, [EvidenceContents.Versions, EvidenceContents.Approvals], "en"),
        new("org_unit_attestation", EvidenceScopeTypes.OrgUnit, [EvidenceContents.Attestations], "en"),
        new("control_evidence", EvidenceScopeTypes.Control, [EvidenceContents.Mappings, EvidenceContents.Versions, EvidenceContents.Attestations], "en"),
    ];

    public async Task<Guid> RequestAsync(EvidencePackRequest r, CancellationToken ct) =>
        (await QueueAsync(new PackRequestBody(r.ScopeType, r.ScopeRefs, r.From, r.To, r.Contents, r.Language, r.Preset), ct)).Id;

    public async Task<PackDto> QueueAsync(PackRequestBody b, CancellationToken ct)
    {
        access.RequirePacks();
        var errors = new Dictionary<string, string[]>();
        var scopeType = b.ScopeType ?? "";
        if (!EvidenceScopeTypes.All.Contains(scopeType)) errors["scopeType"] = ["invalid"];
        var refs = (b.ScopeRefs ?? []).Select(x => x.Trim()).Where(x => x.Length is > 0 and <= 100).Distinct().Take(200).ToArray();
        if (refs.Length == 0) errors["scopeRefs"] = ["required"];
        var contents = (b.Contents ?? []).Distinct().ToArray();
        if (contents.Length == 0 || contents.Any(c => !EvidenceContents.All.Contains(c))) errors["contents"] = ["invalid"];
        var lang = b.Language ?? access.Language;
        if (lang is not ("en" or "ar" or "both")) errors["language"] = ["invalid"];
        var to = b.To ?? time.Today;
        var from = b.From ?? new DateOnly(to.Year, 1, 1);
        if (from > to || to.DayNumber - from.DayNumber > 366 * 10) errors["period"] = ["invalid"];
        if (b.Preset is { } p && Presets.All(x => x.Key != p)) errors["preset"] = ["invalid"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        // An audit-log extract follows the requester's own audit visibility; without audit.view it can't be part of a pack.
        if (contents.Contains(EvidenceContents.AuditExtract) && !access.Visibility.Allowed) throw new ForbiddenException("audit_extract_not_permitted");

        // Resolve now (as the requester) so a bad reference is a 400 and the name is known; the job resolves again (visibility may change).
        var scope = await resolver.ResolveAsync(scopeType, refs, ct);
        var pack = new EvidencePack
        {
            Id = Guid.CreateVersion7(), Name = PackNaming.Name(scope.Label, from, to), ScopeType = scopeType, ScopeRefs = refs, PeriodFrom = from, PeriodTo = to,
            Contents = [.. EvidenceContents.All.Where(contents.Contains)], Language = lang, Preset = b.Preset, Status = "queued", RequestedBy = access.Me,
            CreatedAt = clock.UtcNow, ExpiresAt = clock.UtcNow + Keep,
        };
        await uow.ExecuteAsync(_ =>
        {
            db.Packs.Add(pack);
            audit.Record("evidence.pack_requested", "evidence_pack", pack.Id.ToString(), after: new { pack.Name, pack.ScopeType, scope = refs, from, to, contents = pack.Contents, lang });
            return Task.CompletedTask;
        }, ct);
        Enqueue(pack.Id, 1);
        return await DtoAsync(pack, ct);
    }

    private void Enqueue(Guid id, int attempt)
    {
        var tenantId = tenant.TenantId;
        uow.AfterCommit(() => jobs.EnqueueForTenant<PackBuildJob>(tenantId, $"aud.evidence-build:{id}:{attempt}", new PackArgs(id)));
    }

    public async Task<PackDto> RetryAsync(Guid id, CancellationToken ct)
    {
        access.RequirePacks();
        var me = access.Me;
        var attempt = 0;
        var pack = await uow.ExecuteAsync(async c =>
        {
            var p = await db.Packs.FirstOrDefaultAsync(x => x.Id == id && x.RequestedBy == me, c) ?? throw new NotFoundException("pack_not_found");
            if (p.Status != "failed") throw new ConflictException("pack_not_failed");
            (p.Status, p.Progress, p.Error) = ("queued", 0, null);
            attempt = (int)(clock.UtcNow.ToUnixTimeSeconds() % 1_000_000);
            audit.Record("evidence.pack_retried", "evidence_pack", p.Id.ToString());
            return p;
        }, ct);
        Enqueue(pack.Id, attempt);
        return await DtoAsync(pack, ct);
    }

    public async Task<PackPageDto> ListAsync(bool mine, string? cursor, CancellationToken ct)
    {
        access.RequirePacks();
        var me = access.Me;
        var since = clock.UtcNow - Keep - TimeSpan.FromDays(1);
        var q = db.Packs.AsNoTracking().Where(p => p.CreatedAt >= since || p.Status == "expired");
        if (mine) q = q.Where(p => p.RequestedBy == me);
        if (AuditCursor.Decode(cursor) is { } c) q = q.Where(p => p.CreatedAt < c.At);
        var rows = await q.OrderByDescending(p => p.CreatedAt).Take(51).ToListAsync(ct);
        var next = rows.Count > 50 ? AuditCursor.Encode(rows[49].CreatedAt, 0) : null;
        var list = new List<PackDto>();
        var people = (await users.GetManyAsync(rows.Select(r => r.RequestedBy).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        foreach (var r in rows.Take(50)) list.Add(await DtoAsync(r, ct, people));
        return new PackPageDto(list, next);
    }

    public async Task<PackDto> GetAsync(Guid id, CancellationToken ct)
    {
        var me = access.Me;
        var p = await db.Packs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("pack_not_found");
        if (p.RequestedBy != me && !access.CanPacks) throw new NotFoundException("pack_not_found");
        return await DtoAsync(p, ct);
    }

    /// <summary>Files go only to the requester, as signed short-lived URLs (SDC-12), and never for failed or expired packs.</summary>
    private async Task<PackDto> DtoAsync(EvidencePack p, CancellationToken ct, IReadOnlyDictionary<Guid, UserSummary>? people = null)
    {
        var me = access.Me;
        var mine = p.RequestedBy == me;
        var expired = p.Status == "expired" || (p.Status == "done" && p.ExpiresAt <= clock.UtcNow);
        string? pdf = null, zip = null;
        if (mine && p.Status == "done" && !expired)
        {
            if (p.PdfFileId is { } pf) pdf = (await files.GetAsync(pf, ct))?.DownloadUrl;
            if (p.ZipFileId is { } zf) zip = (await files.GetAsync(zf, ct))?.DownloadUrl;
        }
        people ??= (await users.GetManyAsync([p.RequestedBy], ct)).ToDictionary(u => u.Id);
        var by = people.TryGetValue(p.RequestedBy, out var u) ? new PersonDto(u.Id, u.DisplayName(access.Language), u.Initials, u.AvatarColor, u.IsExternal) : null;
        return new PackDto(p.Id, p.Name, p.ScopeType, p.ScopeRefs, p.PeriodFrom, p.PeriodTo, p.Contents, p.Language, p.Preset, expired ? "expired" : p.Status, p.Progress,
            p.Error, by, p.CreatedAt, p.FinishedAt, p.ExpiresAt, p.SizeBytes, p.ManifestSha256, p.PdfSha256, p.ZipSha256, mine, pdf, zip);
    }
}

/// <summary>A resolved scope plus a human label for names and the cover.</summary>
internal sealed record ResolvedScope(EvidenceScope Scope, string Label);

/// <summary>
/// Scope → documents (SDC-05/SDC-13): documents, framework (mapped documents of its controls), control, campaign, org unit, person. Only
/// documents the requester may see are kept; the rest are counted and named nowhere.
/// </summary>
internal sealed class EvidenceScopeResolver(AudAccess access, IDocumentCatalogue catalogue, IDocumentVisibility visibility, IFrameworkQuery frameworks,
    IControlQuery controls, IMappingQuery mappings, IAttestationReader attestations, IAttestationEvidence evidence, IOrgDirectory org, IUserDirectory users)
{
    public async Task<(EvidenceScope Scope, string Label)> ResolveRawAsync(string type, IReadOnlyList<string> refs, CancellationToken ct)
    {
        var docs = new HashSet<Guid>();
        var ctrl = new List<Guid>();
        Guid? campaign = null;
        var people = new List<Guid>();
        string? unit = null;
        string label;
        Exception Bad() => new ValidationFailedException(new Dictionary<string, string[]> { ["scopeRefs"] = ["not_found"] });
        switch (type)
        {
            case EvidenceScopeTypes.Documents:
            {
                var codes = new List<string>();
                foreach (var r in refs)
                {
                    var d = Guid.TryParse(r, out var id) ? await catalogue.GetAsync(id, ct) : await catalogue.GetByCodeAsync(r, ct);
                    if (d is null) throw Bad();
                    docs.Add(d.Id);
                    codes.Add(d.Code);
                }
                label = string.Join(", ", codes.Take(3)) + (codes.Count > 3 ? $" +{codes.Count - 3}" : "");
                break;
            }
            case EvidenceScopeTypes.Framework:
            {
                if (!Guid.TryParse(refs[0], out var fid) || await frameworks.GetAsync(fid, ct) is not { } fw) throw Bad();
                var all = await frameworks.ControlsAsync(fid, ct);
                var picked = refs.Skip(1).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();
                foreach (var c in all.Where(c => picked.Count == 0 || picked.Contains(c.Id)))
                {
                    ctrl.Add(c.Id);
                    foreach (var m in await mappings.ForControlAsync(c.Id, ct)) docs.Add(m.DocumentId);
                }
                label = fw.Short;
                break;
            }
            case EvidenceScopeTypes.Control:
            {
                var codes = new List<string>();
                foreach (var r in refs)
                {
                    var c = Guid.TryParse(r, out var id) ? await controls.GetAsync(id, ct) : await controls.GetByCodeAsync(r, ct);
                    if (c is null) throw Bad();
                    ctrl.Add(c.Id);
                    codes.Add(c.Code);
                    foreach (var m in await mappings.ForControlAsync(c.Id, ct)) docs.Add(m.DocumentId);
                }
                label = string.Join(", ", codes.Take(3)) + (codes.Count > 3 ? $" +{codes.Count - 3}" : "");
                break;
            }
            case EvidenceScopeTypes.Campaign:
            {
                if (!Guid.TryParse(refs[0], out var cid)) throw Bad();
                var c = (await attestations.CampaignsAsync(ct)).FirstOrDefault(x => x.Id == cid) ?? throw Bad();
                campaign = cid;
                foreach (var row in await evidence.RowsAsync(EvidenceScopes.Campaign, cid.ToString(), ct))
                    if (await catalogue.GetByCodeAsync(row.DocumentCode, ct) is { } d) docs.Add(d.Id);
                label = access.Language == "ar" ? c.NameAr ?? c.NameEn : c.NameEn;
                break;
            }
            case EvidenceScopeTypes.OrgUnit:
            {
                var u = await org.GetUnitAsync(refs[0], ct) ?? throw Bad();
                unit = u.Code;
                var codes = (await org.DescendantsAsync(u.Code, ct)).Select(x => x.Code).Append(u.Code).ToHashSet(StringComparer.Ordinal);
                foreach (var b in await catalogue.ListBriefsAsync(DocumentStatuses.PublishedSide, null, ct))
                    if (codes.Contains(b.DepartmentCode)) docs.Add(b.Id);
                label = access.Language == "ar" ? u.NameAr : u.NameEn;
                break;
            }
            case EvidenceScopeTypes.User:
            {
                if (!Guid.TryParse(refs[0], out var uid) || await users.GetAsync(uid, ct) is not { } person) throw Bad();
                people.Add(uid);
                foreach (var row in await evidence.RowsAsync(EvidenceScopes.User, uid.ToString(), ct))
                    if (await catalogue.GetByCodeAsync(row.DocumentCode, ct) is { } d) docs.Add(d.Id);
                label = person.DisplayName(access.Language);
                break;
            }
            default: throw Bad();
        }
        return (new EvidenceScope(type, refs, [.. docs], ctrl, campaign, people, unit, 0), label);
    }

    public async Task<ResolvedScope> ResolveAsync(string type, IReadOnlyList<string> refs, CancellationToken ct)
    {
        var (raw, label) = await ResolveRawAsync(type, refs, ct);
        var me = access.Me;
        var visible = new List<Guid>();
        foreach (var d in raw.DocumentIds) if (await visibility.CanSeeAsync(me, d, ct)) visible.Add(d);
        // A selected-documents scope must not name a document the requester can't see (it reads exactly like "not found").
        if (type == EvidenceScopeTypes.Documents && visible.Count < raw.DocumentIds.Count)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["scopeRefs"] = ["not_found"] });
        return new ResolvedScope(raw with { DocumentIds = visible, ExcludedDocuments = raw.DocumentIds.Count - visible.Count }, label);
    }
}

/// <summary>
/// The pack job (aud.evidence-build): runs as the requester, builds each section through its provider with a timeout, then renders the PDF,
/// signs it (PAdES-B-B), builds the ZIP with manifest.json + manifest.sig, stores both and notifies. Any section failure fails the whole pack;
/// nothing partial is stored or offered.
/// </summary>
internal sealed class PackBuildJob(AudDbContext db, AudRunAs runAs, IUnitOfWork uow, IClock clock, IConfiguration config, ILogger<PackBuildJob> log) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<PackArgs>() ?? throw new InvalidOperationException("Pack job without arguments.");
        var pack = await db.Packs.AsNoTracking().FirstOrDefaultAsync(p => p.Id == args.PackId, ct);
        if (pack is null || pack.Status is "done" or "expired") return;
        await SetAsync(pack.Id, p => (p.Status, p.Progress) = ("running", 1), ct);
        var timeout = TimeSpan.FromSeconds(config.GetValue("Epms:Audit:SectionTimeoutSeconds", 300));
        try
        {
            var ok = await runAs.ExecuteAsync(pack.RequestedBy, "aud.evidence", sp => sp.GetRequiredService<PackBuilder>().BuildAsync(pack, timeout,
                pct => SetAsync(pack.Id, p => p.Progress = Math.Max(p.Progress, pct), ct), ct), ct);
            if (!ok) await SetAsync(pack.Id, p => (p.Status, p.Error) = ("failed", "requester_inactive"), ct);
        }
        catch (PackFailedException e)
        {
            log.LogWarning("Evidence pack {Pack} failed: {Reason}", pack.Id, e.Reason);
            await SetAsync(pack.Id, p => (p.Status, p.Error, p.FinishedAt) = ("failed", e.Reason, clock.UtcNow), ct);
        }
        catch (EpmsProblemException e)
        {
            await SetAsync(pack.Id, p => (p.Status, p.Error, p.FinishedAt) = ("failed", e.Code, clock.UtcNow), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Never leave a pack "running" while the worker retries: it ends failed, the requester can retry.
            log.LogError(e, "Evidence pack {Pack} failed", pack.Id);
            await SetAsync(pack.Id, p => (p.Status, p.Error, p.FinishedAt) = ("failed", "pack_failed", clock.UtcNow), ct);
        }
    }

    private Task SetAsync(Guid id, Action<EvidencePack> change, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var p = await db.Packs.FirstAsync(x => x.Id == id, c);
        change(p);
    }, ct);
}

public sealed class PackFailedException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}

/// <summary>Builds one pack in the requester's scope (resolved inside <see cref="AudRunAs"/>).</summary>
internal sealed class PackBuilder(AudDbContext db, EvidenceScopeResolver resolver, IEnumerable<IEvidenceSectionProvider> providers, IExportRenderer renderer,
    PackPdf pdfBuilder, IEvidenceSigner signer, IAuditChainVerifier chain, IFileService files, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, INotifier notifier,
    AudAccess access, ITenantContext tenant, IClock clock, ILogger<PackBuilder> log)
{
    public async Task<bool> BuildAsync(EvidencePack pack, TimeSpan sectionTimeout, Func<int, Task> progress, CancellationToken ct)
    {
        ResolvedScope resolved;
        try { resolved = await resolver.ResolveAsync(pack.ScopeType, pack.ScopeRefs, ct); }
        catch (EpmsProblemException) { throw new PackFailedException("scope_unavailable"); }
        var period = new EvidencePeriod(pack.PeriodFrom, pack.PeriodTo);
        var sections = new List<EvidenceSection>();
        var lang = pack.Language;
        var sectionLang = lang == "both" ? access.Language : lang;
        for (var i = 0; i < pack.Contents.Length; i++)
        {
            var key = pack.Contents[i];
            var provider = providers.LastOrDefault(p => p.Key == key) ?? throw new PackFailedException($"section_unavailable:{key}");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(sectionTimeout);
            try
            {
                sections.Add(await provider.BuildAsync(resolved.Scope, period, sectionLang, cts.Token));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new PackFailedException($"section_timeout:{key}"); }
            // The shared PDF renderer fails fast with 503 pdf_unavailable when Gotenberg is down (FS-M17-2): keep that code.
            catch (EpmsProblemException e) when (e.Code == "pdf_unavailable") { throw new PackFailedException(e.Code); }
            catch (Exception e) when (e is not OperationCanceledException and not PackFailedException)
            {
                log.LogWarning(e, "Evidence pack {Pack}: section {Section} failed", pack.Id, key);
                throw new PackFailedException($"section_failed:{key}");
            }
            await progress(5 + (int)(70.0 * (i + 1) / pack.Contents.Length));
        }

        // ZIP entries first (the manifest lists every file and the PDF report), then the signed PDF, then manifest + signature.
        var entries = new List<(string Path, byte[] Content)>();
        foreach (var s in sections)
        {
            foreach (var csv in s.Csv)
            {
                var (bytes, _, _) = await renderer.RenderAsync(new ExportDocument(csv.Table.Title, sectionLang, [], [csv.Table]), "csv", ct);
                entries.Add(($"csv/{PackManifest.SafeSegment(csv.Name)}.csv", bytes));
            }
            foreach (var a in s.Attachments)
                entries.Add((string.Join('/', a.Path.Split('/').Select(PackManifest.SafeSegment)), a.Content));
        }
        var head = await chain.HeadAsync(ct);
        var anchor = await db.Anchors.AsNoTracking().OrderByDescending(a => a.Date).FirstOrDefaultAsync(ct);
        var cert = await signer.CertificateAsync(ct);
        var fingerprint = cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant();
        var signerName = cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
        await progress(80);

        var meta = new Dictionary<string, object?>
        {
            ["id"] = pack.Id.ToString(), ["name"] = pack.Name, ["tenant"] = tenant.TenantId.ToString(), ["scopeType"] = pack.ScopeType, ["scopeRefs"] = pack.ScopeRefs,
            ["from"] = pack.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["to"] = pack.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["contents"] = pack.Contents, ["language"] = pack.Language, ["generatedAt"] = clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["generatedBy"] = access.Name ?? access.Me.ToString(), ["excludedDocuments"] = resolved.Scope.ExcludedDocuments, ["signer"] = signerName,
            ["certFingerprint"] = fingerprint,
        };
        var preliminary = entries.Select(e => new ManifestFile(e.Path, Hex.Sha256(e.Content), e.Content.Length)).ToList();
        var html = await pdfBuilder.HtmlAsync(pack, resolved, sections, preliminary, head, anchor, signerName, fingerprint, ct);
        var rendered = await pdfBuilder.RenderAsync(html, pack, ct);
        var signedPdf = await PdfSigner.SignAsync(rendered, signerName, clock.UtcNow, c => signer.SignDetachedAsync(c, ct));
        entries.Add(("report.pdf", signedPdf));
        entries.Add(("README.txt", Encoding.UTF8.GetBytes(Readme.Text)));
        var manifestFiles = entries.Select(e => new ManifestFile(e.Path, Hex.Sha256(e.Content), e.Content.Length)).ToList();
        var manifest = PackManifest.Build(meta, manifestFiles, head.Seq, Hex.Of(head.Hash), anchor?.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            anchor is null ? null : Hex.Of(anchor.AnchorHash));
        var manifestBytes = Encoding.UTF8.GetBytes(manifest);
        var sig = await signer.SignDetachedAsync(manifestBytes, ct);
        await progress(90);

        byte[] zip;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string path, byte[] content)
                {
                    var e = z.CreateEntry(path, CompressionLevel.Optimal);
                    e.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var s = e.Open();
                    s.Write(content);
                }
                Add("manifest.json", manifestBytes);
                Add("manifest.sig", sig);
                Add("signer.pem", Encoding.ASCII.GetBytes(cert.ExportCertificatePem()));
                foreach (var (path, content) in entries) Add(path, content);
            }
            zip = ms.ToArray();
        }
        var baseName = PackManifest.SafeSegment(pack.Name.Replace(" · ", "-", StringComparison.Ordinal).Replace(" → ", "_", StringComparison.Ordinal));
        var pdfId = await files.StoreGeneratedAsync("aud", pack.Id.ToString(), $"{baseName}.pdf", "application/pdf", signedPdf, ct);
        var zipId = await files.StoreGeneratedAsync("aud", pack.Id.ToString(), $"{baseName}.zip", "application/zip", zip, ct);
        var manifestSha = Hex.Sha256(manifestBytes);
        var requester = pack.RequestedBy;
        await uow.ExecuteAsync(async c =>
        {
            var p = await db.Packs.FirstAsync(x => x.Id == pack.Id, c);
            (p.Status, p.Progress, p.PdfFileId, p.ZipFileId, p.PdfSha256, p.ZipSha256, p.ManifestSha256, p.SizeBytes, p.ChainHeadSeq, p.FinishedAt, p.Error) =
                ("done", 100, pdfId, zipId, Hex.Sha256(signedPdf), Hex.Sha256(zip), manifestSha, signedPdf.Length + zip.Length, head.Seq, clock.UtcNow, null);
            db.Exports.Add(new ExportLog
            {
                Id = Guid.CreateVersion7(), Kind = "evidence_pack", RequestedBy = requester, RequestedAt = p.CreatedAt, Status = "done", FileIds = [pdfId, zipId],
                FileNames = [$"{baseName}.pdf", $"{baseName}.zip"], SizeBytes = p.SizeBytes, Sha256 = manifestSha, SignatureRef = fingerprint, FinishedAt = clock.UtcNow,
                ExpiresAt = p.ExpiresAt, Params = JsonSerializer.Serialize(new { pack = p.Id, p.ScopeType, p.ScopeRefs, p.PeriodFrom, p.PeriodTo, p.Contents }, JsonSerializerOptions.Web),
            });
            audit.Record("export.evidence_pack", "evidence_pack", p.Id.ToString(), after: new
            {
                p.Name, p.ScopeType, scope = p.ScopeRefs, from = p.PeriodFrom, to = p.PeriodTo, contents = p.Contents, manifestSha256 = manifestSha,
                excluded = resolved.Scope.ExcludedDocuments,
            });
            outbox.Publish(new EvidencePackReady(p.Id, requester));
            await notifier.RaiseAsync(new NotificationRequest("evidence.pack_ready", [requester], new NotificationObject("evidence_pack", p.Id.ToString()),
                new Dictionary<string, string> { ["pack.name"] = p.Name }, $"aud-pack-ready:{p.Id}"), c);
        }, ct);
        return true;
    }
}

/// <summary>README.txt in every ZIP (EN/AR): how to verify offline with epms-verify or openssl.</summary>
internal static class Readme
{
    public const string Text = """
        EPMS evidence pack — offline verification
        ==========================================
        Files
          manifest.json  every file with its SHA-256, the pack metadata, the audit chain head at generation and the latest anchor
          manifest.sig   detached CMS (CAdES-B-B) signature over manifest.json
          signer.pem     the signing certificate (compare its fingerprint with the one your organisation publishes)
          report.pdf     the signed report (PAdES-B-B; any PDF signature validator shows the signature)
          csv/           data as CSV (UTF-8 with BOM)
          documents/     rendered document versions

        Verify with the EPMS tool
          epms-verify pack.zip                       signature + every file hash
          epms-verify pack.zip --cert published.pem  also pins the signer to your published certificate
          epms-verify pack.zip --anchor anchor.json  also checks the anchor reference against a downloaded anchor

        Verify with openssl
          openssl cms -verify -binary -inform DER -in manifest.sig -content manifest.json -certfile signer.pem -noverify -out /dev/null
          sha256sum <file>   and compare with manifest.json

        حزمة أدلة EPMS — التحقق دون اتصال
        ==========================================
        الملفات
          manifest.json  كل ملف مع بصمة SHA-256 وبيانات الحزمة ورأس سلسلة التدقيق وقت الإنشاء وآخر مرساة
          manifest.sig   توقيع CMS منفصل (CAdES-B-B) على manifest.json
          signer.pem     شهادة التوقيع (طابق بصمتها مع البصمة التي تنشرها مؤسستك)
          report.pdf     التقرير الموقّع (PAdES-B-B)
          csv/           البيانات بصيغة CSV ‏(UTF-8 مع BOM)
          documents/     نسخ معروضة من إصدارات الوثائق

        التحقق بأداة EPMS
          epms-verify pack.zip
          epms-verify pack.zip --cert published.pem
        التحقق بـ openssl: الأمر نفسه المذكور أعلاه.
        """;
}

/// <summary>
/// The pack PDF: cover (branding, name, scope, period, generated at/by, language), table of contents, one section per content with summary
/// tables, an appendix with the manifest and a visible signature block on the last page. Every interpolated value is HTML-encoded; the brand
/// colour must be a plain #RRGGBB and the logo a raster data URL, else defaults apply.
/// </summary>
internal sealed class PackPdf(IPdfRenderer pdf, IBranding branding, IFileService files, ITenantContext tenant, AudAccess access, IClock clock)
{
    public const int PdfRowsPerTable = 500;

    public static string SafeColor(string? c) => c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit) ? c : "#00684A";

    public async Task<string> HtmlAsync(EvidencePack pack, ResolvedScope scope, IReadOnlyList<EvidenceSection> sections, IReadOnlyList<ManifestFile> manifest,
        AuditHead head, AnchorRow? anchor, string signer, string fingerprint, CancellationToken ct)
    {
        var lang = pack.Language;
        var ar = lang == "ar";
        string L(string k) => AudText.Label(k, lang);
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var brand = await branding.GetAsync(ct);
        var color = SafeColor(brand.PrimaryColor);
        string? logo = null;
        if (brand.LogoFileId is { } logoId)
        {
            try
            {
                var (stream, _, type) = await files.OpenReadAsync(logoId, ct);
                await using (stream)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct);
                    logo = type is "image/png" or "image/jpeg" or "image/webp" or "image/gif" ? $"data:{type};base64,{Convert.ToBase64String(ms.ToArray())}" : null;
                }
            }
            catch (EpmsProblemException) { logo = null; }
            catch (InvalidOperationException) { logo = null; }
        }
        var tenantName = tenant.Tenant is { } t ? (ar ? t.NameAr : t.NameEn) : "";
        var generated = clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"").Append(ar ? "ar" : "en").Append("\" dir=\"").Append(ar ? "rtl" : "ltr").Append("\"><head><meta charset=\"utf-8\"><style>")
          .Append(pdf.FontCss)
          .Append("body{font-family:").Append(ar ? "Almarai,Figtree" : "Figtree,Almarai").Append(",sans-serif;color:#001E2B;font-size:10px;margin:0}")
          .Append(".cover{height:250mm;display:flex;flex-direction:column;justify-content:center;border-inline-start:6px solid ").Append(color).Append(";padding-inline-start:16mm;page-break-after:always}")
          .Append(".cover img{height:40px;margin-bottom:24px;align-self:flex-start}.cover .t{font-size:12px;color:#5C6C7A;text-transform:uppercase;letter-spacing:.08em}")
          .Append(".cover h1{font-size:26px;margin:6px 0 18px}.cover dl{display:grid;grid-template-columns:max-content 1fr;gap:6px 18px;font-size:11px}.cover dt{color:#5C6C7A}")
          .Append("h2{font-size:15px;color:").Append(color).Append(";margin:0 0 6px;page-break-before:always}h3{font-size:11.5px;margin:12px 0 4px}")
          .Append(".toc{page-break-after:always}.toc ol{font-size:12px;line-height:2}.sum{color:#3D4F5B;margin:0 0 8px}")
          .Append("table{width:100%;border-collapse:collapse}tr{page-break-inside:avoid}th,td{border-bottom:1px solid #E8EDEB;padding:3px 5px;text-align:start;vertical-align:top;font-variant-numeric:tabular-nums;word-break:break-word}")
          .Append("th{background:#F9FBFA;font-weight:700;font-size:9px;color:#3D4F5B}.mono{font-family:monospace;direction:ltr;unicode-bidi:isolate;font-size:8.5px}")
          .Append(".note{color:#5C6C7A;font-size:9px;margin:4px 0}.sig{margin-top:18px;border:2px solid ").Append(color).Append(";border-radius:6px;padding:10px 12px;page-break-inside:avoid}")
          .Append(".sig b{display:block;font-size:12px;margin-bottom:4px}</style></head><body>");

        // Cover
        sb.Append("<section class=\"cover\">");
        if (logo is not null) sb.Append("<img src=\"").Append(logo).Append("\" alt=\"\">");
        sb.Append("<div class=\"t\">").Append(E(tenantName)).Append(" · ").Append(E(L("pack.title"))).Append("</div><h1>").Append(E(pack.Name)).Append("</h1><dl>")
          .Append("<dt>").Append(E(L("pack.scope"))).Append("</dt><dd>").Append(E(L("scope." + pack.ScopeType))).Append(": ").Append(E(scope.Label)).Append("</dd>")
          .Append("<dt>").Append(E(L("pack.period"))).Append("</dt><dd class=\"mono\">").Append(E(pack.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
          .Append(" → ").Append(E(pack.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))).Append("</dd>")
          .Append("<dt>").Append(E(L("pack.generated"))).Append("</dt><dd class=\"mono\">").Append(E(generated)).Append("</dd>")
          .Append("<dt>").Append(E(L("pack.by"))).Append("</dt><dd>").Append(E(access.Name)).Append("</dd>")
          .Append("<dt>").Append(E(L("pack.language"))).Append("</dt><dd>").Append(E(lang.ToUpperInvariant())).Append("</dd></dl>");
        if (scope.Scope.ExcludedDocuments > 0)
            sb.Append("<p class=\"note\">").Append(E(string.Format(CultureInfo.InvariantCulture, L("pack.excluded"), scope.Scope.ExcludedDocuments))).Append("</p>");
        sb.Append("</section>");

        // Table of contents
        sb.Append("<section class=\"toc\"><h2 style=\"page-break-before:avoid\">").Append(E(L("pack.toc"))).Append("</h2><ol>");
        foreach (var s in sections) sb.Append("<li>").Append(E(s.Title)).Append("</li>");
        sb.Append("<li>").Append(E(L("pack.manifest"))).Append("</li></ol></section>");

        // Sections
        foreach (var s in sections)
        {
            sb.Append("<h2>").Append(E(s.Title)).Append("</h2>");
            foreach (var line in s.Summary) sb.Append("<p class=\"sum\">").Append(E(line)).Append("</p>");
            foreach (var table in s.Tables)
            {
                sb.Append("<h3>").Append(E(table.Title)).Append("</h3><table><thead><tr>");
                foreach (var c in table.Columns) sb.Append("<th>").Append(E(c)).Append("</th>");
                sb.Append("</tr></thead><tbody>");
                foreach (var r in table.Rows.Take(PdfRowsPerTable))
                {
                    sb.Append("<tr>");
                    foreach (var v in r) sb.Append("<td>").Append(E(Cell(v))).Append("</td>");
                    sb.Append("</tr>");
                }
                sb.Append("</tbody></table>");
                if (table.Rows.Count > PdfRowsPerTable)
                    sb.Append("<p class=\"note\">").Append(E($"+{table.Rows.Count - PdfRowsPerTable} → CSV")).Append("</p>");
            }
        }

        // Appendix: manifest + chain head + anchor, then the visible signature block
        sb.Append("<h2>").Append(E(L("pack.manifest"))).Append("</h2><p class=\"sum\">").Append(E(L("pack.chain"))).Append(": <span class=\"mono\">#")
          .Append(head.Seq.ToString(CultureInfo.InvariantCulture)).Append(" · ").Append(E(Hex.Of(head.Hash))).Append("</span></p>");
        if (anchor is not null)
            sb.Append("<p class=\"sum\">").Append(E(L("pack.anchor"))).Append(": <span class=\"mono\">").Append(E(anchor.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
              .Append(" · ").Append(E(Hex.Of(anchor.AnchorHash))).Append("</span></p>");
        sb.Append("<table><thead><tr><th>").Append(E(L("pack.file"))).Append("</th><th>SHA-256</th><th>").Append(E(L("pack.size"))).Append("</th></tr></thead><tbody>");
        foreach (var f in manifest)
            sb.Append("<tr><td class=\"mono\">").Append(E(f.Path)).Append("</td><td class=\"mono\">").Append(E(f.Sha256)).Append("</td><td class=\"mono\">")
              .Append(f.Size.ToString(CultureInfo.InvariantCulture)).Append("</td></tr>");
        sb.Append("</tbody></table><p class=\"note\">report.pdf, README.txt, manifest.json, manifest.sig, signer.pem</p>");
        sb.Append("<div class=\"sig\"><b>").Append(E(L("pack.signature"))).Append("</b>")
          .Append(E(string.Format(CultureInfo.InvariantCulture, L("pack.signed"), signer, fingerprint))).Append("</div>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    public Task<byte[]> RenderAsync(string html, EvidencePack pack, CancellationToken ct)
    {
        var footer = "<html><head><style>body{font-family:sans-serif;font-size:8px;color:#64748B;width:100%;box-sizing:border-box;margin:0;padding:0 12mm;display:flex;justify-content:space-between}</style></head><body><span>" +
                     WebUtility.HtmlEncode(pack.Name) + "</span><span><span class=\"pageNumber\"></span> / <span class=\"totalPages\"></span></span></body></html>";
        return pdf.RenderAsync(html, footer, ct);
    }

    public static string Cell(object? v) => v switch
    {
        null => "",
        DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "✓" : "",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };
}

/// <summary>Personal evidence (PRT-07): the caller's own acknowledgments only — there is no user parameter, it is always "me".</summary>
internal sealed class PersonalEvidence(AudDbContext db, AudAccess access, IAttestationEvidence evidence, IExportRenderer renderer, IFileService files, IUnitOfWork uow,
    IAuditWriter audit, AuditExports exports, TenantTime time, IClock clock)
{
    public async Task<ExportLogDto> CreateAsync(PersonalBody b, CancellationToken ct)
    {
        var me = access.Me;
        var lang = access.Language;
        var format = b.Format ?? "both";
        if (format is not ("pdf" or "csv" or "both")) throw new EpmsProblemException(400, "format_invalid");
        if (b.From is { } f0 && b.To is { } t0 && f0 > t0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["period"] = ["invalid"] });
        var rows = (await evidence.RowsAsync(EvidenceScopes.User, me.ToString(), ct))
            .Where(r => r.Status != "cancelled")
            .Where(r => b.From is not { } f || (r.CompletedAt ?? r.AssignedAt) >= new DateTimeOffset(f.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
            .Where(r => b.To is not { } t || (r.CompletedAt ?? r.AssignedAt) <= new DateTimeOffset(t.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero))
            .OrderByDescending(r => r.CompletedAt ?? r.AssignedAt).ToList();
        string T(string en, string arText) => lang == "ar" ? arText : en;
        var table = new ExportTable(AudText.Get("personal.title", lang),
            [T("Document", "الوثيقة"), T("Title", "العنوان"), T("Version", "الإصدار"), T("Language", "اللغة"), T("Status", "الحالة"), T("Acknowledged at", "وقت الإقرار"),
                T("Statement hash", "بصمة الإقرار"), T("Quiz score", "درجة الاختبار"), T("Method", "الطريقة")],
            rows.Select(r => (IReadOnlyList<object?>)[r.DocumentCode, r.DocumentTitle, r.Version, r.Language, r.Status, r.CompletedAt, r.StatementHash, r.QuizScore,
                r.Offline ? T("Offline", "دون اتصال") : T("Online", "عبر الإنترنت")]).ToList());
        var doc = new ExportDocument(AudText.Get("personal.title", lang), lang,
            [(T("Person", "الشخص"), access.Name ?? ""), (T("Records", "السجلات"), rows.Count.ToString(CultureInfo.InvariantCulture)),
                (T("Period", "الفترة"), $"{b.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "…"} → {b.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? time.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}")],
            [table]);
        var stamp = clock.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        var stored = new List<(Guid Id, string Name, long Size, string Sha)>();
        foreach (var fmt in format == "both" ? new[] { "pdf", "csv" } : [format])
        {
            var (bytes, type, ext) = await renderer.RenderAsync(doc, fmt, ct);
            var name = $"my-acknowledgments-{stamp}.{ext}";
            stored.Add((await files.StoreGeneratedAsync("aud", me.ToString(), name, type, bytes, ct), name, bytes.Length, Hex.Sha256(bytes)));
        }
        var log = new ExportLog
        {
            Id = Guid.CreateVersion7(), Kind = "personal_evidence", RequestedBy = me, RequestedAt = clock.UtcNow, Status = "done", FileIds = [.. stored.Select(s => s.Id)],
            FileNames = [.. stored.Select(s => s.Name)], SizeBytes = stored.Sum(s => s.Size), Sha256 = string.Join(",", stored.Select(s => s.Sha)), RowCount = rows.Count,
            FinishedAt = clock.UtcNow, ExpiresAt = clock.UtcNow + EvidenceService.Keep,
            Params = JsonSerializer.Serialize(new { b.From, b.To, format }, JsonSerializerOptions.Web),
        };
        await uow.ExecuteAsync(_ =>
        {
            db.Exports.Add(log);
            audit.Record("export.personal_evidence", "personal_evidence", log.Id.ToString(), after: new { rows = rows.Count, b.From, b.To, format });
            return Task.CompletedTask;
        }, ct);
        return await exports.DtoAsync(log, ct);
    }
}

/// <summary>Daily: pack and export files older than 90 days are deleted; the rows stay with their hashes (tombstones). Legal holds extend packs.</summary>
internal sealed class ExpireExportsJob(AudDbContext db, IFileService files, IRetentionQuery retention, IDocumentCatalogue catalogue, IUnitOfWork uow, IAuditWriter audit,
    IClock clock, ILogger<ExpireExportsJob> log) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var now = clock.UtcNow;
        foreach (var p in await db.Packs.AsNoTracking().Where(p => p.Status == "done" && p.ExpiresAt <= now).Take(500).ToListAsync(ct))
        {
            if (p.Contents.Contains(EvidenceContents.AuditExtract) && p.ScopeType == EvidenceScopeTypes.Documents && await HeldAsync(p.ScopeRefs, ct))
            {
                await uow.ExecuteAsync(async c => { var x = await db.Packs.FirstAsync(y => y.Id == p.Id, c); x.ExpiresAt = now.AddDays(90); }, ct);
                continue;
            }
            foreach (var f in new[] { p.PdfFileId, p.ZipFileId }.OfType<Guid>())
                try { await files.DeleteAsync(f, "evidence_pack_expired", ct); }
                catch (EpmsProblemException e) { log.LogWarning("Could not delete pack file {File}: {Code}", f, e.Code); }
            await uow.ExecuteAsync(async c =>
            {
                var x = await db.Packs.FirstAsync(y => y.Id == p.Id, c);
                (x.Status, x.PdfFileId, x.ZipFileId) = ("expired", null, null);
                audit.Record("evidence.pack_expired", "evidence_pack", x.Id.ToString(), after: new { x.ManifestSha256, x.PdfSha256, x.ZipSha256 });
            }, ct);
        }
        foreach (var e in await db.Exports.AsNoTracking().Where(e => e.Status == "done" && e.ExpiresAt <= now && e.Kind != "evidence_pack").Take(500).ToListAsync(ct))
        {
            foreach (var f in e.FileIds)
                try { await files.DeleteAsync(f, "export_expired", ct); }
                catch (EpmsProblemException ex) { log.LogWarning("Could not delete export file {File}: {Code}", f, ex.Code); }
            await uow.ExecuteAsync(async c => { var x = await db.Exports.FirstAsync(y => y.Id == e.Id, c); x.Status = "expired"; }, ct);
        }
        await uow.ExecuteAsync(async c =>
        {
            foreach (var x in await db.Exports.Where(e => e.Kind == "evidence_pack" && e.Status == "done" && e.ExpiresAt <= now).ToListAsync(c)) x.Status = "expired";
        }, ct);
    }

    private async Task<bool> HeldAsync(IEnumerable<string> refs, CancellationToken ct)
    {
        foreach (var r in refs)
        {
            var d = Guid.TryParse(r, out var id) ? await catalogue.GetAsync(id, ct) : await catalogue.GetByCodeAsync(r, ct);
            if (d is not null && await retention.IsUnderLegalHoldAsync(d.Id, ct)) return true;
        }
        return false;
    }
}
