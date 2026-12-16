using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Ten.Infrastructure;

/// <summary>Module options (section Epms:Ten).</summary>
public sealed class TenOptions
{
    public const string Section = "Epms:Ten";
    /// <summary>SDC-16: the operator console is off unless enabled (on-prem Helm values ship it disabled).</summary>
    public bool OperatorConsoleEnabled { get; set; } = true;
    /// <summary>Regions this deployment serves (TEN-02); only these are offered in the wizard.</summary>
    public List<string> Regions { get; set; } = ["ksa", "uae", "eu"];
    /// <summary>Tenant web address; {tenant} is the subdomain (defaults to Notifications:WebUrl).</summary>
    public string? TenantWebUrl { get; set; }
    /// <summary>Shown in the subdomain suffix and DNS instructions (TEN-07): {slug}.{PublicDomain}.</summary>
    public string PublicDomain { get; set; } = "epms.localhost";
    /// <summary>Where customers point their CNAME (the ingress host with cert-manager).</summary>
    public string IngressHost { get; set; } = "ingress.epms.localhost";
    /// <summary>Days between termination and purge (TEN-08, configurable; tests and the demo use 0).</summary>
    public int RetentionDays { get; set; } = 30;
    /// <summary>DNS server for TXT checks (default: the first nameserver in /etc/resolv.conf).</summary>
    public string? DnsServer { get; set; }
    /// <summary>Development only (ignored elsewhere): these domains skip the DNS checks, for the local demo.</summary>
    public List<string> VerifiedCustomDomains { get; set; } = [];
    /// <summary>Optional Prometheus base URL for the health page; without it the page shows the recorded daily status.</summary>
    public string? PrometheusUrl { get; set; }
}

/// <summary>
/// The operator plane's own connection pool. Every connection carries app.plane = 'platform' and no tenant, so platform policies apply and
/// tenant policies don't. Tenant-plane code never gets one of these connections (separate pool, separate application name).
/// </summary>
public sealed class PlatformDb
{
    public NpgsqlDataSource DataSource { get; }

    public PlatformDb(IConfiguration config)
    {
        var cs = config.GetConnectionString("Platform") is { Length: > 0 } p ? p : config.GetConnectionString("App")
            ?? throw new InvalidOperationException("ConnectionStrings:App missing.");
        var b = new NpgsqlDataSourceBuilder(cs);
        b.ConnectionStringBuilder.ApplicationName = "epms-platform";
        if (!cs.Contains("Pool Size", StringComparison.OrdinalIgnoreCase)) b.ConnectionStringBuilder.MaxPoolSize = config.GetValue("Database:PlatformMaxPoolSize", 10);
        b.EnableDynamicJson();
        DataSource = b.Build();
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = await DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT set_config('app.plane', 'platform', false), set_config('app.tenant_id', '', false)", conn);
        await cmd.ExecuteNonQueryAsync(ct);
        return conn;
    }

    /// <summary>Runs <paramref name="work"/> in one platform transaction.</summary>
    public async Task<T> InTransactionAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var result = await work(conn, tx);
        await tx.CommitAsync(ct);
        return result;
    }
}

/// <summary>Small Npgsql helpers (positional parameters, typed nulls).</summary>
internal static class Sql
{
    public static NpgsqlCommand Cmd(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params object?[] args)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var a in args) cmd.Parameters.Add(P(a));
        return cmd;
    }

    public static NpgsqlParameter P(object? value) => value switch
    {
        null => new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text },
        NpgsqlParameter p => p,
        _ => new NpgsqlParameter { Value = value },
    };

    public static NpgsqlParameter Null(NpgsqlDbType type) => new() { Value = DBNull.Value, NpgsqlDbType = type };
    public static NpgsqlParameter Json(object? value) => new() { Value = value is null ? DBNull.Value : JsonSerializer.Serialize(value, JsonOpts), NpgsqlDbType = NpgsqlDbType.Jsonb };
    public static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static async Task<long> ScalarLongAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = Cmd(conn, tx, sql, args);
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is null or DBNull ? 0 : Convert.ToInt64(v);
    }

    public static async Task<int> ExecAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = Cmd(conn, tx, sql, args);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<List<T>> ListAsync<T>(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args)
    {
        await using var cmd = Cmd(conn, tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }

    public static string? S(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static DateTimeOffset? D(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
    public static long? L(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToInt64(r.GetValue(i));
    public static int? I(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToInt32(r.GetValue(i));
    public static Guid? G(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
}

/// <summary>
/// Platform audit log (SDC-03): tenant-less, append-only, hash-chained over (prev_hash, canonical row) like the kernel chain.
/// Written inside the caller's platform transaction; an advisory lock serialises the chain.
/// </summary>
public sealed class PlatformAudit
{
    public async Task RecordAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string actorId, string actorType, string action, string objectType,
        string objectId, Guid? tenantId, object? before, object? after, IPAddress? ip, DateTimeOffset at, CancellationToken ct)
    {
        await Sql.ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(727019)", ct);
        long seq = 0;
        byte[]? prev = null;
        await using (var last = Sql.Cmd(conn, tx, "SELECT seq, hash FROM ten.platform_audit_event ORDER BY seq DESC LIMIT 1"))
        await using (var r = await last.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct)) (seq, prev) = (r.GetInt64(0), (byte[])r[1]);
        seq++;
        at = new DateTimeOffset(at.UtcTicks - at.UtcTicks % 10, TimeSpan.Zero); // Postgres keeps microseconds
        var b = Canonical(before);
        var a = Canonical(after);
        var hash = Hash(prev, seq, tenantId, actorId, actorType, action, objectType, objectId, b, a, at);
        await Sql.ExecAsync(conn, tx, """
            INSERT INTO ten.platform_audit_event (id, seq, tenant_id, actor_id, actor_type, action, object_type, object_id, before, after, ip, at, prev_hash, hash)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9::jsonb, $10::jsonb, $11, $12, $13, $14)
            """, ct, Guid.CreateVersion7(), seq, tenantId is null ? Sql.Null(NpgsqlDbType.Uuid) : tenantId.Value, actorId, actorType, action, objectType,
            objectId, b is null ? Sql.Null(NpgsqlDbType.Text) : b, a is null ? Sql.Null(NpgsqlDbType.Text) : a,
            ip is null ? Sql.Null(NpgsqlDbType.Inet) : ip, at, prev is null ? Sql.Null(NpgsqlDbType.Bytea) : prev, hash);
    }

    /// <summary>Recomputes the whole chain; returns the first broken seq or null.</summary>
    public async Task<long?> VerifyAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = Sql.Cmd(conn, null, """
            SELECT seq, tenant_id, actor_id, actor_type, action, object_type, object_id, before::text, after::text, at, prev_hash, hash
            FROM ten.platform_audit_event ORDER BY seq
            """);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        byte[]? expectedPrev = null;
        long expectedSeq = 1;
        while (await r.ReadAsync(ct))
        {
            var seq = r.GetInt64(0);
            var prev = r.IsDBNull(10) ? null : (byte[])r[10];
            var hash = (byte[])r[11];
            var b = r.IsDBNull(7) ? null : Canonical(JsonNode.Parse(r.GetString(7)));
            var a = r.IsDBNull(8) ? null : Canonical(JsonNode.Parse(r.GetString(8)));
            var recomputed = Hash(prev, seq, r.G(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), b, a, r.GetFieldValue<DateTimeOffset>(9));
            if (seq != expectedSeq || !Same(prev, expectedPrev) || !Same(hash, recomputed)) return seq;
            expectedPrev = hash;
            expectedSeq = seq + 1;
        }
        return null;
    }

    private static bool Same(byte[]? x, byte[]? y) => x is null ? y is null : y is not null && CryptographicOperations.FixedTimeEquals(x, y);

    internal static byte[] Hash(byte[]? prev, long seq, Guid? tenantId, string actorId, string actorType, string action, string objectType, string objectId,
        string? before, string? after, DateTimeOffset at)
    {
        var line = string.Join('\u001f', seq.ToString(System.Globalization.CultureInfo.InvariantCulture), tenantId?.ToString() ?? "", actorId, actorType,
            action, objectType, objectId, before ?? "", after ?? "", at.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        return SHA256.HashData([.. prev ?? [], .. Encoding.UTF8.GetBytes(line)]);
    }

    internal static string? Canonical(object? value) => value switch
    {
        null => null,
        JsonNode n => CanonicalNode(n)?.ToJsonString(),
        _ => CanonicalNode(JsonSerializer.SerializeToNode(value, Sql.JsonOpts))?.ToJsonString(),
    };

    private static JsonNode? CanonicalNode(JsonNode? n) => n switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, CanonicalNode(p.Value)))),
        JsonArray a => new JsonArray(a.Select(CanonicalNode).ToArray()),
        null => null,
        _ => JsonNode.Parse(n.ToJsonString()),
    };
}
