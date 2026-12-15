using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Kernel.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M12 integration on the Nour seed: the My Tasks feed (merge, sort, tabs, partial on a slow or failing source, per-user isolation), the hero,
/// the ITaskSource contract kit run on every module's source, Ask the owner (visibility 404, answer 403, delegate, promote to the FAQ without the
/// asker), the 30-minute read audit throttle, the library scope for assigned and external people, acknowledgment states, and RLS on prt.
/// </summary>
[Collection("epms")]
public sealed class PrtTests(EpmsFixture f)
{
    private const string Sara = "u01", Khalid = "u02", Noura = "u03", Faisal = "u04", Reem = "u05", External = "x07";
    private const string Prt = "/api/v1/prt";

    private HttpClient C(string user) => f.Client(user: user);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage r, HttpStatusCode status)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);

    /// <summary>The feed is cached for 60 s (G-M12-4): tests that watch the sources being called start from a fresh generation.</summary>
    private async Task FreshFeedsAsync()
    {
        await using var scope = await f.TenantScope(f.Nour);
        await Epms.Modules.Prt.Application.CachedTaskFeed.InvalidateTenantAsync(scope.ServiceProvider.GetRequiredService<Epms.Kernel.Api.ITenantCache>(), default);
    }

    private async Task<Guid> UserIdAsync(string user) => (await C(user).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();

    private async Task<Guid> DocIdAsync(string code) =>
        (await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"))).GetProperty("document").GetProperty("id").GetGuid();

    /// <summary>Notifications are delivered from the outbox after commit.</summary>
    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private static List<JsonElement> Items(JsonElement e) => [.. e.GetProperty("items").EnumerateArray()];

    // ── My Tasks feed ──

    [Fact]
    public async Task Feed_merges_sources_sorts_overdue_first_and_counts_tabs()
    {
        var sara = await Json(await C(Sara).GetAsync($"{Prt}/tasks"));
        var items = Items(sara);
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.Equal("attest", i.GetProperty("type").GetString()));
        // Overdue rows come first, then by due date.
        var statuses = items.Select(i => i.GetProperty("status").GetString()).ToList();
        var firstNotOverdue = statuses.FindIndex(s => s != "overdue");
        Assert.True(firstNotOverdue < 0 || statuses.Skip(firstNotOverdue).All(s => s != "overdue"));
        var dues = items.Where(i => i.GetProperty("status").GetString() != "overdue").Select(i => i.GetProperty("due").GetDateTimeOffset()).ToList();
        Assert.Equal(dues.Order(), dues);
        // Tabs: All plus only the types present.
        var tabs = sara.GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("type").GetString()).ToList();
        Assert.Equal(["all", "attest"], tabs);
        Assert.Equal(items.Count, sara.GetProperty("tabs")[0].GetProperty("count").GetInt32());
        Assert.Empty(sara.GetProperty("partial").EnumerateArray());

        // Faisal (approver and employee): approvals and acknowledgments in one list; the type filter narrows it.
        var faisal = await Json(await C(Faisal).GetAsync($"{Prt}/tasks"));
        var types = Items(faisal).Select(i => i.GetProperty("type").GetString()).ToHashSet();
        Assert.Contains("approve", types);
        Assert.Contains("attest", types);
        var approvals = Items(await Json(await C(Faisal).GetAsync($"{Prt}/tasks?type=approve")));
        Assert.NotEmpty(approvals);
        Assert.All(approvals, i => Assert.StartsWith("/approvals/WT-", i.GetProperty("href").GetString()));
        Assert.Equal(Items(faisal).Count, (await Json(await C(Faisal).GetAsync($"{Prt}/tasks/count"))).GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task A_slow_or_failing_source_gives_a_partial_feed_not_an_error()
    {
        await FreshFeedsAsync();
        try
        {
            ProbeTaskSource.Mode = ProbeTaskSource.Modes.Slow;
            var started = DateTime.UtcNow;
            var r = await Json(await C(Sara).GetAsync($"{Prt}/tasks"));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1.5), "the page waited for the stuck source");
            Assert.Equal(["review"], r.GetProperty("partial").EnumerateArray().Select(p => p.GetString()).ToArray());
            Assert.NotEmpty(Items(r));

            ProbeTaskSource.Mode = ProbeTaskSource.Modes.Throws;
            var failed = await Json(await C(Sara).GetAsync($"{Prt}/home"));
            Assert.Equal(["review"], failed.GetProperty("partial").EnumerateArray().Select(p => p.GetString()).ToArray());
            Assert.True(failed.GetProperty("attention").GetInt32() > 0);
        }
        finally { ProbeTaskSource.Mode = ProbeTaskSource.Modes.Off; }
    }

    [Fact]
    public async Task Sources_get_the_caller_only_and_never_show_another_users_tasks()
    {
        var sara = await UserIdAsync(Sara);
        await FreshFeedsAsync();
        await Json(await C(Sara).GetAsync($"{Prt}/tasks"));
        Assert.Equal(sara, ProbeTaskSource.LastUser);

        var saraKeys = Items(await Json(await C(Sara).GetAsync($"{Prt}/tasks"))).Select(i => i.GetProperty("key").GetString()).ToHashSet();
        var khalidKeys = Items(await Json(await C(Khalid).GetAsync($"{Prt}/tasks"))).Select(i => i.GetProperty("key").GetString()).ToHashSet();
        Assert.Empty(saraKeys.Intersect(khalidKeys));
        // Each attest row is one of the caller's own open attestations.
        var own = await Count($"SELECT count(*) FROM att.attestation WHERE user_id = '{sara}' AND status IN ('assigned','in_progress','overdue')");
        Assert.True(saraKeys.Count(k => k!.StartsWith("attest:", StringComparison.Ordinal)) <= own);
        // Sara can't publish: no publish rows, even though approved versions exist.
        Assert.DoesNotContain(saraKeys, k => k!.StartsWith("publish:", StringComparison.Ordinal));
        var reem = Items(await Json(await C(Reem).GetAsync($"{Prt}/tasks?type=publish")));
        Assert.NotEmpty(reem);
    }

    [Fact]
    public async Task The_feed_is_cached_and_any_change_in_the_tenant_refreshes_it()
    {
        await FreshFeedsAsync();
        var first = await Json(await C(Sara).GetAsync($"{Prt}/tasks"));
        ProbeTaskSource.LastUser = null;
        var count = await Json(await C(Sara).GetAsync($"{Prt}/tasks/count")); // badge refresh: from the cache, no fan-out
        Assert.Null(ProbeTaskSource.LastUser);
        Assert.Equal(Items(first).Count, count.GetProperty("count").GetInt32());

        // A successful change (here: marking notifications read) invalidates every cached feed of the tenant.
        Assert.True((await C(Sara).PostAsync("/api/v1/ntf/inbox/read-all", null)).IsSuccessStatusCode);
        await Json(await C(Sara).GetAsync($"{Prt}/tasks"));
        Assert.Equal(await UserIdAsync(Sara), ProbeTaskSource.LastUser);
    }

    [Fact]
    public async Task Hero_shows_the_ring_stats_by_permission_and_the_calendar()
    {
        await FreshFeedsAsync(); // other tests change tasks by SQL, which no API change invalidates
        var sara = await Json(await C(Sara).GetAsync($"{Prt}/home"));
        var ring = sara.GetProperty("ring");
        var (done, total) = (ring.GetProperty("done").GetInt32(), ring.GetProperty("total").GetInt32());
        Assert.True(total > 0);
        Assert.Equal((int)Math.Round(100m * done / total, MidpointRounding.AwayFromZero), ring.GetProperty("pct").GetInt32());
        Assert.Equal("Sara", sara.GetProperty("nameEn").GetString());
        Assert.Contains(sara.GetProperty("greeting").GetString(), new[] { "morning", "afternoon", "evening" });
        Assert.Equal("both", sara.GetProperty("calendar").GetString());
        var keys = sara.GetProperty("stats").EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList();
        Assert.Equal("attest", keys[0]);
        Assert.DoesNotContain("publish", keys);
        Assert.DoesNotContain("team", keys);
        Assert.True(keys.Count <= 4);

        // Policy administration sees "Ready to publish" right after acknowledgments.
        var reem = (await Json(await C(Reem).GetAsync($"{Prt}/home"))).GetProperty("stats").EnumerateArray().Select(s => s.GetProperty("key").GetString()).ToList();
        Assert.Equal(["attest", "publish"], reem.Take(2));
    }

    // ── ITaskSource contract kit (M12 §12): every module's source must pass it ──

    [Fact]
    public async Task Every_task_source_passes_the_contract_kit()
    {
        var users = new[] { Sara, Faisal, Reem, Noura };
        await using var scope = await f.TenantScope(f.Nour);
        var sources = scope.ServiceProvider.GetServices<ITaskSource>().ToList();
        Assert.Contains(sources, s => s.Type == TaskTypes.Attest);
        Assert.Contains(sources, s => s.Type == TaskTypes.Approve);
        Assert.Contains(sources, s => s.Type == TaskTypes.Publish);
        foreach (var user in users)
        {
            var id = await UserIdAsync(user);
            var me = await C(user).GetFromJsonAsync<JsonElement>("/api/v1/me");
            var perms = me.GetProperty("permissions").EnumerateObject()
                .ToDictionary(p => p.Name, p => (IReadOnlySet<string>)p.Value.EnumerateArray().Select(x => x.GetString()!).ToHashSet());
            var request = new TaskRequest(id, perms, "en", f.Clock.UtcNow);
            foreach (var source in sources.Where(s => s is not ProbeTaskSource))
                await TaskSourceContract.AssertAsync(f, source, request);
        }
    }

    // ── Ask the owner ──

    [Fact]
    public async Task Ask_answer_and_promote_follow_the_visibility_and_permission_rules()
    {
        var doc = await DocIdAsync("POL-IT-0012");
        var asked = await Json(await C(Sara).PostAsJsonAsync($"{Prt}/documents/{doc}/questions", new { clauseKey = "c3-3", body = "Does clause 3.3 cover encrypted USB drives?" }));
        var id = asked.GetProperty("id").GetGuid();
        Assert.Equal("open", asked.GetProperty("status").GetString());
        Assert.Equal("3.3", asked.GetProperty("clauseNumber").GetString());
        Assert.Equal("en", asked.GetProperty("language").GetString());
        Assert.False(asked.GetProperty("canAnswer").GetBoolean());

        // Validation, and an unknown clause.
        var bad = await Problem(await C(Sara).PostAsJsonAsync($"{Prt}/documents/{doc}/questions", new { clauseKey = "nope", body = "hi" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("question_invalid", bad.GetProperty("code").GetString());
        // Arabic text is stored as Arabic whatever the reading language.
        var ar = await Json(await C(Sara).PostAsJsonAsync($"{Prt}/documents/{doc}/questions", new { body = "هل يشمل البند وحدات التخزين المشفرة؟", language = "en" }));
        Assert.Equal("ar", ar.GetProperty("language").GetString());

        // Another employee can't see it (404); the asker can't answer (403).
        await Problem(await C(Khalid).GetAsync($"{Prt}/questions/{id}"), HttpStatusCode.NotFound);
        await Problem(await C(Khalid).PostAsJsonAsync($"{Prt}/questions/{id}/answer", new { body = "x" }), HttpStatusCode.NotFound);
        await Problem(await C(Sara).PostAsJsonAsync($"{Prt}/questions/{id}/answer", new { body = "self" }), HttpStatusCode.Forbidden);
        Assert.DoesNotContain(Items(await Json(await C(Khalid).GetAsync($"{Prt}/questions?role=owner"))), q => q.GetProperty("id").GetGuid() == id);

        // The owner sees it in the inbox and was notified.
        var inbox = Items(await Json(await C(Noura).GetAsync($"{Prt}/questions?role=owner&status=open")));
        Assert.Contains(inbox, q => q.GetProperty("id").GetGuid() == id && q.GetProperty("canAnswer").GetBoolean());
        await DispatchAsync();
        var noura = await UserIdAsync(Noura);
        Assert.True(await Count($"SELECT count(*) FROM ntf.notification WHERE event_key = 'question.asked' AND user_id = '{noura}'") >= 1);

        // Promote before answering is refused; answer; a second answer is refused.
        await Problem(await C(Noura).PostAsJsonAsync($"{Prt}/questions/{id}/promote", new { qEn = "Q", aEn = "A", qAr = "س", aAr = "ج" }), HttpStatusCode.Conflict);
        var answered = await Json(await C(Noura).PostAsJsonAsync($"{Prt}/questions/{id}/answer", new { body = "Yes, IT-issued encrypted drives only." }));
        Assert.Equal("answered", answered.GetProperty("status").GetString());
        Assert.True(answered.GetProperty("canPromote").GetBoolean());
        await Problem(await C(Noura).PostAsJsonAsync($"{Prt}/questions/{id}/answer", new { body = "again" }), HttpStatusCode.Conflict);
        await DispatchAsync();
        var sara = await UserIdAsync(Sara);
        Assert.True(await Count($"SELECT count(*) FROM ntf.notification WHERE event_key = 'question.answered' AND user_id = '{sara}'") >= 1);
        var mine = Items(await Json(await C(Sara).GetAsync($"{Prt}/questions")));
        Assert.Contains(mine, q => q.GetProperty("id").GetGuid() == id && q.GetProperty("answer").GetString() == "Yes, IT-issued encrypted drives only.");

        // The document has Arabic: the FAQ needs both languages.
        var missing = await Problem(await C(Noura).PostAsJsonAsync($"{Prt}/questions/{id}/promote", new { qEn = "Q?", aEn = "A." }), HttpStatusCode.UnprocessableEntity);
        Assert.True(missing.GetProperty("errors").TryGetProperty("qAr", out _));
        var promoted = await Json(await C(Noura).PostAsJsonAsync($"{Prt}/questions/{id}/promote",
            new { qEn = "Do encrypted USB drives count?", aEn = "Only IT-issued ones.", qAr = "هل تُستثنى الوحدات المشفرة؟", aAr = "فقط التي تصدرها التقنية." }));
        Assert.True(promoted.GetProperty("promoted").GetBoolean());
        await Problem(await C(Noura).PostAsJsonAsync($"{Prt}/questions/{id}/promote", new { qEn = "Q", aEn = "A", qAr = "س", aAr = "ج" }), HttpStatusCode.Conflict);
        // The FAQ entry never names the asker; its source points back to the question.
        Assert.Equal(1, await Count($"SELECT count(*) FROM trn.learning_aid WHERE source = 'promoted_question' AND source_ref = '{id}' AND q_en = 'Do encrypted USB drives count?'"));
        var saraName = "Sara";
        Assert.Equal(0, await Count($"SELECT count(*) FROM trn.learning_aid WHERE source_ref = '{id}' AND (q_en ILIKE '%{saraName}%' OR text_en ILIKE '%{saraName}%')"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'prt.question.promoted' AND object_id = '{id}'"));
    }

    [Fact]
    public async Task A_delegate_of_the_owner_and_policy_administration_may_answer()
    {
        var doc = await DocIdAsync("POL-IT-0012");
        var id = (await Json(await C(Sara).PostAsJsonAsync($"{Prt}/documents/{doc}/questions", new { body = "Who approves extra software licences?" }))).GetProperty("id").GetGuid();
        // Khalid isn't involved: 404. With a delegation from Noura covering today, he can answer.
        await Problem(await C(Khalid).GetAsync($"{Prt}/questions/{id}"), HttpStatusCode.NotFound);
        var (noura, khalid) = (await UserIdAsync(Noura), await UserIdAsync(Khalid));
        var today = DateOnly.FromDateTime(f.Clock.UtcNow.UtcDateTime);
        var delegation = Guid.CreateVersion7();
        await ExecSuperAsync($"INSERT INTO wf.delegation (id, tenant_id, from_user, to_user, starts_on, ends_on, created_by, created_at) VALUES ('{delegation}', '{f.Nour.Id}', '{noura}', '{khalid}', '{today.AddDays(-1):yyyy-MM-dd}', '{today.AddDays(1):yyyy-MM-dd}', '{noura}', now())");
        try
        {
            Assert.True((await Json(await C(Khalid).GetAsync($"{Prt}/questions/{id}"))).GetProperty("canAnswer").GetBoolean());
            Assert.Contains(Items(await Json(await C(Khalid).GetAsync($"{Prt}/questions?role=owner"))), q => q.GetProperty("id").GetGuid() == id);
            var answered = await Json(await C(Khalid).PostAsJsonAsync($"{Prt}/questions/{id}/answer", new { body = "The IT steering committee." }));
            Assert.Equal("answered", answered.GetProperty("status").GetString());
            // A delegate answers but doesn't promote; policy administration may.
            Assert.False(answered.GetProperty("canPromote").GetBoolean());
            await Problem(await C(Khalid).PostAsJsonAsync($"{Prt}/questions/{id}/promote", new { qEn = "Q?", aEn = "A.", qAr = "س؟", aAr = "ج." }), HttpStatusCode.Forbidden);
            Assert.True((await Json(await C(Reem).GetAsync($"{Prt}/questions/{id}"))).GetProperty("canPromote").GetBoolean());
        }
        finally { await ExecSuperAsync($"DELETE FROM wf.delegation WHERE id = '{delegation}'"); }
    }

    // ── Read audit, library scope, acknowledgment states ──

    [Fact]
    public async Task Confidential_reads_are_audited_once_per_30_minutes()
    {
        const string code = "PRC-IS-0007";
        var me = await UserIdAsync(Reem);
        var sql = $"SELECT count(*) FROM kernel.audit_event WHERE action = 'doc.read' AND object_id = '{code}' AND actor_id = '{me}'";
        var start = f.Clock.Offset;
        try
        {
            // Start clear of any earlier read in this run.
            f.Clock.Offset = start + TimeSpan.FromHours(1);
            var before = await Count(sql);
            await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"));
            Assert.Equal(before + 1, await Count(sql));
            // A second read 10 minutes later: no new event.
            f.Clock.Offset += TimeSpan.FromMinutes(10);
            await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"));
            Assert.Equal(before + 1, await Count(sql));
            // 30 minutes after the last read: a new event.
            f.Clock.Offset += TimeSpan.FromMinutes(30);
            await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"));
            Assert.Equal(before + 2, await Count(sql));
            // Internal documents are never read-audited.
            var internalBefore = await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'doc.read' AND object_id = 'POL-IT-0012'");
            await Json(await C(Reem).GetAsync("/api/v1/lib/documents/POL-IT-0012"));
            Assert.Equal(internalBefore, await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'doc.read' AND object_id = 'POL-IT-0012'"));
        }
        finally { f.Clock.Offset = start; }
    }

    [Fact]
    public async Task Applicable_to_me_includes_assigned_documents_and_external_people_only_get_theirs()
    {
        async Task<HashSet<string>> Codes(string user, string scope) =>
            Items(await Json(await C(user).GetAsync($"/api/v1/lib/documents?view=library&scope={scope}&limit=200"))).Select(d => d.GetProperty("code").GetString()!).ToHashSet();
        var mine = await Codes(Sara, "mine");
        var all = await Codes(Sara, "all");
        Assert.True(mine.Count < all.Count);
        Assert.Subset(all, mine);
        // Every document Sara has an attestation for counts as applicable, even outside its audience rules.
        var states = Items(await Json(await C(Sara).GetAsync($"{Prt}/me/acknowledgment-states")));
        Assert.NotEmpty(states);
        var withAttestation = await Count($"SELECT count(DISTINCT a.document_id) FROM att.attestation a JOIN lib.document d ON d.id = a.document_id WHERE a.user_id = '{await UserIdAsync(Sara)}' AND a.status <> 'cancelled' AND d.status IN ('published','under_revision')");
        Assert.True(mine.Count >= withAttestation);
        Assert.Contains(states, s => s.GetProperty("state").GetString() == "overdue");
        Assert.Contains(states, s => s.GetProperty("state").GetString() == "done");

        // External people: "all" is ignored.
        Assert.Equal(await Codes(External, "mine"), await Codes(External, "all"));
    }

    [Fact]
    public async Task Owner_questions_are_tenant_isolated_by_rls()
    {
        Assert.True(await Count("SELECT count(*) FROM prt.owner_question") >= 2);
        await using var conn = new NpgsqlConnection(f.AppConnectionString);
        await conn.OpenAsync();
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{Guid.NewGuid()}', false)", conn)) await set.ExecuteNonQueryAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM prt.owner_question", conn);
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
        // Questions are kept: the app role can't delete them.
        await using var del = new NpgsqlCommand("DELETE FROM prt.owner_question", conn);
        await Assert.ThrowsAsync<PostgresException>(() => del.ExecuteNonQueryAsync());
    }

    private async Task ExecSuperAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// The ITaskSource contract (M12 §12) every module's source must pass (M08/M09/M10 now; M13/M14/M16 add theirs to the same test):
/// its type is a known tab; rows carry its type, a unique key "type:…", an app route, a known status and a call to action; a stranger with no
/// permissions gets nothing; and an already-cancelled call throws at once instead of holding the page (sources check the token first).
/// </summary>
internal static class TaskSourceContract
{
    private static readonly HashSet<string> Statuses = [TaskStatuses.Open, TaskStatuses.DueSoon, TaskStatuses.Overdue, TaskStatuses.Paused];

    public static async Task AssertAsync(EpmsFixture f, ITaskSource source, TaskRequest request)
    {
        Assert.Contains(source.Type, TaskTypes.Order);
        IReadOnlyList<TaskItem> items;
        await using (var scope = await f.TenantScope(f.Nour)) items = await Resolve(scope, source).GetTasksAsync(request, default);
        Assert.Equal(items.Count, items.Select(i => i.Key).Distinct().Count());
        foreach (var i in items)
        {
            Assert.Equal(source.Type, i.Type);
            Assert.StartsWith($"{source.Type}:", i.Key, StringComparison.Ordinal);
            Assert.StartsWith("/", i.Href, StringComparison.Ordinal);
            Assert.Contains(i.Status, Statuses);
            Assert.False(string.IsNullOrWhiteSpace(i.Cta));
            Assert.False(string.IsNullOrWhiteSpace(i.TitleEn));
        }

        var stranger = new TaskRequest(Guid.NewGuid(), new Dictionary<string, IReadOnlySet<string>>(), "en", request.Now);
        await using (var scope = await f.TenantScope(f.Nour)) Assert.Empty(await Resolve(scope, source).GetTasksAsync(stranger, default));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await using (var scope = await f.TenantScope(f.Nour))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Resolve(scope, source).GetTasksAsync(request, cancelled.Token));
    }

    /// <summary>The same source type from a fresh tenant scope (sources are scoped; each call gets its own connection).</summary>
    private static ITaskSource Resolve(AsyncServiceScope scope, ITaskSource like) => scope.ServiceProvider.GetServices<ITaskSource>().First(s => s.GetType() == like.GetType());
}
