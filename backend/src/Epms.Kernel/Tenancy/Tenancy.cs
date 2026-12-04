using System.Collections.Concurrent;
using Npgsql;

namespace Epms.Kernel.Tenancy;

public sealed record TenantInfo(
    Guid Id, string Slug, string NameEn, string NameAr, string Region, string Edition,
    string Status, string TimeZone, string DefaultLanguage);

/// <summary>The tenant bound to the current request or job. Set once, before any business logic (ARC-01).</summary>
public interface ITenantContext
{
    TenantInfo? Tenant { get; }
    bool HasTenant { get; }
    /// <summary>The current tenant id. Throws if no tenant is bound (fail closed).</summary>
    Guid TenantId { get; }
    void Set(TenantInfo tenant);
}

internal sealed class TenantContext : ITenantContext
{
    private TenantInfo? _tenant;
    public TenantInfo? Tenant => _tenant;
    public bool HasTenant => _tenant is not null;
    public Guid TenantId => _tenant?.Id ?? throw new TenantMissingException();

    public void Set(TenantInfo tenant)
    {
        if (_tenant is not null && _tenant.Id != tenant.Id)
            throw new InvalidOperationException("The tenant of a scope cannot change once set.");
        _tenant = tenant;
    }
}

public sealed class TenantMissingException() : Exception("No tenant is bound to the current scope.");

/// <summary>Reads kernel.tenant through the dedicated resolver role (SELECT on kernel.tenant only).</summary>
public interface ITenantDirectoryReader
{
    Task<TenantInfo?> FindBySlugAsync(string slug, CancellationToken ct);
    Task<TenantInfo?> FindByIdAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<TenantInfo>> ListActiveAsync(CancellationToken ct);
}

internal sealed class TenantDirectoryReader(ResolverDataSource source) : ITenantDirectoryReader
{
    private static readonly ConcurrentDictionary<string, (TenantInfo? Tenant, DateTime At)> Cache = new();
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private const string Columns = "id, slug, name_en, name_ar, region, edition, status, time_zone, default_language";

    public async Task<TenantInfo?> FindBySlugAsync(string slug, CancellationToken ct)
    {
        slug = slug.ToLowerInvariant();
        if (Cache.TryGetValue(slug, out var hit) && DateTime.UtcNow - hit.At < Ttl) return hit.Tenant;
        var list = await QueryAsync($"SELECT {Columns} FROM kernel.tenant WHERE slug = $1", ct, slug);
        var tenant = list.FirstOrDefault();
        Cache[slug] = (tenant, DateTime.UtcNow);
        return tenant;
    }

    public async Task<TenantInfo?> FindByIdAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {Columns} FROM kernel.tenant WHERE id = $1", ct, id)).FirstOrDefault();

    public Task<IReadOnlyList<TenantInfo>> ListActiveAsync(CancellationToken ct) =>
        QueryAsync($"SELECT {Columns} FROM kernel.tenant WHERE status = 'active' ORDER BY slug", ct);

    internal static void ClearCache() => Cache.Clear();

    private async Task<IReadOnlyList<TenantInfo>> QueryAsync(string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = source.DataSource.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<TenantInfo>();
        while (await r.ReadAsync(ct))
            list.Add(new TenantInfo(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8)));
        return list;
    }
}

public sealed class ResolverDataSource(NpgsqlDataSource dataSource)
{
    public NpgsqlDataSource DataSource { get; } = dataSource;
}

/// <summary>Maps a request host to a tenant slug: "{slug}.{baseDomain}[:port]".</summary>
public static class TenantHostParser
{
    public static string? SlugFromHost(string? host, IReadOnlyCollection<string> baseDomains)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var h = host.Trim().ToLowerInvariant();
        if (h.StartsWith('[')) return null; // IPv6 literal
        var colon = h.LastIndexOf(':');
        if (colon > 0) h = h[..colon];
        foreach (var bd in baseDomains)
        {
            var suffix = "." + bd.ToLowerInvariant().Trim('.');
            if (!h.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var label = h[..^suffix.Length];
            // exactly one label, DNS-safe
            if (label.Length is > 0 and <= 63 && !label.Contains('.') &&
                label.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
                label[0] != '-' && label[^1] != '-')
                return label;
        }
        // Custom domains (e.g. policies.customer.com) are mapped in M19; placeholder returns null here.
        return null;
    }
}
