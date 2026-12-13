using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

[Collection("epms")]
public sealed class TenancyTests(EpmsFixture f)
{
    [Fact]
    public async Task Rls_fails_closed_without_tenant_setting()
    {
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM sample.item", cs: f.AppConnectionString));
        Assert.True(await f.ScalarAsync("SELECT count(*) FROM sample.item", f.Nour.Id, f.AppConnectionString) > 0);
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM sample.item WHERE tenant_id = '{f.TestB.Id}'", f.Nour.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task App_role_cannot_write_to_another_tenant()
    {
        await using var conn = new NpgsqlConnection(f.AppConnectionString);
        await conn.OpenAsync();
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{f.Nour.Id}', false)", conn)) await set.ExecuteNonQueryAsync();
        await using var cmd = new NpgsqlCommand(
            $"INSERT INTO sample.item (id, tenant_id, code, name, created_at, updated_at) VALUES (gen_random_uuid(), '{f.TestB.Id}', 'X-SNEAK', 'x', now(), now())", conn);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState); // RLS WITH CHECK violation
    }

    [Fact]
    public async Task Each_tenant_lists_only_its_own_items()
    {
        var a = await f.Client("nour").GetFromJsonAsync<JsonElement>("/api/v1/sample/items?limit=200");
        var b = await f.Client("test-b").GetFromJsonAsync<JsonElement>("/api/v1/sample/items?limit=200");
        var aNames = a.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();
        var bNames = b.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();
        Assert.Contains(aNames, n => n!.Contains("(nour)"));
        Assert.DoesNotContain(aNames, n => n!.Contains("(test-b)"));
        Assert.DoesNotContain(bNames, n => n!.Contains("(nour)"));
    }

    [Fact]
    public async Task Token_for_another_organization_gets_tenant_mismatch()
    {
        var res = await f.Client("nour", org: "test-b").GetAsync("/api/v1/sample/items");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("tenant_mismatch", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Expired_tenant_entry_is_refreshed_by_one_caller_while_the_rest_keep_the_previous_answer()
    {
        // A resolver whose database cannot be reached: every caller that queries fails, so failures count the reads.
        await using var unreachable = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1;Pooling=false");
        var reader = new Epms.Kernel.Tenancy.TenantDirectoryReader(new Epms.Kernel.Tenancy.ResolverDataSource(unreachable));
        const string slug = "stampede-probe";
        Epms.Kernel.Tenancy.TenantDirectoryReader.SetCached(slug, f.Nour, DateTime.UtcNow.AddMinutes(-5));
        var results = await Task.WhenAll(Enumerable.Range(0, 200).Select(async _ =>
        {
            try { return await reader.FindBySlugAsync(slug, default); }
            catch (NpgsqlException) { return null; }
        }));
        Assert.Equal(1, results.Count(r => r is null));
        Assert.Equal(199, results.Count(r => r?.Id == f.Nour.Id));
    }

    [Fact]
    public async Task Unknown_tenant_and_missing_tenant_are_rejected()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client("nobody").GetAsync("/api/v1/kernel/flags")).StatusCode);
        var c = f.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        c.DefaultRequestHeaders.Add("X-Dev-User", "u01");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/v1/kernel/flags")).StatusCode);
    }

    /// <summary>
    /// Reusable sweep (runs for every module that registers endpoints): every /api endpoint, called on tenant B's host
    /// with an identity claiming tenant A and holding every permission, must never return 2xx with data.
    /// Then: B's own identity asking for A's object ids must get 403/404.
    /// </summary>
    [Fact]
    public async Task Cross_tenant_sweep_over_every_endpoint()
    {
        var sources = f.Services.GetRequiredService<IEnumerable<EndpointDataSource>>();
        var endpoints = sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/") == true).ToList();
        Assert.NotEmpty(endpoints);

        // A's object ids
        var aItem = (await f.Client("nour").GetFromJsonAsync<JsonElement>("/api/v1/sample/items?limit=1"))
            .GetProperty("items")[0].GetProperty("id").GetString()!;
        var allRoles = string.Join(',', RoleTemplatesKeys());

        var failures = new List<string>();
        foreach (var e in endpoints)
        {
            var methods = e.Metadata.OfType<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().FirstOrDefault()?.HttpMethods ?? ["GET"];
            var path = "/" + string.Join('/', e.RoutePattern.PathSegments.Select(seg => string.Concat(seg.Parts.Select(p => p switch
            {
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart l => l.Content,
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart pp when pp.Name == "id" => aItem,
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart pp when pp.Name == "key" => "sample.items",
                _ => "x",
            }))));
            foreach (var method in methods)
            {
                // 1) cross-tenant token
                var r1 = await Send(f.Client("test-b", "u06", allRoles, org: "nour"), method, path);
                if (r1.IsSuccessStatusCode) failures.Add($"{method} {path} (mismatch) → {(int)r1.StatusCode}");
                // 2) tenant B identity asking for A's ids
                if (e.RoutePattern.Parameters.Any(p => p.Name == "id"))
                {
                    var r2 = await Send(f.Client("test-b", "u06", allRoles), method, path);
                    if (r2.IsSuccessStatusCode) failures.Add($"{method} {path} (B reading A's id) → {(int)r2.StatusCode}");
                }
            }
        }
        Assert.Empty(failures);
    }

    private static Task<HttpResponseMessage> Send(HttpClient c, string method, string path)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT" or "PATCH") req.Content = JsonContent.Create(new { name = "x", code = "X-1" });
        req.Headers.IfMatch.ParseAdd("\"v1\"");
        return c.SendAsync(req);
    }

    internal static IEnumerable<string> RoleTemplatesKeys() => Epms.Kernel.Security.RoleTemplates.Load().Templates.Keys;
}

[Collection("epms")]
public sealed class AuditTests(EpmsFixture f)
{
    [Fact]
    public async Task Audit_row_is_written_in_the_same_transaction()
    {
        var before = await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = '{f.Nour.Id}'");
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteAsync(_ =>
            {
                audit.Record("test.rollback", "test", "1");
                throw new InvalidOperationException("boom");
            }));
            Assert.Throws<InvalidOperationException>(() => audit.Record("test.outside", "test", "1")); // outside a transaction
        }
        Assert.Equal(before, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = '{f.Nour.Id}'"));

        var res = await f.Client().PostAsJsonAsync("/api/v1/sample/items", new { code = "AUD-1", name = "Audited" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(before + 1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = '{f.Nour.Id}'"));
    }

    [Fact]
    public async Task App_role_cannot_update_or_delete_audit_rows()
    {
        foreach (var sql in new[] { "UPDATE kernel.audit_event SET action = 'x'", "DELETE FROM kernel.audit_event" })
        {
            await using var conn = new NpgsqlConnection(f.AppConnectionString);
            await conn.OpenAsync();
            await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{f.Nour.Id}', false)", conn)) await set.ExecuteNonQueryAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        }
        // Even the owner is blocked by the trigger.
        await using var mc = new NpgsqlConnection(f.MigratorConnectionString);
        await mc.OpenAsync();
        await using var upd = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{f.Nour.Id}', false); UPDATE kernel.audit_event SET action = 'x'", mc);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => upd.ExecuteNonQueryAsync());
        Assert.Contains("immutable_record", ex.MessageText);
    }

    [Fact]
    public async Task Chain_verifies_for_1000_events_and_detects_tampering()
    {
        // Dedicated tenant so tampering doesn't affect other tests.
        var tenantId = Guid.CreateVersion7();
        await using (var mc = new NpgsqlConnection(f.MigratorConnectionString))
        {
            await mc.OpenAsync();
            await using var ins = new NpgsqlCommand($"""
                INSERT INTO kernel.tenant (id, slug, name_en, name_ar, region, edition, status, time_zone, default_language)
                VALUES ('{tenantId}', 'audit-{tenantId:N}'::text, 'Audit', 'تدقيق', 'ksa', 'shared', 'active', 'Asia/Riyadh', 'en')
                """, mc);
            await ins.ExecuteNonQueryAsync();
            await using var flag = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenantId}', false); INSERT INTO kernel.feature_flag VALUES ('{tenantId}', 'kernel.sample', true, 'override', now())", mc);
            await flag.ExecuteNonQueryAsync();
        }
        var tenant = (await f.Services.GetRequiredService<Epms.Kernel.Tenancy.ITenantDirectoryReader>().FindByIdAsync(tenantId, default))!;
        // A new tenant is provisioned like the seed command does: every module seeds it (M01 adds its users and roles).
        await using (var scope = await f.TenantScope(tenant))
            foreach (var m in scope.ServiceProvider.GetRequiredService<IReadOnlyList<Epms.Kernel.Modules.IModule>>())
                await m.SeedAsync(scope.ServiceProvider, tenant, default);
        var client = f.Client($"audit-{tenantId:N}", "u07");
        var seeded = (await client.GetFromJsonAsync<JsonElement>("/api/v1/kernel/audit/verify")).GetProperty("checked").GetInt64();

        await using (var scope = await f.TenantScope(tenant))
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
            for (var batch = 0; batch < 10; batch++)
                await uow.ExecuteAsync(_ =>
                {
                    for (var i = 0; i < 100; i++) audit.Record("test.event", "test", $"{batch}-{i}", new { i }, new { i = i + 1, label = "نص عربي" });
                    return Task.CompletedTask;
                });
        }

        var ok = await client.GetFromJsonAsync<JsonElement>("/api/v1/kernel/audit/verify");
        Assert.True(ok.GetProperty("ok").GetBoolean());
        Assert.Equal(seeded + 1000, ok.GetProperty("checked").GetInt64());

        // Superuser tampers with row 500 (bypassing the trigger).
        await using (var sc = new NpgsqlConnection(f.SuperConnectionString))
        {
            await sc.OpenAsync();
            await using var t = new NpgsqlCommand($"""
                SET session_replication_role = replica;
                UPDATE kernel.audit_event SET object_id = 'tampered' WHERE tenant_id = '{tenantId}' AND seq = {seeded + 500};
                SET session_replication_role = DEFAULT;
                """, sc);
            await t.ExecuteNonQueryAsync();
        }
        var broken = await client.GetFromJsonAsync<JsonElement>("/api/v1/kernel/audit/verify");
        Assert.False(broken.GetProperty("ok").GetBoolean());
        Assert.Equal(seeded + 500, broken.GetProperty("firstBrokenSeq").GetInt64());
    }
}

[Collection("epms")]
public sealed class ApiConventionTests(EpmsFixture f)
{
    [Fact]
    public async Task Invalid_body_returns_localized_problem_details()
    {
        var res = await f.Client(lang: "ar").PostAsJsonAsync("/api/v1/sample/items", new { code = "", name = "" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        var p = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", p.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(p.GetProperty("traceId").GetString()));
        Assert.True(p.GetProperty("errors").TryGetProperty("code", out _));
        Assert.Contains("الحقول", p.GetProperty("title").GetString());
        // Field label and message are both in the request language.
        Assert.Contains("الرمز", p.GetProperty("errors").GetProperty("code")[0].GetString());
        var en = await (await f.Client(lang: "en").PostAsJsonAsync("/api/v1/sample/items", new { code = "", name = "" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("'Code' must not be empty.", en.GetProperty("errors").GetProperty("code")[0].GetString());
    }

    [Fact]
    public async Task Idempotency_key_replays_and_rejects_a_different_body()
    {
        var c = f.Client();
        var key = Guid.NewGuid().ToString();
        HttpRequestMessage Req(string code) => new(HttpMethod.Post, "/api/v1/sample/items")
        {
            Content = JsonContent.Create(new { code, name = "Idem" }),
            Headers = { { "Idempotency-Key", key } },
        };
        var first = await c.SendAsync(Req("IDEM-1"));
        var second = await c.SendAsync(Req("IDEM-1"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM sample.item WHERE code = 'IDEM-1'", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Req("IDEM-2"))).StatusCode);
    }

    [Fact]
    public async Task Stale_if_match_is_412_and_missing_is_428()
    {
        var c = f.Client();
        var created = await (await c.PostAsJsonAsync("/api/v1/sample/items", new { code = "ETAG-1", name = "E" })).Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetString();
        var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/sample/items/{id}") { Content = JsonContent.Create(new { name = "E2" }) };
        stale.Headers.IfMatch.ParseAdd("\"v7\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await c.SendAsync(stale)).StatusCode);
        Assert.Equal((HttpStatusCode)428, (await c.PutAsJsonAsync($"/api/v1/sample/items/{id}", new { name = "E2" })).StatusCode);
        var ok = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/sample/items/{id}") { Content = JsonContent.Create(new { name = "E2" }) };
        ok.Headers.IfMatch.ParseAdd("\"v1\"");
        var res = await c.SendAsync(ok);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("\"v2\"", res.Headers.ETag?.Tag);
    }

    [Fact]
    public async Task Lists_use_cursor_pagination_capped_at_200()
    {
        var c = f.Client();
        for (var i = 0; i < 3; i++) await c.PostAsJsonAsync("/api/v1/sample/items", new { code = $"PAGE-{i}", name = "P" });
        var page1 = await c.GetFromJsonAsync<JsonElement>("/api/v1/sample/items?limit=2");
        Assert.Equal(2, page1.GetProperty("items").GetArrayLength());
        var next = page1.GetProperty("nextCursor").GetString();
        Assert.NotNull(next);
        var page2 = await c.GetFromJsonAsync<JsonElement>($"/api/v1/sample/items?limit=2&cursor={next}");
        var ids1 = page1.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString());
        Assert.DoesNotContain(page2.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()), ids1.Contains);
        Assert.True((await c.GetFromJsonAsync<JsonElement>("/api/v1/sample/items?limit=5000")).GetProperty("items").GetArrayLength() <= 200);
    }

    [Fact]
    public async Task Rate_limit_returns_429_with_retry_after()
    {
        // Avoid straddling a minute boundary.
        var s = DateTimeOffset.UtcNow.Second;
        if (s > 40) await Task.Delay(TimeSpan.FromSeconds(61 - s));
        var c = f.Client(user: "rate-" + Guid.NewGuid().ToString("N")[..8], roles: "employee");
        HttpResponseMessage? last = null;
        for (var i = 0; i < 601; i++) last = await c.GetAsync("/api/v1/kernel/flags");
        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.True(last.Headers.RetryAfter is not null);
    }

    [Fact]
    public async Task Permission_denied_is_403_and_traceparent_is_returned()
    {
        var res = await f.Client(user: "u01").GetAsync("/api/v1/kernel/audit/verify");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.True(res.Headers.Contains("traceparent"));
    }

    [Fact]
    public async Task Cache_keys_carry_the_tenant_and_do_not_leak()
    {
        await using (var a = await f.TenantScope(f.Nour))
        {
            var cache = a.ServiceProvider.GetRequiredService<ITenantCache>();
            Assert.Contains(f.Nour.Id.ToString(), cache.KeyFor("k"));
            await cache.SetAsync("secret", "A-only", TimeSpan.FromMinutes(1));
        }
        await using var b = await f.TenantScope(f.TestB);
        Assert.Null(await b.ServiceProvider.GetRequiredService<ITenantCache>().GetAsync("secret"));
    }

    [Fact]
    public async Task Health_and_openapi_are_available_without_tenant()
    {
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health/live")).StatusCode);
        var doc = await c.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        Assert.StartsWith("3.1", doc.GetProperty("openapi").GetString());
        Assert.True(doc.GetProperty("paths").TryGetProperty("/api/v1/sample/items", out _));
    }
}
