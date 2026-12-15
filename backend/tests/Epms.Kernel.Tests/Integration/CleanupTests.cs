using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Modules.Notifications.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>Data that must not outlive its purpose: deleted drafts (G-M05-1) and the 13-month delivery log (G-M07-1). Tenant "test-b".</summary>
[Collection("epms")]
public sealed class CleanupTests(EpmsFixture f)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private Task<long> Count(string sql) => f.ScalarAsync(sql.Replace("{t}", f.TestB.Id.ToString()));

    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        while (await dispatcher.DispatchTenantAsync(f.TestB.Id, default) > 0) { }
        await f.DrainJobsAsync();
        while (await dispatcher.DispatchTenantAsync(f.TestB.Id, default) > 0) { }
    }

    [Fact]
    public async Task Deleting_a_draft_removes_its_versions_content_and_translations()
    {
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'del-lab', 'Delete lab', 'مختبر الحذف', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'del-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'DLAB', 'Delete lab', 'مختبر الحذف', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'DLAB')");
        var author = f.Client(tenant: "test-b", user: "u03");
        var catalog = await author.GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(x => x.GetProperty("key").GetString() == "del-lab").GetProperty("id").GetGuid();
        var created = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new { titleEn = "Policy to delete", titleAr = "سياسة للحذف", categoryId = category, departmentCode = "DLAB", classification = "internal", masterLanguage = "en" },
        }));
        var (doc, version) = (created.GetProperty("documentId").GetGuid(), created.GetProperty("versionId").GetGuid());
        await f.ScalarAsync($"UPDATE lib.document SET languages = ARRAY['en','ar'] WHERE id = '{doc}'");
        await Json(await author.PostAsJsonAsync($"/api/v1/loc/versions/{version}/translations", new { language = "ar" }));
        Assert.Equal(1, await Count($"SELECT count(*) FROM loc.translation WHERE tenant_id = '{{t}}' AND document_id = '{doc}'"));
        Assert.Equal(2, await Count($"SELECT count(*) FROM aut.content_variant WHERE tenant_id = '{{t}}' AND document_id = '{doc}'"));

        Assert.Equal(HttpStatusCode.NoContent, (await author.DeleteAsync($"/api/v1/lib/documents/{doc}")).StatusCode);
        await DispatchAsync();

        Assert.Equal(0, await Count($"SELECT count(*) FROM ver.document_version WHERE tenant_id = '{{t}}' AND document_id = '{doc}'"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM aut.content_variant WHERE tenant_id = '{{t}}' AND document_id = '{doc}'"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM aut.clause c WHERE c.tenant_id = '{{t}}' AND NOT EXISTS (SELECT 1 FROM aut.content_variant v WHERE v.id = c.variant_id)"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM loc.translation WHERE tenant_id = '{{t}}' AND document_id = '{doc}'"));
    }

    [Fact]
    public async Task A_published_workflow_template_appears_in_the_configuration_history()
    {
        var c = f.Client(tenant: "test-b", user: "u05");
        c.DefaultRequestHeaders.Add("X-Dev-Permissions", "config.documents,config.org");
        var created = await Json(await c.PostAsJsonAsync("/api/v1/wf/templates", new { nameEn = "History route " + Guid.NewGuid().ToString("N")[..6], nameAr = "مسار السجل" }));
        var (id, key) = (created.GetProperty("id").GetGuid(), created.GetProperty("key").GetString()!);
        await Json(await c.PutAsJsonAsync($"/api/v1/wf/templates/{id}/draft", new
        {
            nameEn = created.GetProperty("nameEn").GetString(), nameAr = "مسار السجل", priority = 900, restartFrom = "first", fastTrack = false,
            selector = new { docTypes = new[] { "FRM" } },
            graph = new { nodes = new object[] { new { id = "s1", kind = "step", nameEn = "Check", nameAr = "تحقق", slaDays = 2, assignee = new { type = "head", unit = "document" } } } },
        }));
        try
        {
            await Json(await c.PostAsync($"/api/v1/wf/templates/{id}/publish", null));
            Assert.Equal(1, await Count($"SELECT count(*) FROM adm.config_version WHERE tenant_id = '{{t}}' AND area = 'workflow' AND object_key = '{key}' AND NOT restorable AND snapshot->>'version' = '1'"));
            var history = await Json(await c.GetAsync("/api/v1/adm/config-versions?area=workflow"));
            Assert.Contains(history.GetProperty("items").EnumerateArray(), v => v.GetProperty("objectKey").GetString() == key);
        }
        finally
        {
            // test-b has no workflow templates by design (WfTests checks tenant isolation against it): remove this one, its immutable version too.
            await f.ScalarAsync($"SET session_replication_role = replica; DELETE FROM wf.template_version WHERE template_id = '{id}'; DELETE FROM wf.template WHERE id = '{id}'; SET session_replication_role = origin;");
        }
    }

    [Fact]
    public async Task Deliveries_older_than_13_months_are_purged_except_queued_ones()
    {
        var t = f.TestB.Id;
        var user = await f.ScalarAsync($"SELECT 1 FROM iam.\"user\" WHERE tenant_id = '{t}' LIMIT 1");
        Assert.Equal(1, user);
        var marker = Guid.NewGuid().ToString("N")[..8];
        var now = f.Clock.UtcNow;
        string Row(string id, string status, DateTimeOffset at) => $"""
            INSERT INTO ntf.notification (id, tenant_id, user_id, event_key, category, title_en, title_ar, icon, tone, deep_link, created_at, dedup_key)
            SELECT '{id}', '{t}', u.id, 'retention.test', 'system', 'Old {marker}', 'قديم', 'bell', 't-slate', '/', '{at:O}', '{id}'
            FROM iam."user" u WHERE u.tenant_id = '{t}' LIMIT 1;
            INSERT INTO ntf.delivery (id, tenant_id, notification_id, user_id, event_key, channel, language, status, frequency, created_at, updated_at)
            SELECT gen_random_uuid(), '{t}', '{id}', n.user_id, 'retention.test', 'email', 'en', '{status}', 'immediate', '{at:O}', '{at:O}'
            FROM ntf.notification n WHERE n.id = '{id}';
            """;
        await f.ScalarAsync(Row(Guid.NewGuid().ToString(), "sent", now.AddMonths(-14)));
        await f.ScalarAsync(Row(Guid.NewGuid().ToString(), "queued", now.AddMonths(-14)));
        await f.ScalarAsync(Row(Guid.NewGuid().ToString(), "sent", now.AddMonths(-12)));

        await using (var scope = await f.TenantScope(f.TestB))
            Assert.True(await scope.ServiceProvider.GetRequiredService<DeliveryRetentionJob>().PurgeAsync(default) >= 1);

        Assert.Equal(2, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE d.tenant_id = '{{t}}' AND n.title_en = 'Old {marker}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE d.tenant_id = '{{t}}' AND n.title_en = 'Old {marker}' AND d.status = 'queued'"));
        // The inbox entries stay: only the delivery attempts expire.
        Assert.Equal(3, await Count($"SELECT count(*) FROM ntf.notification WHERE tenant_id = '{{t}}' AND title_en = 'Old {marker}'"));
    }
}
