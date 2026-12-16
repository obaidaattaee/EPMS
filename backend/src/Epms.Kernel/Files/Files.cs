using System.Security.Cryptography;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using nClam;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Kernel.Files;

public static class FileStatus
{
    public const string Pending = "pending";
    public const string Quarantined = "quarantined";
    public const string Clean = "clean";
    public const string Rejected = "rejected";
}

public sealed record BeginUploadRequest(string OwnerModule, string? OwnerRef, string Name, string ContentType, long Size);
public sealed record BeginUploadResult(Guid FileId, string UploadUrl, DateTimeOffset ExpiresAt);
public sealed record FileInfoDto(Guid Id, string Name, string ContentType, long Size, string Status, string OwnerModule,
    string? OwnerRef, string? RejectReason, DateTimeOffset CreatedAt, string? DownloadUrl, DateTimeOffset? DownloadExpiresAt)
{
    /// <summary>SHA-256 of the plaintext, hex (set once scanned; version hashes include attachment hashes, WF-06).</summary>
    public string? Sha256 { get; init; }
}

/// <summary>Upload → quarantine → ClamAV → available. Signed short-lived URLs. Per-tenant DEK (NFR-SEC-03, SDC-12).</summary>
public interface IFileService
{
    Task<BeginUploadResult> BeginUploadAsync(BeginUploadRequest request, CancellationToken ct);
    /// <summary>Stores the raw upload in quarantine (used by the upload endpoint behind the signed URL).</summary>
    Task ReceiveAsync(Guid fileId, Stream content, CancellationToken ct);
    /// <summary>Marks the upload complete and schedules the malware scan.</summary>
    Task CompleteAsync(Guid fileId, CancellationToken ct);
    Task<FileInfoDto?> GetAsync(Guid fileId, CancellationToken ct);
    /// <summary>Like <see cref="GetAsync"/>, but only for the user who uploaded the file (null otherwise). Others reach files through their module's access checks.</summary>
    Task<FileInfoDto?> GetOwnUploadAsync(Guid fileId, CancellationToken ct);
    /// <summary>Decrypted content of a clean file. Throws when the file isn't clean.</summary>
    Task<(Stream Content, string Name, string ContentType)> OpenReadAsync(Guid fileId, CancellationToken ct);
    /// <summary>Stores server-generated content (e.g. an import error file) directly as clean.</summary>
    Task<Guid> StoreGeneratedAsync(string ownerModule, string? ownerRef, string name, string contentType, byte[] content, CancellationToken ct);
    /// <summary>Deletes the stored content and the file record (retention purge, M13). Callers check that nothing else uses the file. Audited.</summary>
    Task DeleteAsync(Guid fileId, string reason, CancellationToken ct);
}

[IntegrationEvent("Kernel.FileScanned")]
public sealed record FileScanned(Guid FileId, string OwnerModule, string? OwnerRef) : IntegrationEvent;

[IntegrationEvent("Kernel.FileRejected")]
public sealed record FileRejected(Guid FileId, string Reason) : IntegrationEvent;

/// <summary>S3-compatible object store. Keys always start with the tenant id (SDC-01).</summary>
public interface IObjectStore
{
    Task PutAsync(string key, byte[] content, CancellationToken ct);
    Task<byte[]?> GetAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}

internal sealed class S3ObjectStore(IAmazonS3 s3, IOptions<KernelOptions> options) : IObjectStore
{
    private readonly string _bucket = options.Value.Files.Bucket;
    private bool _ensured;

    private async Task EnsureBucketAsync(CancellationToken ct)
    {
        if (_ensured) return;
        try { await s3.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, ct); }
        catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists") { }
        _ensured = true;
    }

    public async Task PutAsync(string key, byte[] content, CancellationToken ct)
    {
        await EnsureBucketAsync(ct);
        using var ms = new MemoryStream(content);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = key, InputStream = ms, UseChunkEncoding = false }, ct);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken ct)
    {
        try
        {
            using var res = await s3.GetObjectAsync(_bucket, key, ct);
            using var ms = new MemoryStream();
            await res.ResponseStream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    public Task DeleteAsync(string key, CancellationToken ct) => s3.DeleteObjectAsync(_bucket, key, ct);
}

public sealed record ScanResult(bool Clean, string? Threat);

public interface IMalwareScanner
{
    Task<ScanResult> ScanAsync(byte[] content, CancellationToken ct);
}

internal sealed class ClamAvScanner(IOptions<KernelOptions> options) : IMalwareScanner
{
    public async Task<ScanResult> ScanAsync(byte[] content, CancellationToken ct)
    {
        var o = options.Value.Files;
        var clam = new ClamClient(o.ClamAvHost, o.ClamAvPort) { MaxStreamSize = Math.Max(o.MaxUploadBytes, 26214400) };
        var r = await clam.SendAndScanFileAsync(content, ct);
        return r.Result switch
        {
            ClamScanResults.Clean => new ScanResult(true, null),
            ClamScanResults.VirusDetected => new ScanResult(false, r.InfectedFiles?.FirstOrDefault()?.VirusName ?? "virus"),
            _ => throw new InvalidOperationException($"ClamAV scan failed: {r.Result}"), // retried by the job
        };
    }
}

/// <summary>Per-tenant data keys wrapped with the master KEK (AES-256-GCM). Ciphertext = nonce ‖ tag ‖ data.</summary>
public interface ITenantKeyring
{
    Task<(Guid KeyId, byte[] Key)> CurrentAsync(CancellationToken ct);
    Task<byte[]> GetAsync(Guid keyId, CancellationToken ct);
}

internal sealed class TenantKeyring(DbSession session, ITenantContext tenant, IOptions<KernelOptions> options) : ITenantKeyring
{
    private byte[] Kek => Convert.FromBase64String(options.Value.Crypto.MasterKey is { Length: > 0 } k
        ? k : throw new InvalidOperationException("Epms:Crypto:MasterKey is not configured."));

    public async Task<(Guid KeyId, byte[] Key)> CurrentAsync(CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT id, wrapped_key FROM kernel.tenant_key ORDER BY created_at DESC LIMIT 1", conn, session.Transaction))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct)) return (r.GetGuid(0), Crypto.Decrypt(Kek, (byte[])r[1]));

        var id = Guid.CreateVersion7();
        var key = RandomNumberGenerator.GetBytes(32);
        await using var ins = new NpgsqlCommand("INSERT INTO kernel.tenant_key (id, tenant_id, wrapped_key) VALUES ($1, $2, $3)", conn, session.Transaction);
        ins.Parameters.Add(new NpgsqlParameter { Value = id });
        ins.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
        ins.Parameters.Add(new NpgsqlParameter { Value = Crypto.Encrypt(Kek, key) });
        await ins.ExecuteNonQueryAsync(ct);
        return (id, key);
    }

    public async Task<byte[]> GetAsync(Guid keyId, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT wrapped_key FROM kernel.tenant_key WHERE id = $1", conn, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = keyId });
        var wrapped = await cmd.ExecuteScalarAsync(ct) as byte[] ?? throw new NotFoundException();
        return Crypto.Decrypt(Kek, wrapped);
    }
}

public static class Crypto
{
    public static byte[] Encrypt(byte[] key, byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    public static byte[] Decrypt(byte[] key, byte[] data)
    {
        var plain = new byte[data.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain);
        return plain;
    }
}

/// <summary>HMAC-signed, expiring links for upload and download (no bearer tokens in URLs).</summary>
public sealed class UrlSigner(IOptions<KernelOptions> options, IClock clock)
{
    private byte[] Key => Convert.FromBase64String(options.Value.Crypto.UrlSigningKey is { Length: > 0 } k
        ? k : throw new InvalidOperationException("Epms:Crypto:UrlSigningKey is not configured."));

    public (string Query, DateTimeOffset ExpiresAt) Sign(string purpose, Guid tenantId, Guid fileId, TimeSpan ttl)
    {
        var exp = clock.UtcNow.Add(ttl);
        var expUnix = exp.ToUnixTimeSeconds();
        return ($"exp={expUnix}&sig={Signature(purpose, tenantId, fileId, expUnix)}", DateTimeOffset.FromUnixTimeSeconds(expUnix));
    }

    /// <summary>Returns null when valid, else the error code.</summary>
    public string? Validate(string purpose, Guid tenantId, Guid fileId, long exp, string? sig)
    {
        if (string.IsNullOrEmpty(sig)) return "forbidden";
        var expected = Signature(purpose, tenantId, fileId, exp);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(sig))) return "forbidden";
        return clock.UtcNow.ToUnixTimeSeconds() > exp ? "link_expired" : null;
    }

    private string Signature(string purpose, Guid tenantId, Guid fileId, long exp) =>
        Base64Url(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes($"{purpose}|{tenantId}|{fileId}|{exp}")));

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal sealed class FileService(
    DbSession session, IUnitOfWork uow, ITenantContext tenant, ICurrentUser user, IObjectStore store,
    ITenantKeyring keyring, UrlSigner signer, IJobScheduler jobs, IAuditWriter audit, IOptions<KernelOptions> options, PrivacyScope privacy,
    IPlanEntitlements entitlements)
    : IFileService
{
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".bat", ".cmd", ".com", ".msi", ".ps1", ".vbs", ".js", ".jar", ".scr", ".sh" };

    private FilesOptions O => options.Value.Files;

    internal static string QuarantineKey(Guid tenantId, Guid fileId) => $"t/{tenantId}/quarantine/{fileId}";
    internal static string StorageKey(Guid tenantId, Guid fileId) => $"t/{tenantId}/files/{fileId}";

    public async Task<BeginUploadResult> BeginUploadAsync(BeginUploadRequest r, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 255) errors["name"] = ["Name is required (max 255)."];
        if (r.Size <= 0) errors["size"] = ["Size must be positive."];
        if (string.IsNullOrWhiteSpace(r.OwnerModule)) errors["ownerModule"] = ["Owner module is required."];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (r.Size > O.MaxUploadBytes) throw new EpmsProblemException(413, "file_too_large");
        if (BlockedExtensions.Contains(Path.GetExtension(r.Name))) throw new EpmsProblemException(415, "file_type_not_allowed");
        // TEN-05: at 100% storage new uploads are refused (402). Anonymous speak-up evidence is never blocked; generated files
        // (exports, receipts, evidence packs) don't come through here, so reads and exports keep working.
        if (!privacy.Anonymous) await entitlements.CheckCanCreateAsync(QuotaKinds.Storage, r.Size, ct);

        var id = Guid.CreateVersion7();
        var tenantId = tenant.TenantId;
        await uow.ExecuteAsync(async c =>
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO kernel.file_object (id, tenant_id, owner_module, owner_ref, name, content_type, size, storage_key, status, created_by)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,'pending',$9)
                """, session.Connection, session.Transaction);
            cmd.Parameters.Add(new NpgsqlParameter { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = tenantId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = r.OwnerModule });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)r.OwnerRef ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = Path.GetFileName(r.Name) });
            cmd.Parameters.Add(new NpgsqlParameter { Value = string.IsNullOrWhiteSpace(r.ContentType) ? "application/octet-stream" : r.ContentType });
            cmd.Parameters.Add(new NpgsqlParameter { Value = r.Size });
            cmd.Parameters.Add(new NpgsqlParameter { Value = StorageKey(tenantId, id) });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)(privacy.Anonymous ? null : user.UserId) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            await cmd.ExecuteNonQueryAsync(c);
            audit.Record(AuditAction.FileUploaded, "file", id.ToString(), after: new { r.OwnerModule, r.OwnerRef, r.Size });
        }, ct);

        var (query, exp) = signer.Sign("upload", tenantId, id, TimeSpan.FromMinutes(15));
        return new BeginUploadResult(id, $"{O.PublicBaseUrl}/api/v1/kernel/files/{id}/content?{query}", exp);
    }

    public async Task ReceiveAsync(Guid fileId, Stream content, CancellationToken ct)
    {
        var file = await LoadAsync(fileId, ct) ?? throw new NotFoundException();
        if (file.Status != FileStatus.Pending) throw new ConflictException();
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        if (ms.Length > O.MaxUploadBytes || ms.Length > file.Size * 2 + 1024) throw new EpmsProblemException(413, "file_too_large");
        await store.PutAsync(QuarantineKey(tenant.TenantId, fileId), ms.ToArray(), ct);
    }

    public async Task CompleteAsync(Guid fileId, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE kernel.file_object SET status = 'quarantined' WHERE id = $1 AND status = 'pending'", session.Connection, session.Transaction);
            cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
            if (await cmd.ExecuteNonQueryAsync(c) == 0)
            {
                var f = await LoadAsync(fileId, c) ?? throw new NotFoundException();
                if (f.Status != FileStatus.Quarantined) throw new ConflictException();
            }
        }, ct);
        jobs.EnqueueForTenant<FileScanJob>(tenant.TenantId, $"scan:{fileId}", new FileScanJob.Args(fileId));
    }

    public async Task<FileInfoDto?> GetAsync(Guid fileId, CancellationToken ct)
    {
        var f = await LoadAsync(fileId, ct);
        if (f is null) return null;
        string? url = null;
        DateTimeOffset? exp = null;
        if (f.Status == FileStatus.Clean)
        {
            var (q, e) = signer.Sign("download", tenant.TenantId, fileId, TimeSpan.FromMinutes(O.DownloadUrlMinutes));
            (url, exp) = ($"{O.PublicBaseUrl}/api/v1/kernel/files/{fileId}/content?{q}", e);
        }
        return f with { DownloadUrl = url, DownloadExpiresAt = exp };
    }

    public async Task<FileInfoDto?> GetOwnUploadAsync(Guid fileId, CancellationToken ct)
    {
        if (user.UserId is not { Length: > 0 } me) return null;
        var conn = await session.OpenAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT 1 FROM kernel.file_object WHERE id = $1 AND created_by = $2", conn, session.Transaction))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = me, NpgsqlDbType = NpgsqlDbType.Text });
            if (await cmd.ExecuteScalarAsync(ct) is null) return null;
        }
        return await GetAsync(fileId, ct);
    }

    public async Task<(Stream Content, string Name, string ContentType)> OpenReadAsync(Guid fileId, CancellationToken ct)
    {
        var f = await LoadAsync(fileId, ct) ?? throw new NotFoundException();
        if (f.Status == FileStatus.Rejected) throw new EpmsProblemException(410, "file_rejected");
        if (f.Status != FileStatus.Clean) throw new EpmsProblemException(409, "file_not_clean");
        var conn = await session.OpenAsync(ct);
        Guid keyId;
        await using (var cmd = new NpgsqlCommand("SELECT dek_ref FROM kernel.file_object WHERE id = $1", conn, session.Transaction))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
            keyId = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
        }
        var cipher = await store.GetAsync(StorageKey(tenant.TenantId, fileId), ct) ?? throw new NotFoundException();
        var plain = Crypto.Decrypt(await keyring.GetAsync(keyId, ct), cipher);
        return (new MemoryStream(plain), f.Name, f.ContentType);
    }

    public async Task DeleteAsync(Guid fileId, string reason, CancellationToken ct)
    {
        var tenantId = tenant.TenantId;
        await uow.ExecuteAsync(async c =>
        {
            await using var cmd = new NpgsqlCommand("DELETE FROM kernel.file_object WHERE id = $1", session.Connection, session.Transaction);
            cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
            if (await cmd.ExecuteNonQueryAsync(c) > 0) audit.Record("file.deleted", "kernel.file", fileId.ToString(), after: new { reason });
        }, ct);
        // The objects go after the commit: a failed commit leaves the record pointing at intact content.
        await store.DeleteAsync(StorageKey(tenantId, fileId), ct);
        await store.DeleteAsync(QuarantineKey(tenantId, fileId), ct);
    }

    public async Task<Guid> StoreGeneratedAsync(string ownerModule, string? ownerRef, string name, string contentType, byte[] content, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        var tenantId = tenant.TenantId;
        await uow.ExecuteAsync(async c =>
        {
            var (keyId, key) = await keyring.CurrentAsync(c);
            await store.PutAsync(StorageKey(tenantId, id), Crypto.Encrypt(key, content), c);
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO kernel.file_object (id, tenant_id, owner_module, owner_ref, name, content_type, size, sha256, storage_key, status, dek_ref, created_by)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,'clean',$10,$11)
                """, session.Connection, session.Transaction);
            cmd.Parameters.Add(new NpgsqlParameter { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = tenantId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = ownerModule });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)ownerRef ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = name });
            cmd.Parameters.Add(new NpgsqlParameter { Value = contentType });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (long)content.Length });
            cmd.Parameters.Add(new NpgsqlParameter { Value = SHA256.HashData(content) });
            cmd.Parameters.Add(new NpgsqlParameter { Value = StorageKey(tenantId, id) });
            cmd.Parameters.Add(new NpgsqlParameter { Value = keyId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)(privacy.Anonymous ? null : user.UserId) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            await cmd.ExecuteNonQueryAsync(c);
        }, ct);
        return id;
    }

    internal async Task<FileInfoDto?> LoadAsync(Guid fileId, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT id, name, content_type, size, status, owner_module, owner_ref, reject_reason, created_at, sha256
            FROM kernel.file_object WHERE id = $1
            """, conn, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new FileInfoDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetFieldValue<DateTimeOffset>(8), null, null)
        { Sha256 = r.IsDBNull(9) ? null : Convert.ToHexStringLower(r.GetFieldValue<byte[]>(9)) };
    }
}

/// <summary>Scans a quarantined upload; clean → remove identifying metadata when the owner module opts in (R-M16-2),
/// encrypt with the tenant DEK and publish FileScanned; virus → reject.</summary>
public sealed class FileScanJob(
    DbSession session, IUnitOfWork uow, ITenantContext tenant, IObjectStore store, IMalwareScanner scanner,
    IMetadataScrubber scrubber, IOptions<KernelOptions> options,
    ITenantKeyring keyring, IOutbox outbox, IAuditWriter audit, ILogger<FileScanJob> logger) : ITenantJob
{
    public sealed record Args(Guid FileId);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var fileId = context.ArgsAs<Args>()!.FileId;
        var tenantId = tenant.TenantId;
        string status, ownerModule, name;
        string? ownerRef;
        var conn = await session.OpenAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT status, owner_module, owner_ref, name FROM kernel.file_object WHERE id = $1", conn))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return;
            (status, ownerModule, ownerRef, name) = (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3));
        }
        if (status != FileStatus.Quarantined) return; // already decided (idempotent)

        var qKey = FileService.QuarantineKey(tenantId, fileId);
        var raw = await store.GetAsync(qKey, ct);
        if (raw is null)
        {
            await DecideAsync(fileId, false, "missing_upload", null, null, null, null, ownerModule, ownerRef, ct);
            return;
        }

        var scan = await scanner.ScanAsync(raw, ct);
        if (!scan.Clean)
        {
            logger.LogWarning("File {FileId} rejected by malware scan", fileId);
            await store.DeleteAsync(qKey, ct);
            await DecideAsync(fileId, false, "malware_detected", null, null, null, null, ownerModule, ownerRef, ct);
            return;
        }

        var stored = raw;
        string? scrubbed = null;
        (string Name, string Type)? retype = null;
        if (options.Value.Files.ScrubModules.Contains(ownerModule))
        {
            var result = scrubber.Scrub(raw);
            if (result.MayIdentify)
            {
                // Fail closed: an upload that may still name or locate its author is refused, never stored as uploaded.
                logger.LogWarning("File {FileId} ({Format}, {Outcome}) rejected: identifying metadata could not be removed", fileId, result.Format, result.Outcome);
                await store.DeleteAsync(qKey, ct);
                await DecideAsync(fileId, false, "metadata_not_removable", null, null, null, null, ownerModule, ownerRef, ct);
                return;
            }
            (stored, scrubbed) = (result.Content, result.Outcome);
            // Accepted text is stored and served as text, so no app can open it as a document and hide part of it.
            if (result.Format == "text") retype = AsPlainText(name);
        }

        await uow.ExecuteAsync(async c =>
        {
            var (keyId, key) = await keyring.CurrentAsync(c);
            await store.PutAsync(FileService.StorageKey(tenantId, fileId), Crypto.Encrypt(key, stored), c);
            if (retype is { } t)
            {
                await using var rename = new NpgsqlCommand("UPDATE kernel.file_object SET name = $2, content_type = $3 WHERE id = $1 AND status = 'quarantined'",
                    session.Connection, session.Transaction);
                rename.Parameters.Add(new NpgsqlParameter { Value = fileId });
                rename.Parameters.Add(new NpgsqlParameter { Value = t.Name });
                rename.Parameters.Add(new NpgsqlParameter { Value = t.Type });
                await rename.ExecuteNonQueryAsync(c);
            }
            await DecideCoreAsync(fileId, true, null, keyId, SHA256.HashData(stored), stored.LongLength, scrubbed, ownerModule, ownerRef, c);
        }, ct);
        await store.DeleteAsync(qKey, ct);
    }

    /// <summary>.csv stays CSV; anything else is plain text with a .txt name (max 255 characters).</summary>
    internal static (string Name, string Type) AsPlainText(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext == ".csv") return (name, "text/csv; charset=utf-8");
        if (ext == ".txt") return (name, "text/plain; charset=utf-8");
        var renamed = name.Length > 251 ? name[..251] + ".txt" : name + ".txt";
        return (renamed, "text/plain; charset=utf-8");
    }

    private Task DecideAsync(Guid fileId, bool clean, string? reason, Guid? keyId, byte[]? sha, long? size, string? scrubbed,
        string ownerModule, string? ownerRef, CancellationToken ct) =>
        uow.ExecuteAsync(c => DecideCoreAsync(fileId, clean, reason, keyId, sha, size, scrubbed, ownerModule, ownerRef, c), ct);

    private async Task DecideCoreAsync(Guid fileId, bool clean, string? reason, Guid? keyId, byte[]? sha, long? size, string? scrubbed,
        string ownerModule, string? ownerRef, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            UPDATE kernel.file_object SET status = $2, reject_reason = $3, dek_ref = $4, sha256 = $5, size = COALESCE($6, size)
            WHERE id = $1 AND status = 'quarantined'
            """, session.Connection, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = clean ? FileStatus.Clean : FileStatus.Rejected });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)reason ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)keyId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)sha ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)size ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bigint });
        if (await cmd.ExecuteNonQueryAsync(ct) == 0) return;
        if (clean)
        {
            audit.Record(AuditAction.FileScanned, "file", fileId.ToString(), after: scrubbed is null ? null : new { metadata = scrubbed });
            outbox.Publish(new FileScanned(fileId, ownerModule, ownerRef));
        }
        else
        {
            audit.Record(AuditAction.FileRejected, "file", fileId.ToString(), after: new { reason });
            outbox.Publish(new FileRejected(fileId, reason ?? "rejected"));
        }
    }
}
