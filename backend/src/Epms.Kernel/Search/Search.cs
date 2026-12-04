using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Microsoft.Extensions.Options;
using OpenSearch.Client;

namespace Epms.Kernel.Search;

/// <summary>
/// Base search document. <see cref="Acl"/> holds the principals allowed to see it ("tenant:*", "user:u01",
/// "perm:doc.view_drafts", "org:FIN"…); queries always filter on it (SDC-14).
/// </summary>
public class SearchDocument
{
    public string Id { get; set; } = "";
    public string Module { get; set; } = "";
    public string Type { get; set; } = "";
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string? BodyEn { get; set; }
    public string? BodyAr { get; set; }
    public string[] Acl { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record SearchHit(string Id, string Module, string Type, string? TitleEn, string? TitleAr, double Score);
public sealed record SearchResult(IReadOnlyList<SearchHit> Hits, long Total);

public interface ISearchIndexer
{
    Task IndexAsync(SearchDocument doc, CancellationToken ct);
    Task DeleteAsync(string module, string id, CancellationToken ct);
}

public interface ISearchQuery
{
    Task<SearchResult> SearchAsync(string module, string text, int limit, CancellationToken ct);
}

/// <summary>Supplies the principals of the current caller. M01 extends it with org units, roles, audiences.</summary>
public interface ISearchPrincipalProvider
{
    IReadOnlyList<string> PrincipalsOfCurrentUser();
}

internal sealed class DefaultSearchPrincipalProvider(ICurrentUser user) : ISearchPrincipalProvider
{
    public IReadOnlyList<string> PrincipalsOfCurrentUser()
    {
        if (!user.IsAuthenticated) return [];
        var list = new List<string> { "tenant:*" };
        if (user.UserId is { } id) list.Add("user:" + id);
        list.AddRange(user.Permissions.Keys.Select(k => "perm:" + k));
        return list;
    }
}

/// <summary>Per-tenant index naming (ARC-03): "{prefix}-{tenantId}-{module}".</summary>
public static class SearchIndexNames
{
    public static string For(string prefix, Guid tenantId, string module) =>
        $"{prefix}-{tenantId:N}-{module.ToLowerInvariant()}";
}

internal sealed class OpenSearchService(IOpenSearchClient client, ITenantContext tenant, ISearchPrincipalProvider principals,
    IOptions<KernelOptions> options) : ISearchIndexer, ISearchQuery
{
    private static readonly HashSet<string> Created = [];

    private string IndexFor(string module) => SearchIndexNames.For(options.Value.Search.IndexPrefix, tenant.TenantId, module);

    private async Task EnsureIndexAsync(string index, CancellationToken ct)
    {
        lock (Created) if (Created.Contains(index)) return;
        if (!(await client.Indices.ExistsAsync(index, ct: ct)).Exists)
        {
            var res = await client.Indices.CreateAsync(index, c => c
                .Settings(s => s.Analysis(a => a.Analyzers(an => an
                    .Standard("en_std", st => st.StopWords("_english_"))
                    .Custom("ar_text", cu => cu.Tokenizer("standard").Filters("lowercase", "decimal_digit", "arabic_normalization")))))
                .Map<SearchDocument>(m => m.Properties(p => p
                    .Keyword(k => k.Name(d => d.Id))
                    .Keyword(k => k.Name(d => d.Module))
                    .Keyword(k => k.Name(d => d.Type))
                    .Keyword(k => k.Name(d => d.Acl))
                    .Text(t => t.Name(d => d.TitleEn).Analyzer("english"))
                    .Text(t => t.Name(d => d.BodyEn).Analyzer("english"))
                    .Text(t => t.Name(d => d.TitleAr).Analyzer("arabic"))
                    .Text(t => t.Name(d => d.BodyAr).Analyzer("arabic"))
                    .Date(d => d.Name(x => x.UpdatedAt)))), ct);
            if (!res.IsValid && res.ServerError?.Error?.Type != "resource_already_exists_exception")
                throw new InvalidOperationException("Index creation failed: " + res.DebugInformation);
        }
        lock (Created) Created.Add(index);
    }

    public async Task IndexAsync(SearchDocument doc, CancellationToken ct)
    {
        var index = IndexFor(doc.Module);
        await EnsureIndexAsync(index, ct);
        var res = await client.IndexAsync(doc, i => i.Index(index).Id(doc.Id).Refresh(OpenSearch.Net.Refresh.WaitFor), ct);
        if (!res.IsValid) throw new InvalidOperationException("Indexing failed: " + res.DebugInformation);
    }

    public async Task DeleteAsync(string module, string id, CancellationToken ct) =>
        await client.DeleteAsync<SearchDocument>(id, d => d.Index(IndexFor(module)), ct);

    public async Task<SearchResult> SearchAsync(string module, string text, int limit, CancellationToken ct)
    {
        var acl = principals.PrincipalsOfCurrentUser();
        if (acl.Count == 0) return new SearchResult([], 0);
        var index = IndexFor(module);
        if (!(await client.Indices.ExistsAsync(index, ct: ct)).Exists) return new SearchResult([], 0);
        var res = await client.SearchAsync<SearchDocument>(s => s
            .Index(index)
            .Size(Math.Clamp(limit, 1, 100))
            .Query(q => q.Bool(b => b
                .Must(m => m.MultiMatch(mm => mm.Query(text).Fields(f => f
                    .Field(d => d.TitleEn, 3).Field(d => d.TitleAr, 3).Field(d => d.BodyEn).Field(d => d.BodyAr))))
                // Permission filter inside the query, never after it (SDC-14).
                .Filter(f => f.Terms(t => t.Field(d => d.Acl).Terms(acl))))), ct);
        if (!res.IsValid) throw new InvalidOperationException("Search failed: " + res.DebugInformation);
        return new SearchResult(res.Hits.Select(h => new SearchHit(h.Source.Id, h.Source.Module, h.Source.Type,
            h.Source.TitleEn, h.Source.TitleAr, h.Score ?? 0)).ToList(), res.Total);
    }
}
