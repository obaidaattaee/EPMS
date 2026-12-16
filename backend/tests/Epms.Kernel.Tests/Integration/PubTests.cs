using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M09 integration on the Nour seed: the seeded publications (2,480 people, the external contractor, the scheduled STD-PR-0002), the demo
/// audience arithmetic, publish now (supersede, one event, audit, members), scheduled publish with the dev hook (idempotent) and cancel,
/// the gate (403, not_approved, silent major, review date, Restricted rule, mass confirmation), the unique-published race, dynamic audiences
/// (joiner, mover, leaver, frozen), retire → undo → commit, the Partner Portal, public links and RLS.
/// </summary>
[Collection("epms")]
public sealed class PubTests(EpmsFixture f)
{
    private const string Reem = "u05", Author = "u03", Omar = "u06", Employee = "u01", External = "x07";
    private const string Pub = "/api/v1/pub";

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
        return JsonDocument.Parse(text).RootElement;
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;
    private static string[] Blockers(JsonElement problem) =>
        problem.TryGetProperty("errors", out var e) && e.TryGetProperty("blockers", out var b) ? b.EnumerateArray().Select(x => x.GetString()!).ToArray()
            : throw new Xunit.Sdk.XunitException($"no blockers in {problem}");

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);

    private async Task Expect(long expected, string sql)
    {
        var actual = await Count(sql);
        Assert.True(actual == expected, $"expected {expected}, got {actual}: {sql}");
    }

    private async Task<string?> Scalar(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (await cmd.ExecuteScalarAsync())?.ToString();
    }

    private async Task ExecSuperAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task DispatchAsync()
    {
        var dispatcher = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 3; i++) // outbox → handler jobs → their own events
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<Guid> DocIdAsync(string code) =>
        (await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"))).GetProperty("document").GetProperty("id").GetGuid();

    private async Task<Guid> GroupAsync(string nameEn) =>
        (await Json(await C(Reem).GetAsync($"{Pub}/documents/{await DocIdAsync("PRC-IT-0014")}/publish-draft"))).GetProperty("options").GetProperty("groups")
            .EnumerateArray().First(g => g.GetProperty("nameEn").GetString() == nameEn).GetProperty("id").GetGuid();

    private async Task<Guid> CategoryAsync(string key) =>
        (await C(Author).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog")).GetProperty("categories").EnumerateArray()
            .First(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    /// <summary>
    /// A new document whose first version is Approved with an approval record (the M08 path is covered by WfTests; here the version is walked by the
    /// seeding port), with an owner and a classification. Without <paramref name="reviewDate"/> it has neither a review date nor a frequency.
    /// </summary>
    /// <summary>A one-question knowledge check on the version, so a publication can require it.</summary>
    private async Task ReadyQuizAsync(Guid versionId)
    {
        var r = await C(Author).PutAsJsonAsync($"/api/v1/trn/versions/{versionId}/quiz", new
        {
            settings = new { passMark = 80, attemptsAllowed = 2, randomize = true, drawFromBank = false, drawCount = (int?)null },
            questions = new[]
            {
                new
                {
                    id = (Guid?)null, type = "single", textEn = "May passwords be shared?", textAr = "هل يجوز مشاركة كلمات المرور؟", clauseKey = (string?)null, inBank = true,
                    options = new[]
                    {
                        new { id = (Guid?)null, textEn = "No", textAr = "لا", isCorrect = true },
                        new { id = (Guid?)null, textEn = "Yes", textAr = "نعم", isCorrect = false },
                    },
                },
            },
        });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
    }

    private async Task<(string Code, Guid DocumentId, Guid VersionId)> ApprovedAsync(string title, string classification = "internal", string changeClass = "major",
        bool reviewDate = true)
    {
        var created = await Json(await C(Author).PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new
            {
                titleEn = title, titleAr = "سياسة اختبار النشر", categoryId = await CategoryAsync("sec"), departmentCode = "IT", classification = classification == "restricted" ? "confidential" : classification,
                masterLanguage = "en", custom = new Dictionary<string, string> { ["risk_rating"] = "medium", ["regulatory_reference"] = "NCA ECC 2-1" },
            },
        }));
        var documentId = created.GetProperty("documentId").GetGuid();
        var versionId = created.GetProperty("versionId").GetGuid();
        await using (var scope = await f.TenantScope(f.Nour))
            await scope.ServiceProvider.GetRequiredService<IVersionSeeding>().FreezeAsync(versionId,
                new SeedVersionSpec("1.0", changeClass, "approved", f.Clock.UtcNow), default);
        await ExecSuperAsync($"UPDATE lib.document SET status = 'approved', classification = '{classification}'{(reviewDate ? "" : ", next_review_date = NULL, review_frequency_months = NULL")} WHERE id = '{documentId}'");
        return (created.GetProperty("code").GetString()!, documentId, versionId);
    }

    private static object Everyone => new { mode = "include", attr = "all", values = Array.Empty<string>() };
    private static object Unit(string code, string mode = "include") => new { mode, attr = "org_unit", values = new[] { code }, includeDescendants = true };

    private static object Body(Guid versionId, object[] rules, string when = "now", bool silent = false, bool required = true, int? massConfirm = null,
        DateOnly? date = null, string? time = null, bool dynamic = true, int? dueDays = null, string? frequency = null, int? months = null, object? readProof = null,
        bool quiz = false) => new
    {
        versionId, when, effectiveDate = date, effectiveTime = time, silent,
        audience = new { rules, dynamic },
        attestation = new { required, dueDays, frequency, frequencyMonths = months, readProof, quizRequired = quiz },
        massConfirm,
    };

    // ── Seed and audience ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_seed_has_publications_in_force_the_partner_portal_and_one_scheduled()
    {
        var st = await Json(await C(Reem).GetAsync($"{Pub}/documents/{await DocIdAsync("POL-IT-0012")}/status"));
        Assert.Equal("v3.1", st.GetProperty("current").GetProperty("versionLabel").GetString());
        Assert.True(st.GetProperty("affected").GetInt32() >= 2400);
        Assert.True(st.GetProperty("canRetire").GetBoolean());

        var std = await Json(await C(Reem).GetAsync($"{Pub}/documents/{await DocIdAsync("STD-PR-0002")}/status"));
        Assert.Equal("v1.4", std.GetProperty("scheduled").GetProperty("versionLabel").GetString());

        var portal = await Json(await C(External).GetAsync($"{Pub}/external/documents"));
        Assert.Equal(["POL-IS-0001", "STD-IS-0004"], portal.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("code").GetString()).ToArray());
        // The contractor reads an assigned document; anything else is 404 (never 403).
        Assert.Equal(HttpStatusCode.OK, (await C(External).GetAsync("/api/v1/lib/documents/POL-IS-0001")).StatusCode);
        await Problem(await C(External).GetAsync("/api/v1/lib/documents/POL-IT-0012"), HttpStatusCode.NotFound);
        // Internal people don't use the external library.
        await Problem(await C(Employee).GetAsync($"{Pub}/external/documents"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_demo_audience_is_everyone_minus_interns_plus_IT_contractors()
    {
        var docId = await DocIdAsync("PRC-IT-0014");
        var contractors = await GroupAsync("IT contractors");
        var preview = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/audience/preview", new
        {
            documentId = docId, dynamic = true,
            rules = new object[] { Everyone, new { mode = "exclude", attr = "employment_type", values = new[] { "intern" } }, new { mode = "include", attr = "group", values = new[] { contractors.ToString() } } },
        }));
        // On the pristine seed: 2,480 − 46 + 38 = 2,472 (other tests in the shared fixture may add a person or two).
        var total = preview.GetProperty("total").GetInt32();
        var deltas = preview.GetProperty("perRule").EnumerateArray().Select(x => x.GetProperty("delta").GetInt32()).ToArray();
        Assert.InRange(total, 2472, 2490);
        Assert.Equal(total, deltas.Sum());
        Assert.InRange(deltas[0], 2480, 2498);
        Assert.Equal(-46, deltas[1]);
        Assert.Equal(38, deltas[2]);
        // The department breakdown adds up to the total.
        Assert.Equal(total, preview.GetProperty("byOrgUnit").EnumerateArray().Sum(u => u.GetProperty("count").GetInt32()));
        // Without the publish permission the preview is refused.
        await Problem(await C(Author).PostAsJsonAsync($"{Pub}/audience/preview", new { rules = new[] { Everyone } }), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Restricted_documents_accept_only_people_and_groups()
    {
        var (_, docId, versionId) = await ApprovedAsync("Publishing Restricted Rule Policy", classification: "restricted");
        var p = await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/audience/preview", new { documentId = docId, rules = new[] { Unit("IT") } }), (HttpStatusCode)422);
        Assert.Equal("restricted_requires_explicit", Code(p));
        await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(versionId, [Unit("IT")])), (HttpStatusCode)422);
        var ok = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/audience/preview", new
        {
            documentId = docId, rules = new[] { new { mode = "include", attr = "group", values = new[] { (await GroupAsync("Security Architecture")).ToString() } } },
        }));
        Assert.True(ok.GetProperty("total").GetInt32() > 0);
    }

    // ── Publish ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Publish_now_supersedes_emits_one_event_writes_audit_and_materialises_the_audience()
    {
        var (code, docId, v1) = await ApprovedAsync("Publishing Happy Path Policy");
        await ReadyQuizAsync(v1); // a required quiz must be ready (M11)
        var first = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(v1, [Unit("FIN")], dueDays: 21, frequency: "every_n_months", months: 12,
            readProof: new { scrollToEnd = true, minReadingSeconds = 300, openAttachments = false }, quiz: true)));
        var firstId = first.GetProperty("publicationId").GetGuid();
        Assert.Equal("published", first.GetProperty("status").GetString());
        var fin = first.GetProperty("audienceCount").GetInt32();
        Assert.True(fin > 100);
        Assert.Equal(fin, await Count($"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{firstId}' AND removed_at IS NULL AND reason = 'initial'"));

        // The stored attestation settings come back to M10 exactly.
        var info = await Json(await C(Reem).GetAsync($"{Pub}/publications/{firstId}"));
        var att = info.GetProperty("attestation");
        Assert.Equal(21, att.GetProperty("dueDays").GetInt32());
        Assert.Equal("every_n_months", att.GetProperty("frequency").GetString());
        Assert.Equal(12, att.GetProperty("frequencyMonths").GetInt32());
        Assert.Equal(300, att.GetProperty("readProof").GetProperty("minReadingSeconds").GetInt32());
        Assert.True(att.GetProperty("quizRequired").GetBoolean());
        Assert.Equal("published", await VersionStatusAsync(v1));
        // The document takes the effective date, and its next review date follows from the review frequency (REV-01).
        await Expect(1, $"SELECT count(*) FROM lib.document WHERE id = '{docId}' AND status = 'published' AND effective_date BETWEEN current_date - 1 AND current_date + 1 AND review_frequency_months > 0 AND next_review_date = (effective_date + make_interval(months => review_frequency_months))::date");

        // A second version publishes and supersedes the first in every language.
        var v2 = await NextApprovedVersionAsync(docId, "1.1");
        var second = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(v2, [Unit("FIN")])));
        Assert.Equal(v1, second.GetProperty("supersededVersionId").GetGuid());
        Assert.Equal("superseded", await VersionStatusAsync(v1));
        await Expect(1, $"SELECT count(*) FROM pub.publication WHERE id = '{firstId}' AND status = 'superseded'");
        await Expect(0, $"SELECT count(*) FROM pub.publication_language WHERE publication_id = '{firstId}' AND status = 'published'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.VersionPublished' AND payload->>'versionId' = '{v2}'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.VersionSuperseded' AND payload->>'versionId' = '{v1}'");
        await Expect(2, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'pub.publication.published' AND object_id = '{code}'");
        // Settings are immutable after publish, even for the application role.
        await using var conn = new NpgsqlConnection(f.AppConnectionString);
        await conn.OpenAsync();
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{f.Nour.Id}', false)", conn)) await set.ExecuteNonQueryAsync();
        await using var upd = new NpgsqlCommand($"UPDATE pub.publication SET attestation_due_days = 3 WHERE id = '{second.GetProperty("publicationId").GetGuid()}'", conn);
        await Assert.ThrowsAsync<PostgresException>(() => upd.ExecuteNonQueryAsync());
    }

    private async Task<string> VersionStatusAsync(Guid versionId) =>
        (await C(Omar).GetFromJsonAsync<JsonElement>($"/api/v1/ver/versions/{versionId}")).GetProperty("version").GetProperty("status").GetString()!;

    /// <summary>A further approved version of a document in force (new draft from the published one, walked to Approved).</summary>
    private async Task<Guid> NextApprovedVersionAsync(Guid documentId, string label, string changeClass = "minor")
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        var published = await sp.GetRequiredService<IVersionQueries>().GetPublishedAsync(documentId, default);
        var owner = (await sp.GetRequiredService<Epms.Modules.Lib.Contracts.IDocumentCatalogue>().GetAsync(documentId, default))!.OwnerId;
        var draft = await sp.GetRequiredService<IVersionCommands>().CreateDraftAsync(documentId, owner, published!.Label, published.Id, default);
        await sp.GetRequiredService<IVersionSeeding>().FreezeAsync(draft.Id, new SeedVersionSpec(label, changeClass, "approved", f.Clock.UtcNow), default);
        return draft.Id;
    }

    [Fact]
    public async Task The_gate_refuses_what_is_missing()
    {
        var (_, docId, versionId) = await ApprovedAsync("Publishing Gate Policy", reviewDate: false);
        await Problem(await C(Author).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Everyone])), HttpStatusCode.Forbidden);
        await Problem(await C(Omar).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Everyone])), HttpStatusCode.Forbidden);

        var p = await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(versionId, [Everyone], silent: true)), (HttpStatusCode)422);
        Assert.Contains("review_date_missing", Blockers(p));
        Assert.Contains("silent_major_not_allowed", Blockers(p));
        await ExecSuperAsync($"UPDATE lib.document SET review_frequency_months = 24 WHERE id = '{docId}'");
        Assert.Equal("silent_major_not_allowed", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(versionId, [Everyone], silent: true)), (HttpStatusCode)422)));
        // The document mandates acknowledgment: it cannot be switched off.
        await ExecSuperAsync($"UPDATE lib.document SET attestation_required = true WHERE id = '{docId}'");
        Assert.Contains("attestation_mandatory", Blockers(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(versionId, [Unit("LEG")], required: false)), (HttpStatusCode)422)));
        // Acknowledgment with an empty audience (BR-14).
        Assert.Equal("audience_required", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(versionId, [Unit("IT"), Unit("IT", "exclude")])), (HttpStatusCode)422)));
        // A schedule in the past.
        var past = await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(versionId, [Everyone], when: "scheduled", date: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)))), (HttpStatusCode)422);
        Assert.Contains("effective_date_past", Blockers(past));

        // Over 500 people: the count must be confirmed, and it must be the exact count.
        var noConfirm = await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Everyone])), (HttpStatusCode)422);
        Assert.Equal("mass_confirmation_required", Code(noConfirm));
        Assert.Equal("mass_confirmation_required", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Everyone], massConfirm: 12)), (HttpStatusCode)422)));
        var ok = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Everyone], massConfirm: 2480)));
        Assert.Equal(2480, ok.GetProperty("audienceCount").GetInt32());

        // A version that isn't approved (the in-review POL-IT-0012 v4.0).
        var v4 = (await C(Omar).GetFromJsonAsync<JsonElement>($"/api/v1/ver/documents/{await DocIdAsync("POL-IT-0012")}/versions"))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("version")).First(v => v.GetProperty("status").GetString() == "in_review").GetProperty("id").GetGuid();
        Assert.Contains("not_approved", Blockers(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(v4, [Everyone])), (HttpStatusCode)422)));
    }

    private async Task<Guid> VersionIdAsync(string code, string label) =>
        (await C(Omar).GetFromJsonAsync<JsonElement>($"/api/v1/ver/documents/{await DocIdAsync(code)}/versions")).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("version")).First(v => v.GetProperty("displayLabel").GetString() == label).GetProperty("id").GetGuid();

    [Fact]
    public async Task The_translation_rule_of_the_type_decides_LOC_04()
    {
        // A policy needs every translation current: POL-IT-0012 v4.0 has an outdated Arabic variant.
        var pol = Blockers(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(await VersionIdAsync("POL-IT-0012", "v4.0"), [Everyone])), (HttpStatusCode)422));
        Assert.Contains("translation_not_current:ar", pol);
        // A procedure publishes the master with a banner: PRC-IS-0007's outdated Arabic is not a blocker.
        var prc = Blockers(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/validate", Body(await VersionIdAsync("PRC-IS-0007", "v1.4"), [Everyone])), (HttpStatusCode)422));
        Assert.DoesNotContain(prc, b => b.StartsWith("translation_not_current"));
        // The wizard shows the rule (PRC-IT-0014 v2.0, approved, master only with a banner).
        var draft = await Json(await C(Reem).GetAsync($"{Pub}/documents/{await DocIdAsync("PRC-IT-0014")}/publish-draft"));
        Assert.True(draft.GetProperty("translation").GetProperty("allowed").GetBoolean());
        Assert.Equal("v2.0", draft.GetProperty("version").GetProperty("label").GetString());
    }

    [Fact]
    public async Task A_minor_silent_publish_raises_no_notifications_but_keeps_the_event_and_audit()
    {
        var (code, _, versionId) = await ApprovedAsync("Publishing Silent Minor Policy", changeClass: "minor");
        var r = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")], silent: true)));
        var id = r.GetProperty("publicationId").GetGuid();
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.VersionPublished' AND payload->>'publicationId' = '{id}' AND (payload->>'silent')::boolean");
        await Expect(0, $"SELECT count(*) FROM ntf.notification WHERE event_key = 'document.published' AND object_id = '{code}'");
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'pub.publication.published' AND object_id = '{code}'");
    }

    [Fact]
    public async Task Two_parallel_publishes_of_one_version_leave_exactly_one_publication()
    {
        var (_, docId, versionId) = await ApprovedAsync("Publishing Race Policy");
        var tasks = Enumerable.Range(0, 2).Select(_ => C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")]))).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Single(results, x => x.IsSuccessStatusCode);
        Assert.Single(results, x => x.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422);
        await Expect(1, $"SELECT count(*) FROM pub.publication WHERE document_id = '{docId}' AND status = 'published'");
        await Expect(1, $"SELECT count(*) FROM pub.publication_language WHERE document_id = '{docId}' AND language = 'en' AND status = 'published'");
    }

    // ── Scheduled ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_scheduled_publication_goes_live_once_at_its_time_and_can_be_cancelled_before()
    {
        var (_, docId, versionId) = await ApprovedAsync("Publishing Schedule Policy");
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(8));
        var r = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")], when: "scheduled", date: day, time: "08:00")));
        var id = r.GetProperty("publicationId").GetGuid();
        Assert.Equal("scheduled", r.GetProperty("status").GetString());
        // 08:00 in Riyadh is 05:00 UTC.
        Assert.Equal(new DateTimeOffset(day.ToDateTime(new TimeOnly(5, 0)), TimeSpan.Zero), r.GetProperty("effectiveAt").GetDateTimeOffset());
        Assert.Equal("approved", await VersionStatusAsync(versionId));
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.PublicationScheduled' AND payload->>'publicationId' = '{id}'");

        var go = await Json(await C(Reem).PostAsync($"{Pub}/dev/publications/{id}/go", null));
        Assert.True(go.GetProperty("published").GetBoolean());
        Assert.Equal("published", await VersionStatusAsync(versionId));
        var again = await Json(await C(Reem).PostAsync($"{Pub}/dev/publications/{id}/go", null));
        Assert.False(again.GetProperty("published").GetBoolean());
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.VersionPublished' AND payload->>'publicationId' = '{id}'");

        // Cancel before the time: nothing is published and the version stays approved.
        var v2 = await NextApprovedVersionAsync(docId, "1.1");
        var s2 = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(v2, [Unit("LEG")], when: "scheduled", date: day)));
        (await C(Reem).PostAsync($"{Pub}/publications/{s2.GetProperty("publicationId").GetGuid()}/cancel", null)).EnsureSuccessStatusCode();
        Assert.Equal("approved", await VersionStatusAsync(v2));
        await Expect(1, $"SELECT count(*) FROM pub.publication WHERE id = '{s2.GetProperty("publicationId").GetGuid()}' AND status = 'cancelled'");
    }

    // ── Dynamic audiences ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Joiners_movers_and_leavers_follow_a_dynamic_audience_and_a_frozen_one_does_not_move()
    {
        var (_, _, dynVersion) = await ApprovedAsync("Publishing Dynamic IT Policy");
        var dyn = (await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(dynVersion, [Unit("IT")])))).GetProperty("publicationId").GetGuid();
        var (_, _, finVersion) = await ApprovedAsync("Publishing Dynamic Finance Policy");
        var fin = (await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(finVersion, [Unit("FIN")])))).GetProperty("publicationId").GetGuid();
        var (_, _, frozenVersion) = await ApprovedAsync("Publishing Frozen IT Policy");
        var frozen = (await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(frozenVersion, [Unit("IT")], dynamic: false)))).GetProperty("publicationId").GetGuid();
        await f.DrainJobsAsync(); // large audiences are written by the materialise job
        await DispatchAsync();

        // Joiner: HR provisions a new IT employee.
        var email = $"pub.joiner.{Guid.NewGuid():N}@nour.example";
        Guid joiner;
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var sp = scope.ServiceProvider;
            joiner = await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<IUserProvisioning>().UpsertAsync(new ProvisionedUser(email, "Pub Joiner", null, null,
                "IT", "Information Technology", "تقنية المعلومات", null, "Engineer", null, "employee", "hr"), c).ContinueWith(t => t.Result.UserId, c), default);
        }
        await DispatchAsync();
        await Expect(1, $"SELECT count(*) FROM iam.user WHERE id = '{joiner}' AND status = 'active' AND org_unit_code = 'IT'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Iam.UserProvisioned' AND payload->>'userId' = '{joiner}' AND processed_at IS NOT NULL");
        await Expect(0, $"SELECT count(*) FROM pub.publication WHERE id = '{dyn}' AND (materialising OR status <> 'published')");
        await Expect(1, $"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{dyn}' AND user_id = '{joiner}' AND reason = 'joiner' AND removed_at IS NULL");
        await Expect(0, $"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{frozen}' AND user_id = '{joiner}'");
        Assert.True(await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.AudienceMembershipChanged' AND payload->>'publicationId' = '{dyn}' AND payload->'added' ? '{joiner}'") == 1);

        // Mover: IT → Finance leaves the IT audience and joins the Finance one.
        (await C("u09").PatchAsJsonAsync($"/api/v1/iam/users/{joiner}", new { orgUnitCode = "FIN" })).EnsureSuccessStatusCode();
        await DispatchAsync();
        await Expect(1, $"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{dyn}' AND user_id = '{joiner}' AND removed_reason = 'mover'");
        await Expect(1, $"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{fin}' AND user_id = '{joiner}' AND reason = 'mover' AND removed_at IS NULL");

        // Leaver: deactivated people leave every audience, and are no longer counted by the preview.
        var finBefore = (await Json(await C(Reem).PostAsJsonAsync($"{Pub}/audience/preview", new { rules = new[] { Unit("FIN") } }))).GetProperty("total").GetInt32();
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<IUserProvisioning>().DeactivateAsync(joiner, "left", c), default);
        }
        await DispatchAsync();
        await Expect(1, $"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{fin}' AND user_id = '{joiner}' AND removed_reason = 'leaver'");
        await Expect(0, $"SELECT count(*) FROM pub.audience_member WHERE user_id = '{joiner}' AND removed_at IS NULL");
        Assert.Equal(finBefore - 1, (await Json(await C(Reem).PostAsJsonAsync($"{Pub}/audience/preview", new { rules = new[] { Unit("FIN") } }))).GetProperty("total").GetInt32());
    }

    // ── Retire ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Retire_is_pending_for_ten_minutes_undo_keeps_it_and_the_commit_retires()
    {
        var (code, docId, versionId) = await ApprovedAsync("Publishing Retire Policy");
        await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")])));
        var affected = (int)await Count($"SELECT count(*) FROM pub.audience_member m JOIN pub.publication p ON p.id = m.publication_id WHERE p.document_id = '{docId}' AND p.status = 'published' AND m.removed_at IS NULL");

        Assert.Equal("reason_missing", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{docId}/retire", new { reason = " " }), (HttpStatusCode)422)));
        await Problem(await C(Author).PostAsJsonAsync($"{Pub}/documents/{docId}/retire", new { reason = "Replaced" }), HttpStatusCode.Forbidden);
        // Over 500 people the API itself wants the exact count back (SDC-20), not only the modal.
        var aup = await DocIdAsync("POL-IT-0012");
        Assert.Equal("mass_confirmation_required", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{aup}/retire", new { reason = "Replaced" }), (HttpStatusCode)422)));
        Assert.Equal("mass_confirmation_required", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{aup}/retire", new { reason = "Replaced", massConfirm = 10 }), (HttpStatusCode)422)));
        await Expect(0, $"SELECT count(*) FROM pub.retirement WHERE document_id = '{aup}'");

        var r = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{docId}/retire", new { reason = "Replaced by POL-IT-0015" }));
        Assert.Equal(affected, r.GetProperty("affectedPeople").GetInt32());
        var retirementId = r.GetProperty("retirementId").GetGuid();
        Assert.Equal("pending", (await Json(await C(Reem).GetAsync($"{Pub}/documents/{docId}/status"))).GetProperty("retirement").GetProperty("state").GetString());
        Assert.Equal("retirement_in_progress", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{docId}/retire", new { reason = "Again" }), HttpStatusCode.Conflict)));

        // Undo at minute 7: still published, the undo event, nothing cancelled.
        f.Clock.Offset = TimeSpan.FromMinutes(7);
        try { (await C(Reem).PostAsync($"{Pub}/retirements/{retirementId}/undo", null)).EnsureSuccessStatusCode(); }
        finally { f.Clock.Offset = TimeSpan.Zero; }
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.RetireUndone' AND payload->>'retirementId' = '{retirementId}'");
        Assert.Equal("published", await VersionStatusAsync(versionId));

        // Retire again and let the window close: the commit retires the document, emits the event, and undo is refused.
        var again = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{docId}/retire", new { reason = "Replaced by POL-IT-0015" }));
        var id2 = again.GetProperty("retirementId").GetGuid();
        (await C(Reem).PostAsync($"{Pub}/dev/retirements/{id2}/expire", null)).EnsureSuccessStatusCode();
        Assert.Equal("retired", await VersionStatusAsync(versionId));
        await Expect(1, $"SELECT count(*) FROM lib.document WHERE id = '{docId}' AND status = 'retired'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.DocumentRetired' AND payload->>'retirementId' = '{id2}'");
        await Expect(0, $"SELECT count(*) FROM pub.audience_member m JOIN pub.publication p ON p.id = m.publication_id WHERE p.document_id = '{docId}' AND m.removed_at IS NULL");
        Assert.Equal("undo_window_closed", Code(await Problem(await C(Reem).PostAsync($"{Pub}/retirements/{id2}/undo", null), HttpStatusCode.Conflict)));
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'pub.document.retired' AND object_id = '{code}'");
        // Still searchable for reference.
        Assert.Equal(HttpStatusCode.OK, (await C(Employee).GetAsync($"/api/v1/lib/documents/{code}")).StatusCode);
    }

    [Fact]
    public async Task A_scheduled_retirement_can_be_cancelled_after_the_undo_window()
    {
        // QA gap: once the 10-minute undo window has passed, a retirement waiting for its effective day can still be cancelled
        // (pub.publish_retire, reason required, audited); the effective-day commit then leaves the document in force.
        var (code, docId, versionId) = await ApprovedAsync("Publishing Cancel Retire Policy");
        await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")])));
        var effective = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        var r = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{docId}/retire", new { reason = "Superseded next month", effectiveOn = effective }));
        var id = r.GetProperty("retirementId").GetGuid();
        // While the undo window is open, cancel points to undo.
        Assert.Equal("retirement_undo_instead", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/retirements/{id}/cancel", new { reason = "Changed plan" }), HttpStatusCode.Conflict)));
        (await C(Reem).PostAsync($"{Pub}/dev/retirements/{id}/expire", null)).EnsureSuccessStatusCode();
        var status = await Json(await C(Reem).GetAsync($"{Pub}/documents/{docId}/status"));
        Assert.Equal("scheduled", status.GetProperty("retirement").GetProperty("state").GetString());
        Assert.True(status.GetProperty("canCancelRetirement").GetBoolean());
        Assert.Equal("undo_window_closed", Code(await Problem(await C(Reem).PostAsync($"{Pub}/retirements/{id}/undo", null), HttpStatusCode.Conflict)));

        await Problem(await C(Author).PostAsJsonAsync($"{Pub}/retirements/{id}/cancel", new { reason = "Changed plan" }), HttpStatusCode.Forbidden);
        Assert.Equal("reason_missing", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/retirements/{id}/cancel", new { reason = " " }), (HttpStatusCode)422)));
        Assert.Equal(HttpStatusCode.NoContent, (await C(Reem).PostAsJsonAsync($"{Pub}/retirements/{id}/cancel", new { reason = "Changed plan" })).StatusCode);
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Pub.RetireUndone' AND payload->>'retirementId' = '{id}'");
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'pub.retirement.cancelled' AND object_id = '{code}' AND after->>'reason' = 'Changed plan'");
        Assert.Equal("retirement_not_scheduled", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/retirements/{id}/cancel", new { reason = "Again" }), HttpStatusCode.Conflict)));

        // The effective-day commit finds it cancelled: the document stays published and can be retired again.
        f.Clock.Offset = TimeSpan.FromDays(31);
        try { (await C(Reem).PostAsync($"{Pub}/dev/retirements/{id}/expire", null)).EnsureSuccessStatusCode(); } finally { f.Clock.Offset = TimeSpan.Zero; }
        Assert.Equal("published", await VersionStatusAsync(versionId));
        var after = await Json(await C(Reem).GetAsync($"{Pub}/documents/{docId}/status"));
        Assert.True(after.GetProperty("canRetire").GetBoolean());
        Assert.False(after.GetProperty("canCancelRetirement").GetBoolean());
    }

    [Fact]
    public async Task Moving_a_unit_under_a_targeted_unit_moves_its_people_into_dynamic_audiences()
    {
        // G-M09-5: Adm.OrgUnitChanged ("moved") re-evaluates the people of the moved subtree; moving it back takes them out again.
        var (_, docId, versionId) = await ApprovedAsync("Publishing Unit Move Policy");
        var pub = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")])));
        var pid = pub.GetProperty("publicationId").GetGuid();
        var rsk = Guid.Parse((await Scalar($"SELECT id::text FROM adm.org_unit WHERE tenant_id = '{f.Nour.Id}' AND code = 'RSK'"))!);
        var people = (int)await Count($"SELECT count(*) FROM iam.\"user\" WHERE tenant_id = '{f.Nour.Id}' AND org_unit_code = 'RSK' AND status = 'active'");
        Assert.True(people > 0);
        async Task Changed()
        {
            await using var scope = await f.TenantScope(f.Nour);
            var h = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<Epms.Modules.Pub.Application.OrgUnitMovedHandler>(scope.ServiceProvider);
            await h.HandleAsync(new Epms.Modules.Adm.Contracts.OrgUnitChanged(rsk, "RSK", "moved"), default);
        }
        var leg = (await Scalar($"SELECT id::text FROM adm.org_unit WHERE tenant_id = '{f.Nour.Id}' AND code = 'LEG'"))!;
        await ExecSuperAsync($"UPDATE adm.org_unit SET parent_id = '{leg}' WHERE id = '{rsk}'");
        try
        {
            await Changed();
            var joined = await Count($"SELECT count(*) FROM pub.audience_member m JOIN iam.\"user\" u ON u.id = m.user_id WHERE m.publication_id = '{pid}' AND m.removed_at IS NULL AND u.org_unit_code = 'RSK' AND m.reason = 'mover'");
            Assert.InRange(joined, 1, people);
        }
        finally
        {
            await ExecSuperAsync($"UPDATE adm.org_unit SET parent_id = NULL WHERE id = '{rsk}'");
            await Changed();
        }
        await Expect(0, $"SELECT count(*) FROM pub.audience_member m JOIN iam.\"user\" u ON u.id = m.user_id WHERE m.publication_id = '{pid}' AND m.removed_at IS NULL AND u.org_unit_code = 'RSK'");
    }

    // ── Public link ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Public_links_need_the_flag_a_public_document_and_never_expose_internal_ones()
    {
        var internalDoc = await DocIdAsync("POL-IT-0012");
        Assert.Equal("feature_disabled", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{internalDoc}/public-link", new { slug = "aup" }), HttpStatusCode.NotFound)));
        await ExecSuperAsync($"INSERT INTO kernel.feature_flag (tenant_id, key, enabled, source) VALUES ('{f.Nour.Id}', 'pub.public', true, 'override') ON CONFLICT (tenant_id, key) DO UPDATE SET enabled = true");
        try
        {
            Assert.Equal("classification_not_public", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{internalDoc}/public-link", new { slug = "aup" }), (HttpStatusCode)422)));
            var (_, docId, versionId) = await ApprovedAsync("Publishing Public Notice Policy", classification: "public");
            await Json(await C(Reem).PostAsJsonAsync($"{Pub}/publications", Body(versionId, [Unit("LEG")])));
            var link = await Json(await C(Reem).PostAsJsonAsync($"{Pub}/documents/{docId}/public-link", new { slug = "public-notice" }));
            Assert.Equal("/public/nour/docs/public-notice", link.GetProperty("url").GetString());
            var anon = f.Client(user: null);
            var page = await Json(await anon.GetAsync("/api/v1/public/nour/docs/public-notice"));
            Assert.Equal("Publishing Public Notice Policy", page.GetProperty("titleEn").GetString());
            await Problem(await anon.GetAsync("/api/v1/public/nour/docs/acceptable-use"), HttpStatusCode.NotFound);
        }
        finally { await ExecSuperAsync($"UPDATE kernel.feature_flag SET enabled = false WHERE tenant_id = '{f.Nour.Id}' AND key = 'pub.public'"); }
        await Problem(await f.Client(user: null).GetAsync("/api/v1/public/nour/docs/public-notice"), HttpStatusCode.NotFound);
    }

    // ── RLS ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Publication_rows_are_tenant_isolated()
    {
        Assert.True(await Count("SELECT count(*) FROM pub.publication") >= 4);
        foreach (var table in new[] { "audience_rule", "publication", "publication_language", "audience_member", "retirement", "public_link" })
            Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM pub.{table}", f.TestB.Id, f.AppConnectionString));
        await Problem(await f.Client("test-b", Reem).GetAsync($"{Pub}/publications/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
    }
}
