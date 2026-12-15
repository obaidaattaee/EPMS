using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Kernel.Audit;

/// <summary>Well-known kernel audit actions. Modules use "&lt;module&gt;.&lt;entity&gt;.&lt;verb&gt;" strings.</summary>
public static class AuditAction
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Deleted = "deleted";
    public const string FileUploaded = "kernel.file.uploaded";
    public const string FileScanned = "kernel.file.scanned";
    public const string FileRejected = "kernel.file.rejected";
    public const string FileDownloaded = "kernel.file.downloaded";
    public const string ImportCommitted = "kernel.import.committed";
    public const string FlagChanged = "kernel.flag.changed";
}

/// <summary>Records an audit event in the SAME transaction as the change (SDC-03, AUD-01).</summary>
public interface IAuditWriter
{
    void Record(string action, string objectType, string objectId, object? before = null, object? after = null);
}

/// <summary>
/// Seeders and demo data only: records an event with an explicit past time and actor (back-filled history, M18 seed). It joins the same
/// transaction and the same hash chain as <see cref="IAuditWriter"/>; seq stays gap-free, only <c>at</c> is in the past.
/// </summary>
public interface IAuditBackfill
{
    void RecordAt(DateTimeOffset at, string? actorId, string actorType, string action, string objectType, string objectId, object? before, object? after,
        string? ip, string? userAgent);
}

public sealed record AuditVerifyResult(bool Ok, long Checked, long? FirstBrokenSeq);

/// <summary>Result of a seq-range verification (M18 incremental/full verify): the last row checked is the head.</summary>
public sealed record AuditRangeResult(bool Ok, long Checked, long? FirstBrokenSeq, long HeadSeq, byte[]? HeadHash, DateTimeOffset? HeadAt);

/// <summary>The newest row of the tenant's chain (seq 0 and no hash when the chain is empty).</summary>
public sealed record AuditHead(long Seq, byte[]? Hash, DateTimeOffset? At);

public interface IAuditChainVerifier
{
    Task<AuditVerifyResult> VerifyAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct);

    /// <summary>
    /// Streams rows after <paramref name="afterSeq"/> in seq order and checks seq continuity, the prev_hash link and the recomputed hash.
    /// <paramref name="expectedPrevHash"/> is the hash recorded for <paramref name="afterSeq"/> when it was verified (null: read it; none for 0),
    /// so a later change to an already-verified row's hash is caught too. At most <paramref name="maxRows"/> rows when set.
    /// </summary>
    Task<AuditRangeResult> VerifyFromSeqAsync(long afterSeq, byte[]? expectedPrevHash, long? maxRows, CancellationToken ct);

    Task<AuditHead> HeadAsync(CancellationToken ct);
}

internal sealed record PendingAudit(
    Guid Id, string? ActorId, string ActorType, string Action, string ObjectType, string ObjectId,
    string? Before, string? After, IPAddress? Ip, string? UserAgent, string? TraceId, DateTimeOffset At);

internal sealed class AuditWriter(
    DbSession session, ITenantContext tenant, ICurrentUser user, IClock clock, IHttpContextAccessor http, PrivacyScope privacy)
    : IAuditWriter, IAuditBackfill, IPreCommitHook, IRollbackAware
{
    private static readonly string[] ActorTypes = ["user", "system", "operator", "api_client"];

    public void RecordAt(DateTimeOffset at, string? actorId, string actorType, string action, string objectType, string objectId, object? before, object? after,
        string? ip, string? userAgent)
    {
        if (session.Transaction is null)
            throw new InvalidOperationException("Audit events must be recorded inside a unit of work (same transaction).");
        if (!ActorTypes.Contains(actorType)) throw new ArgumentOutOfRangeException(nameof(actorType));
        _ = tenant.TenantId;
        _pending.Add(new PendingAudit(Guid.CreateVersion7(), actorId, actorType, action, objectType, objectId, AuditHasher.CanonicalJson(before),
            AuditHasher.CanonicalJson(after), ip is null ? null : IPAddress.Parse(ip), userAgent, null, AuditHasher.TruncateToMicros(at)));
    }

    private readonly List<PendingAudit> _pending = [];
    public int Order => 100;

    public void Record(string action, string objectType, string objectId, object? before = null, object? after = null)
    {
        if (session.Transaction is null)
            throw new InvalidOperationException("Audit events must be recorded inside a unit of work (same transaction).");
        _ = tenant.TenantId; // fail closed
        var ctx = http.HttpContext;
        // Anonymous requests (M16 speak-up): no actor, no IP, no user agent — nothing that could identify the reporter.
        var anon = privacy.Anonymous;
        _pending.Add(new PendingAudit(
            Guid.CreateVersion7(), anon ? null : user.UserId, anon ? "anonymous" : ActorTypeName(user.ActorType), action, objectType, objectId,
            AuditHasher.CanonicalJson(before), AuditHasher.CanonicalJson(after),
            !anon && ctx?.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) : null,
            !anon && ctx?.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua[..Math.Min(ua.Length, 512)] : null,
            Activity.Current?.TraceId.ToString(),
            AuditHasher.TruncateToMicros(clock.UtcNow)));
    }

    public async Task BeforeCommitAsync(NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        if (_pending.Count == 0) return;
        var tenantId = tenant.TenantId;

        // Serialise writers per tenant so seq is gap-free and the chain is linear.
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('audit:' || $1, 0))", connection, tx))
        {
            lockCmd.Parameters.Add(new NpgsqlParameter { Value = tenantId.ToString() });
            await lockCmd.ExecuteNonQueryAsync(ct);
        }

        long seq = 0;
        byte[]? prev = null;
        await using (var last = new NpgsqlCommand(
                         "SELECT seq, hash FROM kernel.audit_event WHERE tenant_id = $1 ORDER BY seq DESC LIMIT 1", connection, tx))
        {
            last.Parameters.Add(new NpgsqlParameter { Value = tenantId });
            await using var r = await last.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct)) (seq, prev) = (r.GetInt64(0), (byte[])r[1]);
        }

        foreach (var e in _pending)
        {
            seq++;
            var row = new AuditRow(tenantId, seq, e.ActorId, e.ActorType, e.Action, e.ObjectType, e.ObjectId,
                e.Before, e.After, e.Ip?.ToString(), e.UserAgent, e.TraceId, e.At);
            var hash = AuditHasher.Hash(prev, row);
            await using var ins = new NpgsqlCommand("""
                INSERT INTO kernel.audit_event (id, tenant_id, seq, actor_id, actor_type, action, object_type, object_id,
                    before, after, ip, user_agent, trace_id, at, prev_hash, hash)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9::jsonb,$10::jsonb,$11,$12,$13,$14,$15,$16)
                """, connection, tx);
            ins.Parameters.Add(new NpgsqlParameter { Value = e.Id });
            ins.Parameters.Add(new NpgsqlParameter { Value = tenantId });
            ins.Parameters.Add(new NpgsqlParameter { Value = seq });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)e.ActorId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new NpgsqlParameter { Value = e.ActorType });
            ins.Parameters.Add(new NpgsqlParameter { Value = e.Action });
            ins.Parameters.Add(new NpgsqlParameter { Value = e.ObjectType });
            ins.Parameters.Add(new NpgsqlParameter { Value = e.ObjectId });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)e.Before ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)e.After ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)e.Ip ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Inet });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)e.UserAgent ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)e.TraceId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            ins.Parameters.Add(new NpgsqlParameter { Value = e.At });
            ins.Parameters.Add(new NpgsqlParameter { Value = (object?)prev ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea });
            ins.Parameters.Add(new NpgsqlParameter { Value = hash });
            await ins.ExecuteNonQueryAsync(ct);
            prev = hash;
        }
        _pending.Clear();
    }

    public void OnRollback() => _pending.Clear();

    private static string ActorTypeName(ActorType t) => t switch
    {
        ActorType.User => "user",
        ActorType.Operator => "operator",
        ActorType.ApiClient => "api_client",
        _ => "system",
    };
}

internal sealed record AuditRow(
    Guid TenantId, long Seq, string? ActorId, string ActorType, string Action, string ObjectType, string ObjectId,
    string? Before, string? After, string? Ip, string? UserAgent, string? TraceId, DateTimeOffset At);

/// <summary>hash = SHA-256(prev_hash ‖ canonical_json(row without hash)) — AUD-02.</summary>
internal static class AuditHasher
{
    public static byte[] Hash(byte[]? prev, AuditRow row)
    {
        var canonical = new JsonObject
        {
            ["action"] = row.Action,
            ["actor_id"] = row.ActorId,
            ["actor_type"] = row.ActorType,
            ["after"] = row.After is null ? null : JsonNode.Parse(row.After),
            ["at"] = row.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'"),
            ["before"] = row.Before is null ? null : JsonNode.Parse(row.Before),
            ["ip"] = row.Ip,
            ["object_id"] = row.ObjectId,
            ["object_type"] = row.ObjectType,
            ["seq"] = row.Seq,
            ["tenant_id"] = row.TenantId.ToString(),
            ["trace_id"] = row.TraceId,
            ["user_agent"] = row.UserAgent,
        };
        var body = Encoding.UTF8.GetBytes(Canonicalize(canonical)!);
        var input = new byte[(prev?.Length ?? 0) + body.Length];
        prev?.CopyTo(input, 0);
        body.CopyTo(input, prev?.Length ?? 0);
        return SHA256.HashData(input);
    }

    public static DateTimeOffset TruncateToMicros(DateTimeOffset t) =>
        new(t.UtcTicks - t.UtcTicks % 10, TimeSpan.Zero);

    /// <summary>Serialises any value to JSON with object keys sorted (stable across jsonb round-trips).</summary>
    public static string? CanonicalJson(object? value)
    {
        if (value is null) return null;
        var node = value as JsonNode ?? JsonSerializer.SerializeToNode(value, JsonOpts);
        return Canonicalize(node);
    }

    public static string? Canonicalize(JsonNode? node)
    {
        var sb = new StringBuilder();
        Write(node, sb);
        return sb.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder sb)
    {
        switch (node)
        {
            case null: sb.Append("null"); break;
            case JsonObject o:
                sb.Append('{');
                var first = true;
                foreach (var kv in o.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(JsonSerializer.Serialize(kv.Key)).Append(':');
                    Write(kv.Value, sb);
                }
                sb.Append('}');
                break;
            case JsonArray a:
                sb.Append('[');
                for (var i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(a[i], sb);
                }
                sb.Append(']');
                break;
            default:
                using (var doc = JsonDocument.Parse(node.ToJsonString(JsonOpts)))
                {
                    var el = doc.RootElement;
                    if (el.ValueKind == JsonValueKind.Number)
                        sb.Append(el.TryGetInt64(out var l) ? l.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            : el.GetDouble().ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    else sb.Append(JsonSerializer.Serialize(el, JsonOpts));
                }
                break;
        }
    }

    internal static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

internal sealed class AuditChainVerifier(DbSession session, ITenantContext tenant) : IAuditChainVerifier
{
    public async Task<AuditVerifyResult> VerifyAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var tenantId = tenant.TenantId;

        // Start from the row just before "from" so the first checked row's prev_hash can be validated.
        byte[]? expectedPrev = null;
        long startSeq = 1;
        if (from is not null)
        {
            await using var prevCmd = new NpgsqlCommand(
                "SELECT seq, hash FROM kernel.audit_event WHERE tenant_id = $1 AND at < $2 ORDER BY seq DESC LIMIT 1", conn);
            prevCmd.Parameters.Add(new NpgsqlParameter { Value = tenantId });
            prevCmd.Parameters.Add(new NpgsqlParameter { Value = from.Value });
            await using var pr = await prevCmd.ExecuteReaderAsync(ct);
            if (await pr.ReadAsync(ct)) (startSeq, expectedPrev) = (pr.GetInt64(0) + 1, (byte[])pr[1]);
        }

        await using var cmd = new NpgsqlCommand("""
            SELECT seq, actor_id, actor_type, action, object_type, object_id, before::text, after::text,
                   host(ip), user_agent, trace_id, at, prev_hash, hash
            FROM kernel.audit_event
            WHERE tenant_id = $1 AND seq >= $2 AND ($3::timestamptz IS NULL OR at <= $3)
            ORDER BY seq
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = tenantId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = startSeq });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)to ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });

        await using var r = await cmd.ExecuteReaderAsync(ct);
        long checkedCount = 0;
        long expectedSeq = startSeq;
        while (await r.ReadAsync(ct))
        {
            var seq = r.GetInt64(0);
            string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            var row = new AuditRow(tenantId, seq, S(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                Normalize(S(6)), Normalize(S(7)), S(8), S(9), S(10), r.GetFieldValue<DateTimeOffset>(11));
            var prevHash = r.IsDBNull(12) ? null : (byte[])r[12];
            var hash = (byte[])r[13];
            checkedCount++;

            var prevOk = from is null && seq == 1 ? prevHash is null : expectedPrev is null || Same(prevHash, expectedPrev);
            if (seq != expectedSeq || !prevOk || !Same(hash, AuditHasher.Hash(prevHash, row)))
                return new AuditVerifyResult(false, checkedCount, seq);

            expectedPrev = hash;
            expectedSeq = seq + 1;
        }
        return new AuditVerifyResult(true, checkedCount, null);
    }

    public async Task<AuditRangeResult> VerifyFromSeqAsync(long afterSeq, byte[]? expectedPrevHash, long? maxRows, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var tenantId = tenant.TenantId;
        var expectedPrev = expectedPrevHash;
        if (afterSeq > 0 && expectedPrev is null)
        {
            await using var prevCmd = new NpgsqlCommand("SELECT hash FROM kernel.audit_event WHERE tenant_id = $1 AND seq = $2", conn, session.Transaction);
            prevCmd.Parameters.Add(new NpgsqlParameter { Value = tenantId });
            prevCmd.Parameters.Add(new NpgsqlParameter { Value = afterSeq });
            expectedPrev = await prevCmd.ExecuteScalarAsync(ct) as byte[];
            if (expectedPrev is null) return new AuditRangeResult(false, 0, afterSeq, afterSeq, null, null);
        }

        await using var cmd = new NpgsqlCommand("""
            SELECT seq, actor_id, actor_type, action, object_type, object_id, before::text, after::text,
                   host(ip), user_agent, trace_id, at, prev_hash, hash
            FROM kernel.audit_event
            WHERE tenant_id = $1 AND seq > $2
            ORDER BY seq
            LIMIT $3
            """, conn, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = tenantId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = afterSeq });
        cmd.Parameters.Add(new NpgsqlParameter { Value = maxRows ?? long.MaxValue });

        await using var r = await cmd.ExecuteReaderAsync(ct);
        long checkedCount = 0, headSeq = afterSeq, expectedSeq = afterSeq + 1;
        DateTimeOffset? headAt = null;
        var headHash = expectedPrev;
        while (await r.ReadAsync(ct))
        {
            var seq = r.GetInt64(0);
            string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            var at = r.GetFieldValue<DateTimeOffset>(11);
            var row = new AuditRow(tenantId, seq, S(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                Normalize(S(6)), Normalize(S(7)), S(8), S(9), S(10), at);
            var prevHash = r.IsDBNull(12) ? null : (byte[])r[12];
            var hash = (byte[])r[13];
            checkedCount++;
            var prevOk = seq == 1 ? prevHash is null : Same(prevHash, expectedPrev);
            if (seq != expectedSeq || !prevOk || !Same(hash, AuditHasher.Hash(prevHash, row)))
                return new AuditRangeResult(false, checkedCount, seq, headSeq, headHash, headAt);
            expectedPrev = hash;
            expectedSeq = seq + 1;
            (headSeq, headHash, headAt) = (seq, hash, at);
        }
        return new AuditRangeResult(true, checkedCount, null, headSeq, headHash, headAt);
    }

    public async Task<AuditHead> HeadAsync(CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT seq, hash, at FROM kernel.audit_event WHERE tenant_id = $1 ORDER BY seq DESC LIMIT 1", conn, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new AuditHead(r.GetInt64(0), (byte[])r[1], r.GetFieldValue<DateTimeOffset>(2)) : new AuditHead(0, null, null);
    }

    private static string? Normalize(string? json) => json is null ? null : AuditHasher.Canonicalize(JsonNode.Parse(json));

    private static bool Same(byte[]? a, byte[]? b) =>
        a is not null && b is not null && CryptographicOperations.FixedTimeEquals(a, b);
}

/// <summary>Canonical JSON (object keys sorted, numbers normalised, no insignificant whitespace) for content hashes (WF-06, SDC-04).</summary>
public static class CanonicalJson
{
    public static string Write(JsonNode? node) => AuditHasher.Canonicalize(node)!;
}
