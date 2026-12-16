using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Search;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenSearch.Client;
using StackExchange.Redis;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Core;

namespace Epms.Modules.Ten.Application;

/// <summary>TEN-08 entry point: exact name check, status → terminating, export job queued.</summary>
public sealed class TerminationService(PlatformDb db, OperatorContext ctx, OperatorAudit audit, TenantScopes scopes, TenantQueries queries, IJobScheduler jobs,
    ITenantDirectoryReader directory, IOptions<TenOptions> options, IObjectStore store, IClock clock)
{
    public async Task<TenantDetail> StartAsync(Guid id, TerminateRequest req, CancellationToken ct)
    {
        var op = ctx.Required;
        var retention = Math.Max(0, options.Value.RetentionDays);
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = (await Sql.ListAsync(conn, tx, "SELECT name_en, status FROM kernel.tenant WHERE id = $1 FOR UPDATE", r => (r.GetString(0), r.GetString(1)), ct, id)).FirstOrDefault();
            if (t.Item1 is null) throw new NotFoundException();
            if (!ConfirmName.Matches(req.ConfirmName, t.Item1)) throw new EpmsProblemException(422, "confirm_name_mismatch");
            if (t.Item2 is TenantStatuses.Terminating or TenantStatuses.Purged or TenantStatuses.Provisioning) throw new EpmsProblemException(409, "invalid_tenant_status");
            await Sql.ExecAsync(conn, tx, "UPDATE kernel.tenant SET status = 'terminating' WHERE id = $1", ct, id);
            await Sql.ExecAsync(conn, tx, """
                INSERT INTO ten.termination (tenant_id, requested_by, requested_at, confirmed_name, status, retention_days) VALUES ($1, $2, $3, $4, 'exporting', $5)
                """, ct, id, op.ActorId, clock.UtcNow, req.ConfirmName, retention);
            await audit.PlatformAsync(op, "tenant.termination_started", "tenant", id.ToString(), id, new { status = t.Item2 }, new { retention_days = retention }, ct, conn, tx);
            return true;
        }, ct);
        directory.Invalidate();
        await scopes.RunAsync(id, op, async (sp, c) => await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
        {
            sp.GetRequiredService<Epms.Kernel.Audit.IAuditWriter>().Record("tenant.termination_started", "tenant", id.ToString(), after: new { retention_days = retention });
            sp.GetRequiredService<IOutbox>().Publish(new TenantTerminationStarted(id, retention));
            return Task.CompletedTask;
        }, c), ct);
        jobs.EnqueueForTenant<TenantExportJob>(id, $"ten.export:{id}");
        return await queries.DetailAsync(id, ct);
    }

    /// <summary>Runs the purge now when it is due (retention passed, no legal hold); otherwise explains why not.</summary>
    public async Task<TenantDetail> PurgeNowAsync(Guid id, CancellationToken ct)
    {
        _ = ctx.Required;
        await using (var conn = await db.OpenAsync(ct))
        {
            var t = (await Sql.ListAsync(conn, null, "SELECT status, purge_after, legal_hold FROM ten.termination WHERE tenant_id = $1",
                r => (r.GetString(0), r.D(1), r.GetBoolean(2)), ct, id)).FirstOrDefault();
            if (t.Item1 is null) throw new NotFoundException();
            if (t.Item3) throw new EpmsProblemException(409, "legal_hold");
            if (t.Item1 != "retention" || t.Item2 is null || t.Item2 > clock.UtcNow) throw new EpmsProblemException(409, "retention_window_open");
        }
        jobs.EnqueueForTenant<TenantPurgeJob>(id, $"ten.purge:{id}:{clock.UtcNow:yyyyMMddHHmm}");
        return await queries.DetailAsync(id, ct);
    }

    public async Task<(byte[] Content, string Name, string Type)> DownloadAsync(Guid id, string what, CancellationToken ct)
    {
        _ = ctx.Required;
        await using var conn = await db.OpenAsync(ct);
        var t = (await Sql.ListAsync(conn, null, "SELECT export_key, certificate_key, (SELECT slug FROM kernel.tenant WHERE id = $1) FROM ten.termination WHERE tenant_id = $1",
            r => (r.S(0), r.S(1), r.GetString(2)), ct, id)).FirstOrDefault();
        var key = what == "export" ? t.Item1 : t.Item2;
        if (key is null) throw new NotFoundException();
        var bytes = await store.GetAsync(key, ct) ?? throw new NotFoundException();
        await audit.PlatformAsync(ctx.Required, $"tenant.{what}_downloaded", "tenant", id.ToString(), id, null, null, ct);
        return what == "export" ? (bytes, $"{t.Item3}-export.zip", "application/zip") : (bytes, $"{t.Item3}-deletion-certificate.pdf", "application/pdf");
    }
}

/// <summary>
/// TEN-08 full export (NFR-POR-01), in the terminating tenant's scope: every tenant table as JSON lines (the kernel-level contributor covering all
/// modules), original files, plus <see cref="IExportContributor"/> parts; a manifest with SHA-256 per entry. Scanned, stored in the platform
/// store, then the retention window starts (0 days: purge right away).
/// </summary>
public sealed class TenantExportJob(DbSession session, IUnitOfWork uow, ITenantContext tenant, IFileService files, IObjectStore store, IMalwareScanner scanner,
    PlatformDb db, OperatorAudit audit, IJobScheduler jobs, IClock clock, IServiceProvider sp, ILogger<TenantExportJob> log) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var id = tenant.TenantId;
        var manifest = new List<object>();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, byte[] content)
            {
                var e = zip.CreateEntry(path, CompressionLevel.Optimal);
                using (var s = e.Open()) s.Write(content);
                manifest.Add(new { path, bytes = content.LongLength, sha256 = Convert.ToHexStringLower(SHA256.HashData(content)) });
            }

            // 1. Every table with a tenant_id the app role can read (RLS: this tenant only). Speak-up tables need the system mode to be readable.
            var fileIds = new List<Guid>();
            await uow.ExecuteAsync(async c =>
            {
                var conn = await session.OpenAsync(c);
                await Sql.ExecAsync(conn, session.Transaction, "SELECT set_config('app.vio_mode', 'system', true)", c);
                var tables = await Sql.ListAsync(conn, session.Transaction, """
                    SELECT format('%I.%I', n.nspname, cl.relname), n.nspname || '.' || cl.relname FROM pg_class cl
                    JOIN pg_namespace n ON n.oid = cl.relnamespace
                    JOIN pg_attribute a ON a.attrelid = cl.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
                    WHERE cl.relkind IN ('r', 'p') AND NOT cl.relispartition AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                      AND n.nspname NOT LIKE 'hangfire%' AND has_table_privilege(cl.oid, 'SELECT')
                    ORDER BY 2
                    """, r => (r.GetString(0), r.GetString(1)), c);
                foreach (var (q, name) in tables)
                {
                    var sb = new StringBuilder();
                    await using (var cmd = Sql.Cmd(conn, session.Transaction, $"SELECT row_to_json(x)::text FROM {q} x WHERE x.tenant_id = $1", id))
                    await using (var r = await cmd.ExecuteReaderAsync(c))
                        while (await r.ReadAsync(c)) sb.Append(r.GetString(0)).Append('\n');
                    if (sb.Length > 0) Add($"data/{name}.jsonl", Encoding.UTF8.GetBytes(sb.ToString()));
                }
                fileIds = await Sql.ListAsync(conn, session.Transaction, "SELECT id FROM kernel.file_object WHERE status = 'clean' ORDER BY created_at", r => r.GetGuid(0), c);
            }, ct);

            // 2. Original files (decrypted with the tenant key while it still exists).
            foreach (var fid in fileIds)
            {
                try
                {
                    var (content, name, _) = await files.OpenReadAsync(fid, ct);
                    using var ms = new MemoryStream();
                    await content.CopyToAsync(ms, ct);
                    Add($"files/{fid}/{SafeName(name)}", ms.ToArray());
                }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Export skipped an unreadable file: {Message}", e.Message); }
            }

            // 3. Module contributors (readable PDFs/CSVs).
            foreach (var contributor in sp.GetServices<IExportContributor>())
                await foreach (var part in contributor.ContributeAsync(ct))
                    Add($"modules/{contributor.Module}/{part.Path.TrimStart('/')}", part.Content);

            var m = JsonSerializer.SerializeToUtf8Bytes(new { tenant = tenant.Tenant!.Slug, tenant_id = id, generated_at = clock.UtcNow, format = "epms-export/1", entries = manifest },
                new JsonSerializerOptions { WriteIndented = true });
            var me = zip.CreateEntry("manifest.json");
            using (var s = me.Open()) s.Write(m);
        }
        var bytes = buffer.ToArray();
        var scan = await scanner.ScanAsync(bytes, ct);
        if (!scan.Clean) throw new InvalidOperationException("Export failed the malware scan.");
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var key = $"platform/terminations/{id}/export-{clock.UtcNow:yyyyMMddHHmmss}.zip";
        await store.PutAsync(key, bytes, ct);

        var retention = 0;
        await db.InTransactionAsync(async (conn, tx) =>
        {
            retention = (int)await Sql.ScalarLongAsync(conn, tx, "SELECT retention_days FROM ten.termination WHERE tenant_id = $1", ct, id);
            await Sql.ExecAsync(conn, tx, """
                UPDATE ten.termination SET export_key = $2, export_sha256 = $3, export_bytes = $4, status = 'retention', purge_after = $5 WHERE tenant_id = $1
                """, ct, id, key, sha, (long)bytes.Length, clock.UtcNow.AddDays(retention));
            await audit.PlatformAsync(null, "tenant.export_completed", "tenant", id.ToString(), id, null, new { sha256 = sha, bytes = bytes.Length, entries = manifest.Count }, ct, conn, tx);
            return true;
        }, ct);
        if (retention == 0) jobs.EnqueueForTenant<TenantPurgeJob>(id, $"ten.purge:{id}");
        else jobs.ScheduleForTenant<TenantPurgeJob>(id, $"ten.purge:{id}", TimeSpan.FromDays(retention));
    }

    private static string SafeName(string name)
    {
        var n = Path.GetFileName(name);
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return string.IsNullOrWhiteSpace(n) ? "file" : n;
    }
}

/// <summary>
/// TEN-08 purge after the retention window: blocked by any legal hold (REV-05); otherwise every tenant row (ten.purge_tenant), stored files,
/// search indices, cache keys and the tenant key (crypto-shredding) go; then the deletion certificate is issued.
/// </summary>
public sealed class TenantPurgeJob(DbSession session, ITenantContext tenant, IObjectStore store, PlatformDb db, OperatorAudit audit, IClock clock,
    IServiceProvider sp, IOptions<KernelOptions> kernel, IConnectionMultiplexer redis, ITenantDirectoryReader directory, ILogger<TenantPurgeJob> log) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var id = tenant.TenantId;
        await using (var conn = await db.OpenAsync(ct))
        {
            var due = await Sql.ScalarLongAsync(conn, null,
                "SELECT count(*) FROM ten.termination WHERE tenant_id = $1 AND status IN ('retention', 'blocked') AND purge_after <= $2 AND export_sha256 IS NOT NULL", ct, id, clock.UtcNow);
            if (due == 0) return;
        }

        // Legal holds (REV-05) keep everything.
        var held = false;
        if (sp.GetService<IRetentionQuery>() is { } retention && sp.GetService<IDocumentCatalogue>() is { } docs)
            foreach (var d in await docs.ListIdsAsync(ct))
                if (await retention.IsUnderLegalHoldAsync(d, ct)) { held = true; break; }
        if (held)
        {
            await using var conn = await db.OpenAsync(ct);
            await Sql.ExecAsync(conn, null, "UPDATE ten.termination SET legal_hold = true, status = 'blocked' WHERE tenant_id = $1", ct, id);
            await audit.PlatformAsync(null, "tenant.purge_blocked", "tenant", id.ToString(), id, null, new { reason = "legal_hold" }, ct);
            return;
        }

        // What lives outside Postgres, collected before the rows go.
        var c0 = await session.OpenAsync(ct);
        var keys = await Sql.ListAsync(c0, null, "SELECT storage_key FROM kernel.file_object", r => r.GetString(0), ct);

        long rows;
        await using (var conn = await db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await Sql.ExecAsync(conn, tx, "UPDATE ten.termination SET status = 'purging', legal_hold = false WHERE tenant_id = $1", ct, id);
            rows = await Sql.ScalarLongAsync(conn, tx, "SELECT ten.purge_tenant($1)", ct, id);
            await tx.CommitAsync(ct);
        }
        directory.Invalidate();

        foreach (var k in keys)
        {
            try { await store.DeleteAsync(k, ct); } catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Purge: object not deleted: {Message}", e.Message); }
        }
        foreach (var prefix in new[] { $"t/{id}/" })
            if (store is IPrefixDeletableStore p) await p.DeletePrefixAsync(prefix, ct);
        try
        {
            var client = sp.GetRequiredService<IOpenSearchClient>();
            await client.Indices.DeleteAsync(SearchIndexNames.For(kernel.Value.Search.IndexPrefix, id, "*"), d => d.IgnoreUnavailable().AllowNoIndices(), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Purge: search indices not deleted: {Message}", e.Message); }
        try
        {
            foreach (var ep in redis.GetEndPoints())
            {
                var server = redis.GetServer(ep);
                var keysToDelete = server.Keys(pattern: $"t:{id}:*", pageSize: 500).ToArray();
                if (keysToDelete.Length > 0) await redis.GetDatabase().KeyDeleteAsync(keysToDelete);
            }
        }
        catch (Exception e) when (e is RedisException or NotSupportedException or TimeoutException) { log.LogWarning("Purge: cache keys not deleted: {Message}", e.Message); }

        // Deletion certificate (platform store; it outlives the tenant).
        await using (var conn = await db.OpenAsync(ct))
        {
            var info = (await Sql.ListAsync(conn, null, """
                SELECT t.slug, t.name_en, t.region, x.requested_by, x.export_sha256, x.requested_at FROM kernel.tenant t JOIN ten.termination x ON x.tenant_id = t.id WHERE t.id = $1
                """, r => (Slug: r.GetString(0), Name: r.GetString(1), Region: r.GetString(2), By: r.GetString(3), Sha: r.GetString(4), At: r.GetFieldValue<DateTimeOffset>(5)), ct, id)).First();
            var purgedAt = clock.UtcNow;
            var pdf = DeletionCertificate.Render(id, info.Slug, info.Name, info.Region, info.By, info.At, purgedAt, info.Sha, rows);
            var key = $"platform/terminations/{id}/deletion-certificate.pdf";
            await store.PutAsync(key, pdf, ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await Sql.ExecAsync(conn, tx, "UPDATE ten.termination SET status = 'purged', purged_at = $2, purged_rows = $3, certificate_key = $4 WHERE tenant_id = $1",
                ct, id, purgedAt, rows, key);
            await audit.PlatformAsync(null, "tenant.purged", "tenant", id.ToString(), id, null,
                new { rows, files = keys.Count, certificate_sha256 = Convert.ToHexStringLower(SHA256.HashData(pdf)) }, ct, conn, tx);
            await tx.CommitAsync(ct);
        }
    }
}

/// <summary>Optional object-store capability: delete everything under a prefix (S3 list + delete).</summary>
public interface IPrefixDeletableStore
{
    Task DeletePrefixAsync(string prefix, CancellationToken ct);
}

/// <summary>The deletion certificate (TEN-08): tenant, dates, scope, export manifest hash, operator and a signature over those fields.</summary>
public static class DeletionCertificate
{
    public static string SignatureOf(Guid id, string slug, DateTimeOffset purgedAt, string exportSha, long rows) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}|{slug}|{purgedAt:O}|{exportSha}|{rows}")));

    public static byte[] Render(Guid id, string slug, string name, string region, string by, DateTimeOffset requested, DateTimeOffset purgedAt, string exportSha, long rows)
    {
        var b = new PdfDocumentBuilder();
        var page = b.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        var bold = b.AddStandard14Font(Standard14Font.HelveticaBold);
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        var y = 780.0;
        void Line(string text, double size = 11, bool strong = false)
        {
            page.AddText(Ascii(text), size, new PdfPoint(56, y), strong ? bold : font);
            y -= size + 9;
        }
        Line("EPMS - Certificate of tenant data deletion", 18, true);
        y -= 10;
        Line($"Tenant: {name} ({slug})");
        Line($"Tenant id: {id}");
        Line($"Data region: {region.ToUpperInvariant()}");
        Line($"Termination requested: {requested:yyyy-MM-dd HH:mm} UTC by {by}");
        Line($"Purge completed: {purgedAt:yyyy-MM-dd HH:mm} UTC");
        y -= 6;
        Line("Scope", 12, true);
        Line($"All tenant database rows ({rows}), stored files, search indices, cache entries and the");
        Line("tenant encryption key (crypto-shredding) were deleted. Platform records kept: this");
        Line("certificate, the termination record and the platform audit trail.");
        y -= 6;
        Line("Export manifest (SHA-256)", 12, true);
        Line(exportSha, 9);
        Line("Signature (SHA-256 over tenant id, subdomain, purge time, export hash, rows)", 12, true);
        Line(SignatureOf(id, slug, purgedAt, exportSha, rows), 9);
        return b.Build();
    }

    private static string Ascii(string s) => new(s.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray());
}
