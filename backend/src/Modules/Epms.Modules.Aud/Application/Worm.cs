using System.Collections.Concurrent;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Aud.Application;

/// <summary>Write-once storage for anchors (NFR-AUD-01): an object can be written once and neither overwritten nor deleted before its lock date.</summary>
public interface IWormStore
{
    /// <summary>Writes a new object locked until <paramref name="retainUntil"/>. 409-style <see cref="WormViolationException"/> when the key exists.</summary>
    Task PutAsync(string key, byte[] content, DateTimeOffset retainUntil, CancellationToken ct);
    Task<byte[]?> GetAsync(string key, CancellationToken ct);
    /// <summary>Attempts a delete; WORM stores refuse it while locked (used by the tamper tests and the demo).</summary>
    Task DeleteAsync(string key, CancellationToken ct);
}

public sealed class WormViolationException(string message) : Exception(message);

/// <summary>
/// S3 with Object Lock in COMPLIANCE mode (SeaweedFS / Ceph RGW / AWS). The bucket is created with object lock enabled (versioned); every put
/// sets the retention, and an existing key is never written again (a new version would not replace the locked one, but we refuse anyway).
/// </summary>
internal sealed class S3WormStore : IWormStore
{
    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly ILogger<S3WormStore> _log;
    private bool _ensured;

    public S3WormStore(IConfiguration config, ILogger<S3WormStore> log)
    {
        var s = config.GetSection("Epms:Files");
        _bucket = config["Epms:Audit:AnchorBucket"] ?? "epms-audit-anchors";
        _s3 = new AmazonS3Client(new BasicAWSCredentials(s["S3AccessKey"] ?? "", s["S3SecretKey"] ?? ""),
            new AmazonS3Config { ServiceURL = s["S3Endpoint"] ?? "http://localhost:8333", ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        _log = log;
    }

    private async Task EnsureAsync(CancellationToken ct)
    {
        if (_ensured) return;
        try { await _s3.PutBucketAsync(new PutBucketRequest { BucketName = _bucket, ObjectLockEnabledForBucket = true }, ct); }
        catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists") { }
        _ensured = true;
    }

    public async Task PutAsync(string key, byte[] content, DateTimeOffset retainUntil, CancellationToken ct)
    {
        await EnsureAsync(ct);
        if (await GetAsync(key, ct) is not null) throw new WormViolationException($"Anchor object {key} already exists.");
        using var ms = new MemoryStream(content);
        await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket, Key = key, InputStream = ms, UseChunkEncoding = false, ContentType = "application/json",
            ObjectLockMode = ObjectLockMode.Compliance, ObjectLockRetainUntilDate = retainUntil.UtcDateTime,
            // S3 requires an integrity header on Object Lock writes; Content-MD5 is the one every S3-compatible store accepts.
            MD5Digest = Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(content)),
        }, ct);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken ct)
    {
        try
        {
            using var res = await _s3.GetObjectAsync(_bucket, key, ct);
            using var ms = new MemoryStream();
            await res.ResponseStream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        // Deleting a specific locked version must fail with AccessDenied; a plain delete only adds a delete marker (the version stays).
        var versions = await _s3.ListVersionsAsync(new ListVersionsRequest { BucketName = _bucket, Prefix = key }, ct);
        foreach (var v in versions.Versions ?? [])
        {
            try { await _s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = key, VersionId = v.VersionId }, ct); }
            catch (AmazonS3Exception e) when (e.StatusCode is System.Net.HttpStatusCode.Forbidden)
            {
                _log.LogInformation("Object lock refused deleting {Key}", key);
                throw new WormViolationException($"Object {key} is locked.");
            }
        }
    }
}

/// <summary>An in-process WORM store with the same contract (tests, and hosts without object storage). Never overwrites, never deletes before the lock date.</summary>
public sealed class InMemoryWormStore(TimeProvider? time = null) : IWormStore
{
    private readonly ConcurrentDictionary<string, (byte[] Content, DateTimeOffset Until)> _objects = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public IReadOnlyCollection<string> Keys => [.. _objects.Keys];
    public DateTimeOffset? LockedUntil(string key) => _objects.TryGetValue(key, out var o) ? o.Until : null;

    public Task PutAsync(string key, byte[] content, DateTimeOffset retainUntil, CancellationToken ct)
    {
        if (!_objects.TryAdd(key, (content.ToArray(), retainUntil))) throw new WormViolationException($"Anchor object {key} already exists.");
        return Task.CompletedTask;
    }

    public Task<byte[]?> GetAsync(string key, CancellationToken ct) => Task.FromResult(_objects.TryGetValue(key, out var o) ? o.Content.ToArray() : null);

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        if (_objects.TryGetValue(key, out var o) && o.Until > _time.GetUtcNow()) throw new WormViolationException($"Object {key} is locked.");
        _objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
