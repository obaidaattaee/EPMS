using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Modules.Lib.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenSearch.Client;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// OpenSearch is optional: with search unreachable the library search answers from the database (same visibility rule,
/// marked degraded), suggestions keep working, writes never fail and are queued, and the catch-up job re-indexes them
/// once search is back.
/// </summary>
[Collection("epms")]
public sealed class SearchFallbackTests(EpmsFixture f)
{
    private const string Compliance = "u06", PolicyAdmin = "u05";

    /// <summary>A second app on the same database whose search client points at a closed port.</summary>
    private WebApplicationFactory<Program> SearchDown() => f.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.RemoveAll<IOpenSearchClient>();
        s.AddSingleton<IOpenSearchClient>(new OpenSearchClient(new ConnectionSettings(new Uri("http://127.0.0.1:9")).RequestTimeout(TimeSpan.FromSeconds(2))));
    }));

    private static HttpClient Client(WebApplicationFactory<Program> app, string user)
    {
        var c = app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://nour.localhost"), AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-Dev-User", user);
        return c;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static List<string?> Codes(JsonElement items) => items.EnumerateArray().Select(i => i.GetProperty("code").GetString()).ToList();

    [Fact]
    public async Task Search_and_suggestions_answer_from_the_database_with_the_same_visibility()
    {
        await using var down = SearchDown();
        var c = Client(down, Compliance);

        var result = await Json(await c.GetAsync("/api/v1/lib/search?q=POL-FN"));
        Assert.True(result.GetProperty("degraded").GetBoolean());
        var codes = Codes(result.GetProperty("items"));
        Assert.Contains("POL-FN-0005", codes);
        Assert.DoesNotContain("POL-FN-0009", codes); // restricted, not assigned to this user (BR-11 holds in the fallback too)
        Assert.Equal(0, (await Json(await c.GetAsync("/api/v1/lib/search?q=Delegation%20of%20Authority"))).GetProperty("total").GetInt32());

        var suggest = await Json(await c.GetAsync("/api/v1/lib/search/suggest?q=POL-FN"));
        Assert.Equal(["POL-FN-0005"], suggest.EnumerateArray().Select(s => s.GetProperty("code").GetString()));

        // Someone assigned to the restricted document finds it in the fallback as well.
        var assigned = await Json(await Client(down, PolicyAdmin).GetAsync("/api/v1/lib/search?q=Delegation%20of%20Authority"));
        Assert.Contains("POL-FN-0009", Codes(assigned.GetProperty("items")));

        // The healthy app still answers from full-text search.
        var normal = await Json(await f.Client(user: Compliance).GetAsync("/api/v1/lib/search?q=POL-FN"));
        Assert.False(normal.TryGetProperty("degraded", out var d) && d.GetBoolean());
    }

    [Fact]
    public async Task Writes_never_fail_while_search_is_down_and_are_reindexed_when_it_is_back()
    {
        var docId = (await Json(await f.Client(user: PolicyAdmin).GetAsync("/api/v1/lib/documents/POL-FN-0005"))).GetProperty("id").GetGuid();
        var backlog = $"SELECT count(*) FROM lib.search_backlog WHERE document_id = '{docId}'";

        await using (var down = SearchDown())
        {
            await using var scope = await down.Services.GetRequiredService<ITenantScopeFactory>().CreateAsync(f.Nour.Id, "test", default);
            await scope.ServiceProvider.GetRequiredService<LibIndexer>().ReindexAsync(docId, default); // no exception
        }
        Assert.Equal(1, await f.ScalarAsync(backlog, f.Nour.Id));

        // Search is reachable in the main app: the catch-up job empties the queue.
        await using (var scope = await f.TenantScope(f.Nour))
            await scope.ServiceProvider.GetRequiredService<LibSearchCatchUpJob>().RunAsync(new TenantJobContext(f.Nour.Id, "test-catch-up", null), default);
        Assert.Equal(0, await f.ScalarAsync(backlog, f.Nour.Id));
        Assert.Contains("POL-FN-0005", Codes((await Json(await f.Client(user: Compliance).GetAsync("/api/v1/lib/search?q=POL-FN"))).GetProperty("items")));
    }
}
