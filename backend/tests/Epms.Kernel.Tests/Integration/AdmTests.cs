using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Adm.Application;
using Epms.Modules.Adm.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M02 integration: ID allocation under load, config history atomicity and rollback, ETags, permission splits, in-use guards
/// and the org importers. Writes go to tenant "test-b" so the nour demo data stays as seeded.
/// </summary>
[Collection("epms")]
public sealed class AdmTests(EpmsFixture f)
{
    private const string Admin = "u09", PolicyAdmin = "u05";

    private HttpClient TestB(string user, string? lang = null) => f.Client(tenant: "test-b", user: user, lang: lang);

    private static HttpRequestMessage Req(HttpMethod m, string url, object? body = null, string? ifMatch = null)
    {
        var r = new HttpRequestMessage(m, url);
        if (body is not null) r.Content = JsonContent.Create(body);
        if (ifMatch is not null) r.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return r;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Nour_seed_matches_the_demo()
    {
        var c = f.Client(user: PolicyAdmin);
        var preview = await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/document-types/POL/preview-id?dept=IT");
        Assert.Equal("POL-IT-0016", preview.GetProperty("code").GetString());
        var stats = await f.Client(user: Admin).GetFromJsonAsync<JsonElement>("/api/v1/adm/org/stats");
        Assert.Equal(12, stats.GetProperty("units").GetInt32());
        Assert.Equal(4, stats.GetProperty("locations").GetInt32());
        Assert.Equal(6, stats.GetProperty("jobTitles").GetInt32());
        Assert.Equal(6, stats.GetProperty("groups").GetInt32()); // 5 from M02 + Security Architecture from the M08 seed
        var types = await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/document-types");
        Assert.Equal(["POL", "STD", "PRC", "GDL", "FRM"], types.EnumerateArray().Select(t => t.GetProperty("code").GetString()));
        Assert.Equal("all_translations_current", types[0].GetProperty("publishRule").GetString());
        var tags = await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/tags");
        Assert.Equal(12, tags.GetArrayLength());
        var att = (await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/reminder-policies")).EnumerateArray().First(p => p.GetProperty("kind").GetString() == "attestation");
        Assert.Equal([-3, 0, 7, 14], att.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("offsetDays").GetInt32()));
        Assert.Equal(3, att.GetProperty("repeatEveryDays").GetInt32());
    }

    [Fact]
    public async Task Fifty_parallel_allocations_get_fifty_distinct_contiguous_codes_and_a_rollback_never_reuses_one()
    {
        var codes = await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ =>
        {
            await using var scope = await f.TenantScope(f.TestB);
            return await scope.ServiceProvider.GetRequiredService<IDocumentCodeGenerator>().NextAsync("STD", "CONC", default);
        }));
        Assert.Equal(50, codes.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 50).Select(i => $"STD-CONC-{i:0000}"), codes.Order());

        // A document creation that rolls back still consumes its code (BR-15: never reissued).
        await using (var scope = await f.TenantScope(f.TestB))
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var gen = scope.ServiceProvider.GetRequiredService<IDocumentCodeGenerator>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteAsync(async c =>
            {
                Assert.Equal("STD-CONC-0051", await gen.NextAsync("STD", "CONC", c));
                throw new InvalidOperationException("creation failed");
            }));
            Assert.Equal("STD-CONC-0052", await gen.PreviewAsync("STD", "CONC", default));
            Assert.Equal("STD-CONC-0052", await gen.NextAsync("STD", "CONC", default));
        }
        Assert.Equal(52, await f.ScalarAsync("SELECT count(*) FROM adm.id_allocation WHERE type_code = 'STD' AND scope_key = 'CONC'", f.TestB.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task Snapshot_and_audit_commit_or_roll_back_together()
    {
        await using (var scope = await f.TenantScope(f.TestB))
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var setup = scope.ServiceProvider.GetRequiredService<DocSetupHandlers>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => uow.ExecuteAsync(async c =>
            {
                await setup.SaveCategoryCoreAsync(null, new SaveCategoryRequest("atomic-x", "Atomic", "ذري", null, null), IfMatch.Any, c);
                throw new InvalidOperationException("later step failed");
            }));
        }
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM adm.config_version WHERE object_key = 'category:atomic-x'", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'adm.category.created' AND object_id = 'atomic-x'", f.TestB.Id, f.AppConnectionString));

        var created = await TestB(PolicyAdmin).PostAsJsonAsync("/api/v1/adm/categories", new { key = "atomic-y", nameEn = "Atomic", nameAr = "ذري" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM adm.config_version WHERE object_key = 'category:atomic-y'", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'adm.category.created' AND object_id = 'atomic-y'", f.TestB.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task Rollback_creates_a_new_version_restores_the_previous_one_and_publishes_the_change()
    {
        var c = TestB(PolicyAdmin);
        var body = new
        {
            steps = new[]
            {
                new { offsetDays = -3, anchor = "due", action = "remind", target = "assignee" },
                new { offsetDays = 5, anchor = "due", action = "escalate", target = "assignee_manager" },
            },
            defaultDueDays = 5, countWorkingDays = true,
        };
        var current = (await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/reminder-policies")).EnumerateArray().First(p => p.GetProperty("kind").GetString() == "approval_sla");
        var etag = $"\"v{current.GetProperty("version").GetInt64()}\"";
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/reminder-policies/approval_sla", body))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/reminder-policies/approval_sla", body, "\"v999\""))).StatusCode);
        await Json(await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/reminder-policies/approval_sla", body, etag)));

        var latest = (await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/config-versions?area=reminders&limit=50")).GetProperty("items").EnumerateArray()
            .First(v => v.GetProperty("objectKey").GetString() == "approval_sla");
        Assert.Equal(2, latest.GetProperty("versionNo").GetInt32());
        var diff = await c.GetFromJsonAsync<JsonElement>($"/api/v1/adm/config-versions/{latest.GetProperty("id").GetString()}/diff");
        Assert.Contains(diff.GetProperty("lines").EnumerateArray(), l => l.GetProperty("op").GetString() == "+" && l.GetProperty("text").GetString()!.Contains("offsetDays: 5"));

        var rolled = await Json(await c.PostAsync($"/api/v1/adm/config-versions/{latest.GetProperty("id").GetString()}/rollback", null));
        Assert.Equal(3, rolled.GetProperty("versionNo").GetInt32());
        Assert.Equal(latest.GetProperty("id").GetString(), rolled.GetProperty("rollbackOf").GetString());
        var restored = (await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/reminder-policies")).EnumerateArray().First(p => p.GetProperty("kind").GetString() == "approval_sla");
        Assert.Equal([-3, 0, 2], restored.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("offsetDays").GetInt32()));
        Assert.Equal(2, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Adm.ReminderPolicyChanged' AND payload->>'kind' = 'approval_sla'", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(3, await f.ScalarAsync("SELECT count(*) FROM adm.config_version WHERE area = 'reminders' AND object_key = 'approval_sla'", f.TestB.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task Permissions_split_org_from_document_setup()
    {
        var policy = TestB(PolicyAdmin);
        var admin = TestB(Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await policy.PostAsJsonAsync("/api/v1/adm/org-units", new { code = "NOPE", nameEn = "x", nameAr = "س" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await policy.GetAsync("/api/v1/adm/config-versions?area=org")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await policy.GetAsync("/api/v1/adm/branding")).StatusCode);
        var areas = await policy.GetFromJsonAsync<string[]>("/api/v1/adm/config-versions/areas") ?? [];
        Assert.Equal(["doc_types", "metadata", "taxonomy", "reminders", "calendar"], areas);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/v1/adm/document-types", new { code = "NOPE" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await TestB("u01").GetAsync("/api/v1/adm/org/stats")).StatusCode);
        // Names of units are readable by everyone (pickers); the public branding needs no sign-in.
        Assert.Equal(HttpStatusCode.OK, (await TestB("u01").GetAsync("/api/v1/adm/org-units")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Client(tenant: "test-b", user: null).GetAsync("/api/v1/adm/branding/public")).StatusCode);
    }

    [Fact]
    public async Task A_metadata_field_label_is_unique_regardless_of_case()
    {
        var c = TestB(PolicyAdmin);
        var first = await c.PostAsJsonAsync("/api/v1/adm/metadata-fields", new { key = "dup_label_a", labelEn = "Duplicate label probe", labelAr = "تجربة", type = "text" });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var second = await c.PostAsJsonAsync("/api/v1/adm/metadata-fields", new { key = "dup_label_b", labelEn = "duplicate LABEL probe ", labelAr = "تجربة ٢", type = "text" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("name_taken", await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Org_tree_rejects_cycles_and_guards_units_in_use()
    {
        var c = TestB(Admin);
        var parent = await Json(await c.PostAsJsonAsync("/api/v1/adm/org-units", new { code = "GPA", nameEn = "Guard parent", nameAr = "أم" }));
        var child = await Json(await c.PostAsJsonAsync("/api/v1/adm/org-units", new { code = "GCH", nameEn = "Guard child", nameAr = "ابن", parentId = parent.GetProperty("id").GetGuid() }));
        var pid = parent.GetProperty("id").GetGuid();
        var move = await c.SendAsync(Req(HttpMethod.Put, $"/api/v1/adm/org-units/{pid}",
            new { code = "GPA", nameEn = "Guard parent", nameAr = "أم", parentId = child.GetProperty("id").GetGuid() }, "\"v1\""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, move.StatusCode);
        Assert.Contains("cycle", await move.Content.ReadAsStringAsync());
        var rename = await c.SendAsync(Req(HttpMethod.Put, $"/api/v1/adm/org-units/{pid}", new { code = "GPX", nameEn = "Guard parent", nameAr = "أم" }, "\"v1\""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rename.StatusCode);
        var delete = await c.SendAsync(Req(HttpMethod.Delete, $"/api/v1/adm/org-units/{pid}", ifMatch: "\"v1\""));
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Contains("in_use", await delete.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/v1/adm/org-units", new { code = "GPA", nameEn = "Again", nameAr = "مجددًا" })).StatusCode);
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Adm.OrgUnitChanged' AND payload->>'code' = 'GCH'", f.TestB.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task Brand_colour_must_reach_aa_contrast_and_fonts_are_allow_listed()
    {
        var c = TestB(Admin);
        var b = await Json(await c.GetAsync("/api/v1/adm/branding"));
        var etag = $"\"v{b.GetProperty("version").GetInt64()}\"";
        var low = await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/branding", new { primaryColor = "#66CCAA", fontLatin = "Figtree", fontArabic = "Almarai" }, etag));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, low.StatusCode);
        Assert.Contains("contrast", await low.Content.ReadAsStringAsync());
        var font = await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/branding", new { primaryColor = "#0369A1", fontLatin = "Comic Sans", fontArabic = "Almarai" }, etag));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, font.StatusCode);
        var ok = await Json(await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/branding", new { primaryColor = "#0369A1", fontLatin = "Inter", fontArabic = "Tajawal" }, etag)));
        Assert.Equal("#0369A1", ok.GetProperty("primaryColor").GetString());
        var pub = await f.Client(tenant: "test-b", user: null).GetFromJsonAsync<JsonElement>("/api/v1/adm/branding/public");
        Assert.Equal("Tajawal", pub.GetProperty("fontArabic").GetString());
    }

    [Fact]
    public async Task External_portal_branding_overrides_logo_and_colour_for_external_users()
    {
        // G-M09-2: an optional external-portal logo and colour, contrast-checked like the tenant colour and published to the shell.
        var c = TestB(Admin);
        var b = await Json(await c.GetAsync("/api/v1/adm/branding"));
        var etag = $"\"v{b.GetProperty("version").GetInt64()}\"";
        var body = new { primaryColor = b.GetProperty("primaryColor").GetString(), fontLatin = b.GetProperty("fontLatin").GetString(), fontArabic = b.GetProperty("fontArabic").GetString() };
        var low = await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/branding", new { body.primaryColor, body.fontLatin, body.fontArabic, externalPrimaryColor = "#66CCAA" }, etag));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, low.StatusCode);
        Assert.Contains("externalPrimaryColor", await low.Content.ReadAsStringAsync());

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 0x1F, 0x15, 0xC4, 0x89];
        var logo = await FilePipelineTests.UploadAsync(f, c, "portal.png", png, "image/png", "adm");
        var ok = await Json(await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/branding",
            new { body.primaryColor, body.fontLatin, body.fontArabic, externalLogoFileId = logo, externalPrimaryColor = "#6d28d9" }, etag)));
        Assert.Equal("#6D28D9", ok.GetProperty("externalPrimaryColor").GetString());
        Assert.Equal(logo, ok.GetProperty("externalLogoFileId").GetGuid());
        var pub = await f.Client(tenant: "test-b", user: null).GetFromJsonAsync<JsonElement>("/api/v1/adm/branding/public");
        Assert.Equal("#6D28D9", pub.GetProperty("externalPrimaryColor").GetString());
        Assert.False(string.IsNullOrEmpty(pub.GetProperty("externalPrimaryColorDark").GetString()));
        Assert.False(string.IsNullOrEmpty(pub.GetProperty("externalLogoUrl").GetString()));
        Assert.Equal(body.primaryColor, pub.GetProperty("primaryColor").GetString()); // the tenant look is unchanged

        // Cleared again: external users see the tenant branding.
        var cleared = await Json(await c.SendAsync(Req(HttpMethod.Put, "/api/v1/adm/branding", new { body.primaryColor, body.fontLatin, body.fontArabic },
            $"\"v{ok.GetProperty("version").GetInt64()}\"")));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("externalPrimaryColor").ValueKind);
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'adm.branding.changed' AND (after->>'ExternalPrimaryColor' = '#6D28D9' OR after->>'externalPrimaryColor' = '#6D28D9')", f.TestB.Id, f.AppConnectionString));
    }

    private static byte[] Workbook(IEnumerable<string?[]> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("data");
        var r = 1;
        foreach (var row in rows)
        {
            for (var col = 0; col < row.Length; col++) ws.Cell(r, col + 1).SetValue(row[col] ?? "");
            r++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private async Task<(string Id, JsonElement Dry)> DryRunAsync(HttpClient c, string importer, byte[] file)
    {
        var fileId = await FilePipelineTests.UploadAsync(f, c, "import.xlsx", file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var job = await Json(await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = importer, fileId }));
        var id = job.GetProperty("id").GetString()!;
        return (id, await Json(await c.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null)));
    }

    [Fact]
    public async Task Org_units_import_flags_cycles_and_unknown_parents_applies_parents_first_and_reruns_as_unchanged()
    {
        var c = TestB(Admin, "ar");
        var rows = new List<string?[]> { new[] { "Code *", "Name (English) *", "Name (Arabic) *", "Parent code", "Head e-mail" } };
        rows.Add(["IMPROOT", "Imported root", "الجذر المستورد", null, "u09@test-b.example"]);
        for (var i = 1; i <= 116; i++)
        {
            // A five-level chain first (I001 ← I002 ← … ← I005), defined child-before-parent to prove ordering; the rest hang off the root.
            var parent = i <= 5 ? (i == 1 ? "IMPROOT" : $"I{i - 1:000}") : "IMPROOT";
            rows.Add([$"I{i:000}", $"Imported {i}", $"مستوردة {i}", parent, null]);
        }
        rows.Reverse(1, 6);
        rows.Add(["CYA", "Cycle A", "حلقة أ", "CYB", null]);
        rows.Add(["CYB", "Cycle B", "حلقة ب", "CYA", null]);
        rows.Add(["ORPH", "Orphan", "يتيمة", "NOPE", null]);

        var (id, dry) = await DryRunAsync(c, "adm.org_units", Workbook(rows));
        var counts = dry.GetProperty("counts");
        Assert.Equal(117, counts.GetProperty("create").GetInt32());
        Assert.Equal(3, counts.GetProperty("error").GetInt32());
        Assert.Equal("6", counts.GetProperty("facts").GetProperty("depth").GetString());
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM adm.org_unit WHERE code LIKE 'I%'", f.TestB.Id, f.AppConnectionString));
        var errors = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/imports/{id}/errors");
        Assert.Equal(["cycle", "cycle", "unknown_parent"], errors.EnumerateArray().Select(e => e.GetProperty("code").GetString()).Order());

        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        await f.DrainJobsAsync();
        Assert.Equal(117, await f.ScalarAsync("SELECT count(*) FROM adm.org_unit WHERE code LIKE 'I%'", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM adm.org_unit u JOIN adm.org_unit p ON p.id = u.parent_id WHERE u.code = 'I005' AND p.code = 'I004'", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(117, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Adm.OrgUnitChanged' AND payload->>'code' LIKE 'I%' AND payload->>'change' = 'created'", f.TestB.Id, f.AppConnectionString));

        // One history entry for the import, from the ImportCompleted handler.
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        while (await dispatcher.DispatchTenantAsync(f.TestB.Id, default) > 0) { } // batches of 100
        await f.DrainJobsAsync();
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM adm.config_version WHERE object_key = 'import:{id}'", f.TestB.Id, f.AppConnectionString));

        var (_, again) = await DryRunAsync(c, "adm.org_units", Workbook(rows.Take(rows.Count - 3)));
        Assert.Equal(0, again.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(117, again.GetProperty("counts").GetProperty("unchanged").GetInt32());
    }

    [Fact]
    public async Task Groups_import_turns_known_emails_into_members_and_unknown_ones_into_row_errors()
    {
        var c = TestB(Admin);
        var rows = new List<string?[]>
        {
            new[] { "Name (English) *", "Name (Arabic) *", "Member e-mails (separated by ;)" },
            new[] { "Imported champions", "سفراء مستوردون", "u01@test-b.example; u02@test-b.example" },
            new[] { "Imported ghosts", "أشباح", "nobody@test-b.example" },
        };
        var (id, dry) = await DryRunAsync(c, "adm.groups", Workbook(rows));
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("error").GetInt32());
        await c.PostAsync($"/api/v1/kernel/imports/{id}/commit", null);
        await f.DrainJobsAsync();
        var groups = await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/groups");
        var g = groups.EnumerateArray().Single(x => x.GetProperty("nameEn").GetString() == "Imported champions");
        Assert.Equal(2, g.GetProperty("members").GetInt32());
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Adm.OrgMembershipChanged' AND payload->>'objectId' = '{g.GetProperty("id").GetString()}'", f.TestB.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task Org_importers_need_config_org_and_the_import_center_lists_only_permitted_importers()
    {
        var importers = await TestB(PolicyAdmin).GetFromJsonAsync<JsonElement>("/api/v1/kernel/importers");
        var keys = importers.EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();
        Assert.Contains("adm.taxonomy", keys);
        Assert.DoesNotContain("adm.org_units", keys);
        var adminKeys = (await TestB(Admin).GetFromJsonAsync<JsonElement>("/api/v1/kernel/importers")).EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();
        Assert.Contains("adm.org_units", adminKeys);
        Assert.Contains("adm.groups", adminKeys);
        var start = await TestB(PolicyAdmin).PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "adm.org_units", fileId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
    }

    [Fact]
    public async Task Import_history_lists_jobs_of_every_permitted_importer_and_hides_the_rest()
    {
        var rows = new List<string?[]> { new[] { "Name (English) *", "Name (Arabic) *" }, new[] { "History title", "مسمى السجل" } };
        var (titlesJob, _) = await DryRunAsync(TestB(Admin), "adm.job_titles", Workbook(rows));
        var cats = new List<string?[]> { new[] { "Kind (category or tag) *", "Key or tag *" }, new[] { "tag", "history-tag" } };
        var (taxonomyJob, _) = await DryRunAsync(TestB(PolicyAdmin), "adm.taxonomy", Workbook(cats));

        var admin = await TestB(Admin).GetAsync("/api/v1/kernel/imports");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        var adminIds = (await Json(admin)).EnumerateArray().Select(j => j.GetProperty("id").GetString()).ToList();
        Assert.Contains(titlesJob, adminIds);

        var policy = (await Json(await TestB(PolicyAdmin).GetAsync("/api/v1/kernel/imports"))).EnumerateArray().ToList();
        Assert.Contains(taxonomyJob, policy.Select(j => j.GetProperty("id").GetString()));
        Assert.DoesNotContain(titlesJob, policy.Select(j => j.GetProperty("id").GetString()));
        Assert.All(policy, j => Assert.NotEqual("adm.job_titles", j.GetProperty("importerKey").GetString()));

        var one = await TestB(Admin).GetFromJsonAsync<JsonElement>("/api/v1/kernel/imports?importer=adm.job_titles");
        Assert.All(one.EnumerateArray(), j => Assert.Equal("adm.job_titles", j.GetProperty("importerKey").GetString()));
    }

    [Fact]
    public async Task Rls_hides_every_adm_table_across_tenants()
    {
        foreach (var table in new[] { "org_unit", "location", "job_title", "\"group\"", "group_member", "document_type", "id_counter", "id_allocation",
                     "metadata_field", "category", "tag", "classification", "calendar", "holiday", "reminder_policy", "branding", "config_version" })
        {
            var nour = await f.ScalarAsync($"SELECT count(*) FROM adm.{table} WHERE tenant_id <> '{f.Nour.Id}'", f.Nour.Id, f.AppConnectionString);
            Assert.True(nour == 0, $"adm.{table} leaks rows of another tenant");
            Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM adm.{table}", null, f.AppConnectionString)); // no tenant bound: nothing
        }
    }

    [Fact]
    public async Task Contracts_answer_for_document_types_metadata_calendar_and_reminders()
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        var pol = await sp.GetRequiredService<IDocumentTypeCatalogue>().GetAsync("POL", default);
        Assert.NotNull(pol);
        Assert.Contains("regulatory_reference", pol!.MetadataFieldKeys);
        var schema = sp.GetRequiredService<IMetadataSchema>();
        var bad = await schema.ValidateAsync("POL", new System.Text.Json.Nodes.JsonObject { ["risk_rating"] = "extreme", ["approver_committee"] = Guid.NewGuid().ToString() }, default);
        Assert.False(bad.Ok);
        Assert.Contains(bad.Errors, e => e.Key == "regulatory_reference" && e.Code == "required");
        Assert.Contains(bad.Errors, e => e.Key == "approver_committee" && e.Code == "unknown_user");
        var ok = await schema.ValidateAsync("POL", new System.Text.Json.Nodes.JsonObject { ["regulatory_reference"] = "NCA ECC", ["risk_rating"] = "high" }, default);
        Assert.True(ok.Ok);

        var cal = sp.GetRequiredService<ITenantCalendar>();
        Assert.Equal(new DateOnly(2027, 3, 28), await cal.AddDaysAsync(new DateOnly(2027, 3, 18), 3, true, default));
        Assert.Same(cal, sp.GetRequiredService<Epms.Kernel.Time.ICalendar>());
        var reminders = sp.GetRequiredService<IReminderPolicy>();
        Assert.Equal(new DateOnly(2027, 3, 18).AddDays(14), await reminders.DueDateAsync(ReminderKinds.Attestation, new DateOnly(2027, 3, 18), default));
        var schedule = await reminders.ScheduleAsync(ReminderKinds.Attestation, new DateOnly(2027, 4, 1), default);
        Assert.Contains(schedule, s => s.Step.Action == "escalate" && s.Date == new DateOnly(2027, 4, 8));
        Assert.Equal(new DateOnly(2027, 3, 30), await reminders.DueDateAsync(ReminderKinds.ApprovalSla, new DateOnly(2027, 3, 18), default)); // 5 working days across Eid
        var head = await sp.GetRequiredService<IOrgDirectory>().HeadOfUnitAsync("FIN", default);
        Assert.NotNull(head);
    }
}
