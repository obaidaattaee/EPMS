using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Lib.Application;

public sealed record SearchQuery(string? Q, string[]? Type, string[]? Cat, string[]? Lang, string[]? Status, string? Cursor, int? Limit);
public sealed record ClauseHit(string Number, string StableKey);
public sealed record SearchHit(Guid Id, string Code, string TypeCode, string? TitleEn, string? TitleAr, string? TitleHtml, string Status,
    string? VersionLabel, string DepartmentCode, CategoryRef? Category, string? SnippetHtml, ClauseHit? Clause, string? AttachmentName, double Relevance);
public sealed record FacetBucket(string Key, long Count);
/// <param name="Degraded">Full-text search was unavailable: these are title, summary and ID matches from the database (no facets, snippets or clause hits).</param>
public sealed record SearchResult(IReadOnlyList<SearchHit> Items, string? NextCursor, long Total, IReadOnlyDictionary<string, IReadOnlyList<FacetBucket>> Facets,
    bool Degraded = false);
public sealed record Suggestion(Guid Id, string Code, string? TitleEn, string? TitleAr, string Status);

/// <summary>
/// Full-text search over the tenant's library index (M03 §5.5). The visibility rule is a mandatory filter of every query, so invisible
/// documents never reach hits, facet counts or suggestions (BR-11). Highlights come from the original text; matching uses the analyzers.
/// </summary>
internal sealed class SearchService(LibSearchIndex index, LibIndexer indexer, ViewerService viewers, ITaxonomy taxonomy, DocumentService documents,
    SearchCircuit circuit, ILogger<SearchService> log)
{
    private static readonly (string Facet, string Field)[] Facets =
    [
        ("type", "type"), ("category", "category"), ("language", "languages"), ("status", "status"), ("classification", "classification"), ("framework", "framework_ids"),
    ];

    private static JsonArray Arr(params JsonNode?[] items) => new(items);
    private static JsonArray Strs(IEnumerable<string> v) => new(v.Select(x => (JsonNode)x).ToArray());

    private async Task<JsonObject> VisibilityAsync(CancellationToken ct) => RuleCompiler.ToSearch(VisibilityRule.For(await viewers.CurrentAsync(ct)));

    /// <summary>The text query: titles (3), summaries (1.5), clauses (1) and attachments (0.7), both languages, plus ID prefix.</summary>
    internal static JsonObject TextQuery(string q) => new()
    {
        ["bool"] = new JsonObject
        {
            ["should"] = Arr(
                new JsonObject { ["term"] = new JsonObject { ["code"] = new JsonObject { ["value"] = q.ToLowerInvariant(), ["boost"] = 10 } } },
                new JsonObject { ["match"] = new JsonObject { ["code.prefix"] = new JsonObject { ["query"] = q, ["boost"] = 4 } } },
                new JsonObject
                {
                    ["multi_match"] = new JsonObject
                    {
                        ["query"] = q, ["type"] = "best_fields", ["minimum_should_match"] = "2<75%",
                        ["fields"] = Strs(["title_en^3", "title_ar^3", "summary_en^1.5", "summary_ar^1.5"]),
                    },
                },
                new JsonObject
                {
                    ["multi_match"] = new JsonObject { ["query"] = q, ["type"] = "phrase", ["fields"] = Strs(["title_en^4", "title_ar^4"]) },
                },
                new JsonObject
                {
                    ["nested"] = new JsonObject
                    {
                        ["path"] = "clauses", ["score_mode"] = "max",
                        ["query"] = new JsonObject
                        {
                            ["multi_match"] = new JsonObject
                            {
                                ["query"] = q, ["minimum_should_match"] = "2<75%", ["fields"] = Strs(["clauses.text_en", "clauses.text_ar"]),
                            },
                        },
                        ["inner_hits"] = new JsonObject
                        {
                            ["size"] = 1, ["_source"] = Strs(["clauses.number", "clauses.stable_key"]),
                            ["highlight"] = Highlight(220, 1, "clauses.text_en", "clauses.text_ar"),
                        },
                    },
                },
                new JsonObject
                {
                    ["nested"] = new JsonObject
                    {
                        ["path"] = "attachments", ["score_mode"] = "max",
                        ["query"] = new JsonObject
                        {
                            ["multi_match"] = new JsonObject
                            {
                                ["query"] = q, ["minimum_should_match"] = "2<75%", ["boost"] = 0.7,
                                ["fields"] = Strs(["attachments.text", "attachments.text.ar", "attachments.name"]),
                            },
                        },
                        ["inner_hits"] = new JsonObject
                        {
                            ["size"] = 1, ["_source"] = Strs(["attachments.name", "attachments.file_id"]),
                            ["highlight"] = Highlight(220, 1, "attachments.text", "attachments.text.ar"),
                        },
                    },
                }),
            ["minimum_should_match"] = 1,
        },
    };

    private static JsonObject Highlight(int fragment, int count, params string[] fields)
    {
        var f = new JsonObject();
        foreach (var x in fields) f[x] = new JsonObject { ["fragment_size"] = fragment, ["number_of_fragments"] = count, ["no_match_size"] = 0 };
        return new JsonObject { ["encoder"] = "html", ["pre_tags"] = Arr("<mark>"), ["post_tags"] = Arr("</mark>"), ["fields"] = f };
    }

    private static Dictionary<string, string[]> Selected(SearchQuery q) => new()
    {
        ["type"] = Clean(q.Type), ["category"] = Clean(q.Cat), ["language"] = Clean(q.Lang), ["status"] = Clean(q.Status),
    };

    private static string[] Clean(string[]? v) =>
        (v ?? []).SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct().ToArray();

    private static string FieldOf(string facet) => Facets.First(f => f.Facet == facet).Field;

    private static JsonArray FacetFilters(Dictionary<string, string[]> selected, string? except) =>
        new(selected.Where(s => s.Key != except && s.Value.Length > 0)
            .Select(s => (JsonNode)new JsonObject { ["terms"] = new JsonObject { [FieldOf(s.Key)] = Strs(s.Value) } }).ToArray());

    public async Task<SearchResult> SearchAsync(SearchQuery q, CancellationToken ct)
    {
        if (circuit.IsOpen) return await FallbackAsync(q, ct);
        var text = (q.Q ?? "").Trim();
        var selected = Selected(q);
        var offset = Cursor.Decode<OffsetCursor>(q.Cursor)?.O ?? 0;
        var limit = Cursor.Limit(q.Limit);
        var visibility = await VisibilityAsync(ct);

        // Disjunctive facets: each facet counts with every other selected facet applied, but not its own.
        var aggs = new JsonObject();
        foreach (var (facet, field) in Facets)
            aggs[facet] = new JsonObject
            {
                ["filter"] = new JsonObject { ["bool"] = new JsonObject { ["filter"] = FacetFilters(selected, facet) } },
                ["aggs"] = new JsonObject { ["v"] = new JsonObject { ["terms"] = new JsonObject { ["field"] = field, ["size"] = 50 } } },
            };

        var body = new JsonObject
        {
            ["from"] = offset, ["size"] = limit, ["track_total_hits"] = true, ["track_scores"] = true,
            ["_source"] = Strs(["id", "code", "type", "title_en", "title_ar", "summary_en", "summary_ar", "status", "version_label", "department", "category"]),
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["filter"] = Arr(visibility),
                    ["must"] = Arr(text.Length == 0 ? new JsonObject { ["match_all"] = new JsonObject() } : TextQuery(text)),
                },
            },
            ["post_filter"] = new JsonObject { ["bool"] = new JsonObject { ["filter"] = FacetFilters(selected, null) } },
            ["aggs"] = aggs,
            ["highlight"] = Highlight(200, 1, "title_en", "title_ar", "summary_en", "summary_ar"),
            ["sort"] = text.Length == 0 ? Arr(new JsonObject { ["title_en.raw"] = "asc" }) : Arr("_score", new JsonObject { ["code"] = "asc" }),
        };
        ((JsonObject)body["highlight"]!["fields"]!)["title_en"]!["number_of_fragments"] = 0;
        ((JsonObject)body["highlight"]!["fields"]!)["title_ar"]!["number_of_fragments"] = 0;

        JsonNode res;
        try
        {
            await indexer.EnsureAsync(ct);
            res = await index.SearchAsync(body, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            circuit.Trip();
            log.LogWarning(e, "Full-text search unavailable; answering from the database");
            return await FallbackAsync(q, ct);
        }

        var cats = (await taxonomy.CategoriesAsync(ct)).ToDictionary(c => c.Id.ToString(), c => new CategoryRef(c.Id, c.Key, c.NameEn, c.NameAr, c.Icon, c.Tone));
        var hits = res["hits"]!["hits"]!.AsArray();
        var max = res["hits"]!["max_score"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? res["hits"]!["max_score"]!.GetValue<double>() : 0;
        var items = hits.Select(h => Hit(h!, cats, max)).ToList();
        var total = res["hits"]!["total"]!["value"]!.GetValue<long>();
        var facets = Facets.ToDictionary(f => f.Facet, f => (IReadOnlyList<FacetBucket>)(res["aggregations"]?[f.Facet]?["v"]?["buckets"]?.AsArray() ?? [])
            .Select(b => new FacetBucket(b!["key"]!.ToString(), b["doc_count"]!.GetValue<long>())).ToList());
        return new SearchResult(items, offset + items.Count < total ? Cursor.Encode(new OffsetCursor(offset + items.Count)) : null, total, facets);
    }

    private static string? First(JsonNode? highlight, params string[] fields)
    {
        foreach (var f in fields)
            if (highlight?[f]?.AsArray() is { Count: > 0 } a) return a[0]!.GetValue<string>();
        return null;
    }

    private static string Escape(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");

    internal static SearchHit Hit(JsonNode h, IReadOnlyDictionary<string, CategoryRef> cats, double max)
    {
        var s = h["_source"]!;
        string? Str(string k) => s[k]?.GetValue<string>();
        var hl = h["highlight"];
        ClauseHit? clause = null;
        string? snippet = null, attachment = null;
        var clauseHit = h["inner_hits"]?["clauses"]?["hits"]?["hits"]?.AsArray().FirstOrDefault();
        if (clauseHit is not null)
        {
            var src = clauseHit["_source"]!;
            clause = new ClauseHit(src["number"]!.GetValue<string>(), src["stable_key"]!.GetValue<string>());
            snippet = First(clauseHit["highlight"], "clauses.text_en", "clauses.text_ar");
        }
        if (snippet is null && h["inner_hits"]?["attachments"]?["hits"]?["hits"]?.AsArray().FirstOrDefault() is { } att)
        {
            var t = First(att["highlight"], "attachments.text", "attachments.text.ar");
            if (t is not null) { snippet = t; attachment = att["_source"]?["name"]?.GetValue<string>(); }
        }
        if (snippet is null) clause = null;
        snippet ??= First(hl, "summary_en", "summary_ar") ?? (Str("summary_en") ?? Str("summary_ar")) switch { { } x => Escape(x), _ => null };
        var titleHtml = First(hl, "title_en", "title_ar");
        var score = h["_score"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? h["_score"]!.GetValue<double>() : 0;
        return new SearchHit(Guid.Parse(Str("id")!), Str("code")!, Str("type")!, Str("title_en"), Str("title_ar"), titleHtml, Str("status")!,
            Str("version_label"), Str("department")!, cats.GetValueOrDefault(Str("category") ?? ""), snippet, clause, attachment,
            max > 0 ? Math.Round(score / max, 3) : 0);
    }

    internal static bool CodeLike(string q) => System.Text.RegularExpressions.Regex.IsMatch(q, "^[A-Za-z]{2,5}-[A-Za-z0-9-]*$");

    public async Task<IReadOnlyList<Suggestion>> SuggestAsync(string? q, CancellationToken ct)
    {
        var text = (q ?? "").Trim();
        if (text.Length == 0) return [];
        if (circuit.IsOpen) return await SuggestFallbackAsync(text, ct);
        var body = new JsonObject
        {
            ["size"] = 8,
            ["_source"] = Strs(["id", "code", "title_en", "title_ar", "status"]),
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["filter"] = Arr(await VisibilityAsync(ct)),
                    // An ID-like query ("POL-IT") matches codes only; otherwise titles too.
                    ["should"] = CodeLike(text)
                        ? Arr(new JsonObject { ["match"] = new JsonObject { ["code.prefix"] = new JsonObject { ["query"] = text } } })
                        : Arr(
                            new JsonObject { ["match"] = new JsonObject { ["code.prefix"] = new JsonObject { ["query"] = text, ["boost"] = 5 } } },
                            new JsonObject { ["match_phrase_prefix"] = new JsonObject { ["title_en"] = new JsonObject { ["query"] = text, ["boost"] = 2 } } },
                            new JsonObject { ["match_phrase_prefix"] = new JsonObject { ["title_ar"] = new JsonObject { ["query"] = text, ["boost"] = 2 } } },
                            new JsonObject { ["multi_match"] = new JsonObject { ["query"] = text, ["fields"] = Strs(["title_en", "title_ar"]), ["operator"] = "and" } }),
                    ["minimum_should_match"] = 1,
                },
            },
        };
        try
        {
            await indexer.EnsureAsync(ct);
            var res = await index.SearchAsync(body, ct);
            return res["hits"]!["hits"]!.AsArray().Select(h => h!["_source"]!).Select(s => new Suggestion(Guid.Parse(s["id"]!.GetValue<string>()),
                s["code"]!.GetValue<string>(), s["title_en"]?.GetValue<string>(), s["title_ar"]?.GetValue<string>(), s["status"]!.GetValue<string>())).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            circuit.Trip();
            log.LogWarning(e, "Suggestions from search unavailable; answering from the database");
            return await SuggestFallbackAsync(text, ct);
        }
    }

    private static string? Csv(string[]? v) => Clean(v) is { Length: > 0 } a ? string.Join(',', a) : null;

    /// <summary>Search is optional: the library list query (title, summary and ID, Arabic-normalised; the same visibility rule)
    /// answers while it is down. Published-side documents only, never more than the full-text search would show.</summary>
    private async Task<SearchResult> FallbackAsync(SearchQuery q, CancellationToken ct)
    {
        var page = await documents.ListAsync(new DocumentQuery(View: "library", Q: q.Q, Type: Csv(q.Type), Category: Csv(q.Cat), Lang: Csv(q.Lang),
            Status: Csv(q.Status), Cursor: q.Cursor, Limit: q.Limit), ct);
        var items = page.Items.Select(d => new SearchHit(d.Id, d.Code, d.TypeCode, d.TitleEn, d.TitleAr, null, d.Status, d.VersionLabel, d.DepartmentCode,
            d.Category, (d.SummaryEn ?? d.SummaryAr) is { } s ? Escape(s) : null, null, null, 0)).ToList();
        var facets = Facets.ToDictionary(f => f.Facet, _ => (IReadOnlyList<FacetBucket>)[]);
        return new SearchResult(items, page.NextCursor, page.Total ?? items.Count, facets, Degraded: true);
    }

    private async Task<IReadOnlyList<Suggestion>> SuggestFallbackAsync(string text, CancellationToken ct) =>
        (await documents.ListAsync(new DocumentQuery(View: "library", Q: text, Sort: "code", Limit: 8), ct)).Items
            .Select(d => new Suggestion(d.Id, d.Code, d.TitleEn, d.TitleAr, d.Status)).ToList();
}
