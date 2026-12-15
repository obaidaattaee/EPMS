using System.Globalization;
using System.Text;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Epms.Modules.Aud.Application;

/// <summary>
/// M18 seed (§11), demo tenant only and idempotent: 30 days of back-filled audit history in the mockup's action families (incl. read_restricted,
/// config.*, role.*, export.* and one TEN-09 operator session) on the real chain, chain status verified, one anchor per day chained to the
/// previous, one expired and one pending elevated-access request, and (Development, unless Epms:Audit:SeedDemoPacks=false) the three mockup packs
/// queued for real generation.
/// </summary>
internal static class AudSeeder
{
    // mock.js auditActions: action, actor handle, object label.
    private static readonly (string Action, string Actor, string Label)[] Actions =
    [
        ("document.publish", "u05", "PRC-IT-0014 v2.0"), ("attestation.complete", "u01", "POL-HR-0003 v5.0"), ("workflow.approve", "u04", "STD-IT-0010 v2.0"),
        ("document.read_restricted", "u02", "POL-FN-0009 v4.0"), ("config.update", "u09", "SSO · Entra ID"), ("export.evidence", "u07", "CSCF · Governance"),
        ("exception.request", "u03", "EXC-0049"), ("role.assign", "u09", "u21 → author"), ("document.submit", "u03", "POL-IT-0012 v4.0"),
        ("mapping.create", "u06", "POL-IT-0012 §3.5 → CSC-1-4"), ("attestation.decline", "u01", "POL-HR-0008 v1.2"), ("user.deprovision", "u09", "u29 (SCIM)"),
        ("workflow.return", "u04", "PRC-IS-0007 v1.5"), ("document.retire", "u05", "POL-IT-0004 v2.0"), ("operator.access_approve", "u09", "Ops ticket #4471"),
        ("ai.answer", "u01", "Q: personal email?"), ("campaign.create", "u05", "Security Awareness Q4"), ("config.update", "u05", "Reminder rules"),
        ("attestation.complete", "u02", "POL-IT-0012 v3.1"), ("document.read_restricted", "u06", "POL-FN-0009 v4.0"), ("document.published", "u05", "POL-IT-0012 v3.1"),
        ("security.policy_changed", "u09", "Password policy"), ("sso.idp_updated", "u09", "Entra ID"), ("integration.webhook_added", "u09", "HR webhook"),
    ];

    private static readonly Dictionary<string, string> Emails = new()
    {
        ["u01"] = "sara.alqahtani@nour.example", ["u02"] = "khalid.alotaibi@nour.example", ["u03"] = "noura.alharbi@nour.example",
        ["u04"] = "faisal.alshehri@nour.example", ["u05"] = "reem.aldosari@nour.example", ["u06"] = "omar.alzahrani@nour.example",
        ["u07"] = "lina.haddad@nour.example", ["u09"] = "abdullah.almutairi@nour.example", ["u10"] = "john.carter@",
    };

    public static async Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct)
    {
        await using var scope = await services.GetRequiredService<ITenantScopeFactory>().CreateAsync(tenant.Id, "seed", ct);
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AudDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Epms.Modules.Aud.Seed");
        var clock = sp.GetRequiredService<IClock>();

        // The settings row marks a seeded tenant (idempotent: a second seed run changes nothing).
        if (await db.Settings.AnyAsync(ct)) return;
        await uow.ExecuteAsync(_ =>
        {
            db.Settings.Add(new AudSettings { RetentionYears = RetentionPlan.MinimumYears, ElevatedMaxDays = ElevatedWindow.DefaultMaxDays, UpdatedAt = clock.UtcNow });
            return Task.CompletedTask;
        }, ct);
        if (tenant.Slug == "nour")
        {
            var people = await PeopleAsync(sp.GetRequiredService<IUserDirectory>(), ct);
            await BackfillAsync(sp, people, clock.UtcNow, ct);
            await SeedGrantsAsync(sp, people, clock.UtcNow, ct);
            await sp.GetRequiredService<ChainService>().VerifyAsync(full: true, announce: false, ct);
            try { await SeedAnchorsAsync(sp, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The WORM bucket (S3 Object Lock) may be unavailable on a developer machine; anchors then start with the daily job.
                log.LogWarning(e, "Seeding audit anchors failed; the daily aud.anchor job will write them.");
            }
            var env = sp.GetService<IHostEnvironment>();
            if (env?.IsDevelopment() == true && sp.GetRequiredService<IConfiguration>()["Epms:Audit:SeedDemoPacks"] != "false")
                await SeedPacksAsync(sp, people, ct);
        }
        else await sp.GetRequiredService<ChainService>().VerifyAsync(full: true, announce: false, ct);
    }

    private static async Task<Dictionary<string, Guid>> PeopleAsync(IUserDirectory users, CancellationToken ct)
    {
        var people = new Dictionary<string, Guid>();
        foreach (var (handle, email) in Emails)
            if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.StartsWith(email, StringComparison.OrdinalIgnoreCase)) is { } u) people[handle] = u.Id;
        return people;
    }

    /// <summary>mock.js vol(): busier on weekdays; a few events per hour of the working day. Deterministic (seeded random).</summary>
    private static async Task BackfillAsync(IServiceProvider sp, Dictionary<string, Guid> people, DateTimeOffset now, CancellationToken ct)
    {
        var backfill = sp.GetRequiredService<IAuditBackfill>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var rnd = new Random(18);
        for (var day = 30; day >= 1; day--)
        {
            var date = now.UtcDateTime.Date.AddDays(-day);
            var weekend = date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;
            var count = weekend ? 12 + rnd.Next(8) : 45 + rnd.Next(30);
            await uow.ExecuteAsync(_ =>
            {
                for (var i = 0; i < count; i++)
                {
                    var (action, actor, label) = Actions[rnd.Next(Actions.Length)];
                    var at = new DateTimeOffset(date.AddHours(6 + rnd.Next(12)).AddMinutes(rnd.Next(60)).AddSeconds(rnd.Next(60)), TimeSpan.Zero);
                    var actorId = people.TryGetValue(actor, out var id) ? id.ToString() : null;
                    var objectType = action.Split('.')[0];
                    backfill.RecordAt(at, actorId, actorId is null ? "system" : "user", action, objectType, label.Split(' ')[0],
                        action.EndsWith("update", StringComparison.Ordinal) || action.EndsWith("publish", StringComparison.Ordinal)
                            ? new { status = action.EndsWith("publish", StringComparison.Ordinal) ? "approved" : "previous" } : null,
                        new { code = label, status = action.EndsWith("publish", StringComparison.Ordinal) ? "published" : null },
                        $"10.20.{1 + rnd.Next(7)}.{40 + rnd.Next(200)}", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
                }
                // TEN-09: one operator support session, approved by the Tenant Admin, with its reads.
                if (day == 9)
                {
                    var t0 = new DateTimeOffset(date.AddHours(10), TimeSpan.Zero);
                    var admin = people.GetValueOrDefault("u09").ToString();
                    backfill.RecordAt(t0, admin, "user", "operator.access_approve", "operator_access", "OPS-4471", null, new { code = "Ops ticket #4471", minutes = 120 }, "10.20.1.9", null);
                    backfill.RecordAt(t0.AddMinutes(5), "operator:ahmed.support", "operator", "operator.access_session_started", "operator_access", "OPS-4471", null,
                        new { code = "Ops ticket #4471" }, "203.0.113.24", "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 Version/17.5 Safari/605.1.15");
                    backfill.RecordAt(t0.AddMinutes(22), "operator:ahmed.support", "operator", "operator.config_viewed", "config", "notifications", null, new { code = "Notification settings" },
                        "203.0.113.24", null);
                    backfill.RecordAt(t0.AddMinutes(48), "operator:ahmed.support", "operator", "operator.access_session_ended", "operator_access", "OPS-4471", null,
                        new { code = "Ops ticket #4471" }, "203.0.113.24", null);
                }
                return Task.CompletedTask;
            }, ct);
        }
    }

    private static async Task SeedGrantsAsync(IServiceProvider sp, Dictionary<string, Guid> people, DateTimeOffset now, CancellationToken ct)
    {
        if (!people.TryGetValue("u06", out var omar) || !people.TryGetValue("u07", out var lina) || !people.TryGetValue("u09", out var admin)) return;
        var db = sp.GetRequiredService<AudDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var auditor = people.GetValueOrDefault("u10", lina);
        await uow.ExecuteAsync(_ =>
        {
            db.Grants.Add(new ElevatedAccess
            {
                Id = Guid.CreateVersion7(), GranteeId = lina, ClassificationCeiling = Classifications.Restricted, OrgUnits = ["FIN"], Reason = "Q3 external audit sample (Finance)",
                RequestedBy = omar, ApproverId = admin, Status = ElevatedStatus.Expired, DurationDays = 14, RequestedAt = now.AddDays(-60), DecidedAt = now.AddDays(-59),
                StartsAt = now.AddDays(-59), EndsAt = now.AddDays(-45),
            });
            db.Grants.Add(new ElevatedAccess
            {
                Id = Guid.CreateVersion7(), GranteeId = auditor, ClassificationCeiling = Classifications.Restricted, OrgUnits = ["FIN"],
                Reason = "External auditor: year-end controls testing", RequestedBy = omar, Status = ElevatedStatus.Pending, DurationDays = 14, RequestedAt = now.AddHours(-3),
            });
            return Task.CompletedTask;
        }, ct);
    }

    /// <summary>One anchor per day for the last 30 days: each day's head (the highest seq recorded by the end of that day), chained to the previous anchor.</summary>
    private static async Task SeedAnchorsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AudDbContext>();
        var session = sp.GetRequiredService<DbSession>();
        var worm = sp.GetRequiredService<IWormStore>();
        var signer = sp.GetRequiredService<IEvidenceSigner>();
        var time = sp.GetRequiredService<TenantTime>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var tenantId = sp.GetRequiredService<ITenantContext>().TenantId;
        var cert = await signer.CertificateAsync(ct);
        var fingerprint = cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant();
        byte[]? prev = null;
        for (var day = 30; day >= 0; day--)
        {
            var date = time.Today.AddDays(-day);
            var end = new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            long seq = 0;
            byte[]? hash = null;
            var conn = await session.OpenAsync(ct);
            await using (var cmd = new NpgsqlCommand("SELECT seq, hash FROM kernel.audit_event WHERE tenant_id = kernel.current_tenant() AND at < $1 ORDER BY seq DESC LIMIT 1", conn))
            {
                cmd.Parameters.Add(new NpgsqlParameter { Value = end });
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct)) (seq, hash) = (r.GetInt64(0), (byte[])r[1]);
            }
            var body = AnchorDocument.Body(tenantId, date, seq, hash, prev);
            var signed = AnchorDocument.Signed(body, Convert.ToBase64String(await signer.SignDetachedAsync(Encoding.UTF8.GetBytes(body), ct)), cert.Subject, fingerprint);
            var key = AnchorDocument.ObjectKey(tenantId, date);
            var until = time.Now.AddYears(RetentionPlan.MinimumYears);
            try { await worm.PutAsync(key, Encoding.UTF8.GetBytes(signed), until, ct); }
            catch (WormViolationException) { /* a re-seeded database: the locked object stays; the row still records today's computation */ }
            var anchorHash = AnchorDocument.Hash(body);
            var row = new AnchorRow { Date = date, HeadSeq = seq, HeadHash = hash, PrevAnchorHash = prev, AnchorHash = anchorHash, ObjectKey = key, ObjectLockUntil = until, CreatedAt = time.Now };
            await uow.ExecuteAsync(_ => { db.Anchors.Add(row); return Task.CompletedTask; }, ct);
            prev = anchorHash;
        }
    }

    private static async Task SeedPacksAsync(IServiceProvider sp, Dictionary<string, Guid> people, CancellationToken ct)
    {
        var frameworks = await sp.GetRequiredService<IFrameworkQuery>().ListAsync(true, ct);
        var cscf = frameworks.FirstOrDefault(f => f.Short.Contains("CSCF", StringComparison.OrdinalIgnoreCase)) ?? frameworks.FirstOrDefault();
        var campaign = (await sp.GetRequiredService<Epms.Modules.Att.Contracts.IAttestationReader>().CampaignsAsync(ct))
            .FirstOrDefault(c => c.NameEn.Contains("Code of Conduct", StringComparison.OrdinalIgnoreCase));
        var today = sp.GetRequiredService<TenantTime>().Today;
        var ytd = new DateOnly(today.Year, 1, 1);
        var requests = new List<(string Handle, EvidencePackRequest Request)>();
        if (cscf is not null)
            requests.Add(("u07", new EvidencePackRequest(EvidenceScopeTypes.Framework, [cscf.Id.ToString()], ytd, today,
                [EvidenceContents.Versions, EvidenceContents.Approvals, EvidenceContents.Attestations, EvidenceContents.Exceptions, EvidenceContents.Mappings], "en", "framework_readiness")));
        if (campaign is not null)
            requests.Add(("u06", new EvidencePackRequest(EvidenceScopeTypes.Campaign, [campaign.Id.ToString()], ytd, today, [EvidenceContents.Attestations], "en", "campaign_evidence")));
        requests.Add(("u05", new EvidencePackRequest(EvidenceScopeTypes.Documents, ["POL-IT-0012"], ytd.AddYears(-2), today, [EvidenceContents.Versions, EvidenceContents.Approvals], "en",
            "document_versions")));
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Epms.Modules.Aud.Seed");
        foreach (var (handle, request) in requests)
        {
            if (!people.TryGetValue(handle, out var user)) continue;
            try
            {
                await sp.GetRequiredService<AudRunAs>().ExecuteAsync(user, "seed", s => s.GetRequiredService<IEvidencePackService>().RequestAsync(request, ct), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Seeding the evidence pack for {Handle} failed", handle);
            }
        }
    }
}
