using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel;
using Epms.Kernel.Search;
using Epms.Kernel.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenSearch.Client;
using OpenSearch.Net;

namespace Epms.Modules.Lib.Infrastructure;

/// <summary>
/// The per-tenant library index "{prefix}-{tenantId}-lib-v1" (M03 §5.5): one entry per document with nested clauses and
/// attachments, the Arabic analyzer (normalization + light stemmer), English stemming and an edge-ngram code field.
/// </summary>
internal sealed class LibSearchIndex(IOpenSearchClient client, ITenantContext tenant, IOptions<KernelOptions> options, ILogger<LibSearchIndex> log)
{
    public const string IndexVersion = "lib-v1";
    private static readonly ConcurrentDictionary<string, bool> Ready = new();

    public string Name => SearchIndexNames.For(options.Value.Search.IndexPrefix, tenant.TenantId, IndexVersion);

    private static readonly string Mapping = """
    {
      "settings": {
        "number_of_shards": 1,
        "analysis": {
          "char_filter": {
            "ar_fold": { "type": "mapping", "mappings": ["أ=>ا", "إ=>ا", "آ=>ا", "ٱ=>ا", "ى=>ي", "ة=>ه", "ـ=>"] }
          },
          "filter": {
            "code_edge": { "type": "edge_ngram", "min_gram": 2, "max_gram": 20 }
          },
          "normalizer": {
            "lower": { "type": "custom", "filter": ["lowercase"] }
          },
          "analyzer": {
            "ar_text": { "type": "custom", "tokenizer": "standard", "char_filter": ["ar_fold"],
                         "filter": ["lowercase", "decimal_digit", "arabic_normalization", "arabic_stem"] },
            "en_text": { "type": "english" },
            "code_prefix": { "type": "custom", "tokenizer": "keyword", "filter": ["lowercase", "code_edge"] },
            "code_search": { "type": "custom", "tokenizer": "keyword", "filter": ["lowercase"] }
          }
        }
      },
      "mappings": {
        "properties": {
          "id": { "type": "keyword" },
          "code": { "type": "keyword", "normalizer": "lower",
                    "fields": { "prefix": { "type": "text", "analyzer": "code_prefix", "search_analyzer": "code_search" } } },
          "title_en": { "type": "text", "analyzer": "en_text", "fields": { "raw": { "type": "keyword" } } },
          "title_ar": { "type": "text", "analyzer": "ar_text" },
          "summary_en": { "type": "text", "analyzer": "en_text" },
          "summary_ar": { "type": "text", "analyzer": "ar_text" },
          "type": { "type": "keyword" },
          "category": { "type": "keyword" },
          "department": { "type": "keyword" },
          "status": { "type": "keyword" },
          "classification": { "type": "keyword" },
          "owner_id": { "type": "keyword" },
          "framework_ids": { "type": "keyword" },
          "control_ids": { "type": "keyword" },
          "languages": { "type": "keyword" },
          "tags": { "type": "keyword" },
          "acl": { "type": "keyword" },
          "reviewer_ids": { "type": "keyword" },
          "attestation_required": { "type": "keyword" },
          "version_label": { "type": "keyword" },
          "effective_date": { "type": "date" },
          "next_review_date": { "type": "date" },
          "clauses": { "type": "nested", "properties": {
              "stable_key": { "type": "keyword" }, "number": { "type": "keyword" },
              "text_en": { "type": "text", "analyzer": "en_text" }, "text_ar": { "type": "text", "analyzer": "ar_text" } } },
          "attachments": { "type": "nested", "properties": {
              "file_id": { "type": "keyword" }, "name": { "type": "text", "analyzer": "en_text" },
              "text": { "type": "text", "analyzer": "en_text", "fields": { "ar": { "type": "text", "analyzer": "ar_text" } } } } }
        }
      }
    }
    """;

    /// <summary>Creates the index when missing and fills it from the database (the loader runs only then).</summary>
    public async Task EnsureAsync(Func<CancellationToken, Task<IReadOnlyList<JsonObject>>> loadAll, CancellationToken ct)
    {
        var name = Name;
        if (Ready.ContainsKey(name)) return;
        var exists = await client.LowLevel.Indices.ExistsAsync<VoidResponse>(name, ctx: ct);
        if (exists.HttpStatusCode == 404)
        {
            var created = await client.LowLevel.Indices.CreateAsync<StringResponse>(name, PostData.String(Mapping), ctx: ct);
            if (!created.Success && !(created.Body ?? "").Contains("resource_already_exists_exception"))
                throw new InvalidOperationException("Library index creation failed: " + created.Body);
            var docs = await loadAll(ct);
            await BulkAsync(docs, ct);
            log.LogInformation("Library index {Index} created with {Count} documents", name, docs.Count);
        }
        else if (!exists.Success) throw new InvalidOperationException("Search is unavailable: " + exists.DebugInformation);
        Ready[name] = true;
    }

    public async Task IndexAsync(JsonObject doc, CancellationToken ct)
    {
        var res = await client.LowLevel.IndexAsync<StringResponse>(Name, doc["id"]!.GetValue<string>(), PostData.String(doc.ToJsonString()),
            new IndexRequestParameters { Refresh = Refresh.WaitFor }, ct);
        if (!res.Success) throw new InvalidOperationException("Indexing failed: " + res.Body);
    }

    public async Task BulkAsync(IReadOnlyList<JsonObject> docs, CancellationToken ct)
    {
        if (docs.Count == 0) return;
        foreach (var chunk in docs.Chunk(500))
        {
            var sb = new StringBuilder();
            foreach (var d in chunk)
            {
                sb.Append(new JsonObject { ["index"] = new JsonObject { ["_id"] = d["id"]!.GetValue<string>() } }.ToJsonString()).Append('\n');
                sb.Append(d.ToJsonString()).Append('\n');
            }
            var res = await client.LowLevel.BulkAsync<StringResponse>(Name, PostData.String(sb.ToString()),
                new BulkRequestParameters { Refresh = Refresh.WaitFor }, ct);
            if (!res.Success || (res.Body ?? "").Contains("\"errors\":true")) throw new InvalidOperationException("Bulk indexing failed: " + Truncate(res.Body));
        }
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await client.LowLevel.DeleteAsync<StringResponse>(Name, id.ToString(), new DeleteRequestParameters { Refresh = Refresh.WaitFor }, ct);

    public async Task<JsonNode> SearchAsync(JsonObject body, CancellationToken ct)
    {
        var res = await client.LowLevel.SearchAsync<StringResponse>(Name, PostData.String(body.ToJsonString()), new SearchRequestParameters(), ct);
        if (!res.Success) throw new InvalidOperationException("Search failed: " + Truncate(res.Body));
        return JsonNode.Parse(res.Body)!;
    }

    public enum Probe { Up, Missing, Down }

    /// <summary>Whether search is reachable and the tenant's index exists. A missing index (search reset or a new volume) is
    /// forgotten here, so the next <see cref="EnsureAsync"/> recreates it and fills it from the database.</summary>
    public async Task<Probe> ProbeAsync(CancellationToken ct)
    {
        try
        {
            var exists = await client.LowLevel.Indices.ExistsAsync<VoidResponse>(Name, ctx: ct);
            if (exists.HttpStatusCode == 404) { Ready.TryRemove(Name, out _); return Probe.Missing; }
            return exists.Success ? Probe.Up : Probe.Down;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return Probe.Down; }
    }

    /// <summary>Drops the index (rebuilt on next use). Used after seeding changes and by tests.</summary>
    public async Task DropAsync(CancellationToken ct)
    {
        Ready.TryRemove(Name, out _);
        await client.LowLevel.Indices.DeleteAsync<StringResponse>(Name, ctx: ct);
    }

    private static string Truncate(string? s) => s is null ? "" : s.Length > 600 ? s[..600] : s;
}
