using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Versions.Application;

public sealed record HashCheckResult(int Checked, IReadOnlyList<Guid> Mismatched);

/// <summary>
/// Recomputes the content hash of every frozen version (WF-06, nightly per tenant). The database already refuses writes to frozen
/// content; this catches anything that slipped past it (manual DB edits, restores from backup) and raises an alert.
/// </summary>
public sealed class HashVerifier(VerDbContext db, IVersionContentSource content, IDocumentCatalogue docs, IUnitOfWork uow, IAuditWriter audit,
    ILogger<HashVerifier> log, Epms.Modules.Iam.Contracts.IUserDirectory users, Epms.Kernel.Notifications.INotifier notifier)
{
    /// <summary>The audit integrity permission (M18 "audit.verify"): the people who watch tamper evidence get the alert (G-M05-3).</summary>
    internal const string AlertPermission = "audit.verify";

    public async Task<HashCheckResult> VerifyAllAsync(CancellationToken ct)
    {
        var frozen = await db.Versions.AsNoTracking()
            .Where(v => v.ContentHash != null && v.Status != VersionStatuses.Draft && v.Status != VersionStatuses.InReview)
            .Select(v => new { v.Id, v.DocumentId, v.ChangeClass, v.ContentHash, v.Label }).ToListAsync(ct);
        var bad = new List<Guid>();
        List<Guid>? recipients = null;
        foreach (var v in frozen)
        {
            var actual = VersionHash.Compute(await content.GetSnapshotAsync(v.Id, ct), v.ChangeClass);
            if (actual.AsSpan().SequenceEqual(v.ContentHash)) continue;
            bad.Add(v.Id);
            var code = (await docs.GetAsync(v.DocumentId, ct))?.Code ?? v.DocumentId.ToString();
            log.LogError("Nightly hash check: version {VersionId} ({Code} v{Label}) no longer matches its stored hash", v.Id, code, v.Label);
            recipients ??= (await users.ListByPermissionAsync(AlertPermission, ct)).Select(u => u.Id).Distinct().ToList();
            await uow.ExecuteAsync(async c =>
            {
                audit.Record("ver.hash_mismatch", "lib.document", code, null,
                    new { version = v.Id, step = "nightly", stored = VersionHash.Hex(v.ContentHash!), actual = VersionHash.Hex(actual) });
                // G-M05-3: an alert, not only a log line and an audit entry (deduplicated per version and stored hash).
                if (recipients.Count > 0)
                    await notifier.RaiseAsync(new Epms.Kernel.Notifications.NotificationRequest("version.hash_mismatch", recipients,
                        new Epms.Kernel.Notifications.NotificationObject("document", code), new Dictionary<string, string> { ["version"] = v.Label ?? "" },
                        $"ver:{v.Id:N}:hash:{VersionHash.Hex(v.ContentHash!)[..16]}"), c);
            }, ct);
        }
        return new HashCheckResult(frozen.Count, bad);
    }
}

/// <summary>Nightly per-tenant run of <see cref="HashVerifier"/>.</summary>
public sealed class HashVerificationJob(IServiceProvider sp) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct) =>
        await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<HashVerifier>(sp).VerifyAllAsync(ct);
}
