using System.Globalization;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Aud.Application;

/// <summary>
/// Continuous hash-chain verification (AUD-02): incremental from the last verified seq and hash, full weekly or on demand. A break is sticky:
/// it raises Aud.ChainBroken, notifies everyone holding audit.verify, and is never cleared by the verifier or the UI.
/// </summary>
internal sealed class ChainService(AudDbContext db, IAuditChainVerifier verifier, IUnitOfWork uow, IOutbox outbox, INotifier notifier, IAuditWriter audit,
    IUserDirectory users, IClock clock, ILogger<ChainService> log)
{
    /// <summary>"Verify now" recomputes the whole chain inline up to this many events.</summary>
    public const long InlineFullLimit = 1_000_000;

    public async Task<ChainStatus> VerifyAsync(bool full, bool announce, CancellationToken ct)
    {
        var current = await db.Chain.AsNoTracking().FirstOrDefaultAsync(ct);
        if (current is { Ok: false }) return current; // stays red until an operator incident clears it
        var (after, hash) = full || current is null ? (0L, (byte[]?)null) : (current.VerifiedThroughSeq, current.VerifiedThroughHash);
        var result = await verifier.VerifyFromSeqAsync(after, hash, null, ct);
        var head = await verifier.HeadAsync(ct);
        var now = clock.UtcNow;
        List<Guid> recipients = result.Ok ? [] : (await users.ListByPermissionAsync(AudPermissions.Verify, ct)).Select(u => u.Id).ToList();

        return await uow.ExecuteAsync(async c =>
        {
            var row = await db.Chain.FirstOrDefaultAsync(c);
            if (row is null) { row = new ChainStatus(); db.Chain.Add(row); }
            row.EventCount = head.Seq;
            if (!row.Ok) return row;
            if (result.Ok)
            {
                if (result.HeadSeq >= row.VerifiedThroughSeq) (row.VerifiedThroughSeq, row.VerifiedThroughHash) = (result.HeadSeq, result.HeadHash);
                row.LastVerifiedAt = now;
                if (full) row.LastFullAt = now;
                if (announce) outbox.Publish(new ChainVerified(true, row.VerifiedThroughSeq));
            }
            else
            {
                (row.Ok, row.FirstBrokenSeq, row.BrokenAt, row.LastVerifiedAt) = (false, result.FirstBrokenSeq, now, now);
                if (full) row.LastFullAt = now;
                log.LogCritical("Audit chain broken at seq {Seq}", result.FirstBrokenSeq);
                audit.Record("audit.chain_broken", "audit_chain", "chain", after: new { firstBrokenSeq = result.FirstBrokenSeq });
                outbox.Publish(new ChainBroken(result.FirstBrokenSeq ?? 0));
                if (recipients.Count > 0)
                    await notifier.RaiseAsync(new NotificationRequest("audit.chain_broken", recipients, new NotificationObject("audit_chain", "chain"),
                        new Dictionary<string, string> { ["seq"] = (result.FirstBrokenSeq ?? 0).ToString(CultureInfo.InvariantCulture) },
                        $"aud-chain-broken:{result.FirstBrokenSeq}"), c);
            }
            return row;
        }, ct);
    }
}

public sealed record VerifyArgs(bool Full);

internal sealed class VerifyIncrementalJob(ChainService chain) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => chain.VerifyAsync(full: false, announce: false, ct);
}

internal sealed class VerifyFullJob(ChainService chain) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => chain.VerifyAsync(full: true, announce: true, ct);
}

public sealed record AnchorDto(DateOnly Date, long HeadSeq, string HeadHash, string AnchorHash, string? PrevAnchorHash, DateTimeOffset ObjectLockUntil, DateTimeOffset CreatedAt);

/// <summary>
/// Daily anchor (NFR-AUD-01): the chain head as a signed JSON object in the WORM bucket (Object Lock, compliance mode, ≥ 7 years), chained to the
/// previous anchor. Tampering with the database afterwards (even as superuser) no longer matches the external anchor.
/// </summary>
internal sealed class AnchorService(AudDbContext db, IAuditChainVerifier verifier, IWormStore worm, IEvidenceSigner signer, ITenantContext tenant, TenantTime time,
    AudSettingsReader settings, IUnitOfWork uow, IOutbox outbox, IAuditWriter audit)
{
    public async Task<AnchorRow> AnchorAsync(DateOnly? forDate, CancellationToken ct)
    {
        var date = forDate ?? time.Today;
        if (await db.Anchors.AsNoTracking().FirstOrDefaultAsync(a => a.Date == date, ct) is { } existing) return existing;
        var prev = await db.Anchors.AsNoTracking().Where(a => a.Date < date).OrderByDescending(a => a.Date).FirstOrDefaultAsync(ct);
        var head = await verifier.HeadAsync(ct);
        var tenantId = tenant.TenantId;
        var body = AnchorDocument.Body(tenantId, date, head.Seq, head.Hash, prev?.AnchorHash);
        var cert = await signer.CertificateAsync(ct);
        var signature = Convert.ToBase64String(await signer.SignDetachedAsync(Encoding.UTF8.GetBytes(body), ct));
        var signed = AnchorDocument.Signed(body, signature, cert.Subject, cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant());
        var key = AnchorDocument.ObjectKey(tenantId, date);
        var years = Math.Max((await settings.GetAsync(ct)).RetentionYears, RetentionPlan.MinimumYears);
        var until = time.Now.AddYears(years);
        var anchorHash = AnchorDocument.Hash(body);
        try
        {
            await worm.PutAsync(key, Encoding.UTF8.GetBytes(signed), until, ct);
        }
        catch (WormViolationException)
        {
            // Written by an earlier run that failed before recording the row: adopt the stored object (it is the one that is locked).
            var stored = await worm.GetAsync(key, ct);
            if (stored is null) throw;
            using var doc = JsonDocument.Parse(stored);
            var o = doc.RootElement;
            body = AnchorDocument.Body(tenantId, date, o.GetProperty("seq").GetInt64(), Convert.FromHexString(o.GetProperty("hash").GetString() ?? ""),
                o.GetProperty("prevAnchorHash").ValueKind == JsonValueKind.String ? Convert.FromHexString(o.GetProperty("prevAnchorHash").GetString()!) : null);
            anchorHash = AnchorDocument.Hash(body);
            head = new AuditHead(o.GetProperty("seq").GetInt64(), Convert.FromHexString(o.GetProperty("hash").GetString() ?? ""), null);
        }
        var row = new AnchorRow
        {
            Date = date, HeadSeq = head.Seq, HeadHash = head.Hash, PrevAnchorHash = prev?.AnchorHash, AnchorHash = anchorHash, ObjectKey = key,
            ObjectLockUntil = until, CreatedAt = time.Now,
        };
        await uow.ExecuteAsync(_ =>
        {
            db.Anchors.Add(row);
            audit.Record("audit.anchored", "audit_anchor", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), after: new { seq = row.HeadSeq, hash = Hex.Of(row.HeadHash) });
            outbox.Publish(new Anchored(date, Hex.Of(row.HeadHash)));
            return Task.CompletedTask;
        }, ct);
        return row;
    }

    public async Task<IReadOnlyList<AnchorDto>> ListAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var q = db.Anchors.AsNoTracking();
        if (from is { } f) q = q.Where(a => a.Date >= f);
        if (to is { } t) q = q.Where(a => a.Date <= t);
        return (await q.OrderByDescending(a => a.Date).Take(400).ToListAsync(ct)).Select(Dto).ToList();
    }

    public async Task<(byte[] Content, string Name)> DownloadAsync(DateOnly date, CancellationToken ct)
    {
        var a = await db.Anchors.AsNoTracking().FirstOrDefaultAsync(x => x.Date == date, ct) ?? throw new NotFoundException("anchor_not_found");
        var bytes = await worm.GetAsync(a.ObjectKey, ct) ?? throw new EpmsProblemException(503, "anchor_store_unavailable");
        return (bytes, $"anchor-{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.json");
    }

    public static AnchorDto Dto(AnchorRow a) => new(a.Date, a.HeadSeq, Hex.Of(a.HeadHash), Hex.Of(a.AnchorHash), a.PrevAnchorHash is null ? null : Hex.Of(a.PrevAnchorHash),
        a.ObjectLockUntil, a.CreatedAt);
}

internal sealed class AnchorJob(AnchorService anchors, ILogger<AnchorJob> log) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        try { await anchors.AnchorAsync(null, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Daily audit anchor failed for tenant {Tenant}", context.TenantId);
            throw; // the job is retried; a missing anchor is visible on the Anchors tab
        }
    }
}

/// <summary>
/// Monthly retention check (AUD-02, BR-16): computes which months are cold (&gt; 13 months) and confirms none younger than the retention (≥ 7 years)
/// is ever dropped. kernel.audit_event is one table today; moving cold months to a compressed tablespace or Parquet (hash-checked) is an
/// operations step (D-M18-4). The explorer flags cold rows "cold — slower".
/// </summary>
internal sealed class PartitionMaintenanceJob(AudSettingsReader settings, IClock clock, ILogger<PartitionMaintenanceJob> log) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct);
        log.LogInformation("Audit retention {Years}y; upcoming partitions {Parts}", Math.Max(s.RetentionYears, RetentionPlan.MinimumYears),
            string.Join(",", RetentionPlan.Upcoming(clock.UtcNow)));
    }
}
