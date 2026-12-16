using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M20 HR sync and directory connectors on the real host (tenant test-b, so the nour seed stays as other tests expect): CSV runs with
/// joiner/mover/leaver effects, idempotent reruns, malformed rows, the safety stop and confirmation, manual override with audit, permissions,
/// and an Okta directory (mocked API) through dry run and sync with group → role rules and the privilege-escalation guard.
/// </summary>
[Collection("epms")]
public sealed class IntHrTests(EpmsFixture f)
{
    private const string Header = "Employee_ID,Work_Email,First_Name,Last_Name,Department_Code,Job_Title,Manager_Email,Status";

    private HttpClient Admin()
    {
        var c = f.Client(tenant: "test-b", user: "u09");
        c.DefaultRequestHeaders.Add("X-Dev-Permissions", "integrations.manage");
        return c;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.TestB.Id, f.AppConnectionString);

    private static string Row(int i, string unit = "HRTA", string status = "Active", string manager = "") =>
        $"HRT{i:000},hrt.e{i}@test-b.example,Person,{i},{unit},Clerk,{manager},{status}";

    private async Task<JsonElement> RunAsync(params string[] rows)
    {
        var c = Admin();
        var file = await FilePipelineTests.UploadAsync(f, c, "hr.csv", Encoding.UTF8.GetBytes(string.Join("\n", [Header, .. rows])), "text/csv", owner: "int");
        var started = await c.PostAsJsonAsync("/api/v1/int/hr-sync/run", new { fileId = file });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var id = (await Json(started)).GetProperty("id").GetGuid();
        await f.DrainJobsAsync();
        return await RunDtoAsync(id);
    }

    private async Task<JsonElement> RunDtoAsync(Guid id) =>
        (await Json(await Admin().GetAsync("/api/v1/int/hr-sync/runs?limit=50"))).GetProperty("items").EnumerateArray().First(r => r.GetProperty("id").GetGuid() == id);

    private async Task<List<JsonElement>> ItemsAsync(Guid runId, string? evt = null) =>
        [.. (await Json(await Admin().GetAsync($"/api/v1/int/hr-sync/items?runId={runId}&limit=200{(evt is null ? "" : $"&event={evt}")}"))).GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task Hr_runs_apply_joiners_movers_leavers_and_handle_reruns_bad_rows_safety_and_override()
    {
        await using (var scope = await f.TenantScope(f.TestB))
        {
            var org = scope.ServiceProvider.GetRequiredService<IOrgDirectoryWriter>();
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
            {
                await org.UpsertUnitAsync(new OrgUnitUpsert("HRTA", "HR test A", "اختبار أ", null, null, "import"), c);
                await org.UpsertUnitAsync(new OrgUnitUpsert("HRTB", "HR test B", "اختبار ب", null, null, "import"), c);
            });
        }

        // The source this test runs against (another test in the class may have saved a different one for this tenant).
        await Json(await Admin().PutAsJsonAsync("/api/v1/int/hr-source", new
        {
            kind = "sftp_csv", vendor = "Test export", scheduleCron = "0 6 * * *", safetyThresholdPct = 10,
            mapping = new Dictionary<string, string>
            {
                ["employeeNo"] = "Employee_ID", ["email"] = "Work_Email", ["nameEn"] = "First_Name + ' ' + Last_Name", ["orgUnitCode"] = "Department_Code",
                ["jobTitleEn"] = "Job_Title", ["managerEmail"] = "Manager_Email", ["status"] = "Status",
            },
            config = new { host = "sftp.hr.test", port = 22, path = "/upload/e.csv", username = "epms" },
        }));

        // Day 1: ten joiners.
        var day1 = Enumerable.Range(1, 10).Select(i => Row(i)).ToArray();
        var r1 = await RunAsync(day1);
        Assert.True(r1.GetProperty("status").GetString() == "success",
            r1.GetRawText() + " " + string.Join("; ", (await ItemsAsync(r1.GetProperty("id").GetGuid())).Select(i => i.GetProperty("errorCode").ToString())));
        Assert.Equal(10, r1.GetProperty("joiners").GetInt32());
        Assert.Equal(10, await Count("SELECT count(*) FROM iam.\"user\" WHERE email LIKE 'hrt.e%@test-b.example' AND status = 'active'"));

        // Day 2: HRT001 moves, HRT002 leaves (missing), HRT011 joins.
        var day2 = new[] { Row(1, "HRTB") }.Concat(Enumerable.Range(3, 8).Select(i => Row(i))).Append(Row(11)).ToArray();
        var r2 = await RunAsync(day2);
        Assert.Equal((1, 1, 1), (r2.GetProperty("joiners").GetInt32(), r2.GetProperty("movers").GetInt32(), r2.GetProperty("leavers").GetInt32()));
        var items = await ItemsAsync(r2.GetProperty("id").GetGuid());
        Assert.Equal(3, items.Count); // noop rows are left out of the log
        var move = items.Single(i => i.GetProperty("event").GetString() == "move");
        Assert.Equal("org_unit_changed", move.GetProperty("effectKey").GetString());
        Assert.Equal("HRTB", move.GetProperty("effectParams").GetProperty("to").GetString());
        Assert.Equal("access_removed", items.Single(i => i.GetProperty("event").GetString() == "leave").GetProperty("effectKey").GetString());
        Assert.Equal("account_created", items.Single(i => i.GetProperty("event").GetString() == "join").GetProperty("effectKey").GetString());
        Assert.Equal(1, await Count("SELECT count(*) FROM iam.\"user\" WHERE email = 'hrt.e2@test-b.example' AND status = 'deactivated'"));
        Assert.Equal(1, await Count("SELECT count(*) FROM iam.\"user\" WHERE email = 'hrt.e1@test-b.example' AND org_unit_code = 'HRTB'"));

        // The same file again: all noop (SDC-07).
        var r3 = await RunAsync(day2);
        Assert.Equal((0, 0, 0, 0), (r3.GetProperty("joiners").GetInt32(), r3.GetProperty("movers").GetInt32(), r3.GetProperty("leavers").GetInt32(), r3.GetProperty("errors").GetInt32()));
        Assert.Empty(await ItemsAsync(r3.GetProperty("id").GetGuid()));
        Assert.Equal(day2.Length, (await ItemsAsync(r3.GetProperty("id").GetGuid(), "noop")).Count);

        // Malformed rows: the run is partial, the valid joiner applies; a missing manager fails and is fixed by an override.
        var r4 = await RunAsync([.. day2, "HRT012,not-an-email,Bad,Row,HRTA,Clerk,,Active", Row(13), Row(14, manager: "nobody@test-b.example")]);
        Assert.Equal("partial", r4.GetProperty("status").GetString());
        Assert.Equal(1, r4.GetProperty("joiners").GetInt32());
        var failed = (await ItemsAsync(r4.GetProperty("id").GetGuid())).Where(i => i.GetProperty("status").GetString() == "failed").ToList();
        Assert.Equal(["invalid_email", "manager_not_found"], failed.Select(i => i.GetProperty("errorCode").GetString()).Order());
        var managerRow = failed.Single(i => i.GetProperty("errorCode").GetString() == "manager_not_found");

        var forbidden = f.Client(tenant: "test-b", user: "u01");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await forbidden.PostAsJsonAsync($"/api/v1/int/hr-sync/items/{managerRow.GetProperty("id")}/override", new { managerEmail = "u02@test-b.example" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.GetAsync("/api/v1/int/hr-sync/runs")).StatusCode);

        var fixedRow = await Json(await Admin().PostAsJsonAsync($"/api/v1/int/hr-sync/items/{managerRow.GetProperty("id")}/override", new { managerEmail = "u02@test-b.example" }));
        Assert.Equal("overridden", fixedRow.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, fixedRow.GetProperty("overrideBy").ValueKind);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'int.hr_sync.item_overridden' AND object_id = '{managerRow.GetProperty("id")}'"));
        Assert.Equal(1, await Count("SELECT count(*) FROM iam.\"user\" WHERE email = 'hrt.e14@test-b.example' AND status = 'active'"));

        // A truncated file (6 of 12 active people missing) stops for confirmation; nothing is deactivated until an admin confirms.
        var active = await Count("SELECT count(*) FROM iam.\"user\" WHERE email LIKE 'hrt.e%@test-b.example' AND status = 'active'");
        var r5 = await RunAsync(Row(1, "HRTB"), Row(3), Row(4), Row(5), Row(6), Row(11));
        Assert.Equal("awaiting_confirmation", r5.GetProperty("status").GetString());
        Assert.Equal(active, await Count("SELECT count(*) FROM iam.\"user\" WHERE email LIKE 'hrt.e%@test-b.example' AND status = 'active'"));
        Assert.Equal(HttpStatusCode.Conflict, (await Admin().PostAsJsonAsync("/api/v1/int/hr-sync/run", new { })).StatusCode);
        await Json(await Admin().PostAsync($"/api/v1/int/hr-sync/runs/{r5.GetProperty("id")}/confirm", null));
        await f.DrainJobsAsync();
        var done = await RunDtoAsync(r5.GetProperty("id").GetGuid());
        Assert.Equal("success", done.GetProperty("status").GetString());
        Assert.True(done.GetProperty("leavers").GetInt32() >= 6);
        Assert.True(await Count("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Int.HrSyncCompleted'") >= 5);

        var weekly = await Json(await Admin().GetAsync("/api/v1/int/hr-sync/weekly?weeks=10"));
        Assert.Equal(10, weekly.GetProperty("weeks").GetArrayLength());
        Assert.True(weekly.GetProperty("weeks")[9].GetProperty("joiners").GetInt32() >= 12);
    }

    [Fact]
    public async Task Hr_needs_a_provisioning_key_and_never_changes_admin_or_local_accounts()
    {
        // integrations.manage alone isn't enough to run HR sync.
        var noProvision = f.Client(tenant: "test-b", user: "u01", roles: "employee");
        noProvision.DefaultRequestHeaders.Add("X-Dev-Permissions", "integrations.manage");
        Assert.Equal(HttpStatusCode.Forbidden, (await noProvision.PostAsJsonAsync("/api/v1/int/hr-sync/run", new { })).StatusCode);

        // The apply step never changes an administrative or local account: an update and a leave for the tenant admin both fail
        // with protected_account and the account is untouched.
        var adminEmail = (await Json(await f.Client(tenant: "test-b", user: "u09").GetAsync("/api/v1/me"))).GetProperty("user").GetProperty("email").GetString()!;
        await using (var scope = await f.TenantScope(f.TestB))
        {
            var effects = scope.ServiceProvider.GetRequiredService<HrEffects>();
            var record = new Dictionary<string, string> { [HrFields.Email] = adminEmail, [HrFields.NameEn] = "Renamed Admin", [HrFields.EmployeeNo] = "HRADM1" };
            var update = await effects.ApplyAsync(new HrSyncItem { EmployeeNo = "HRADM1", Event = JmlEvents.Update, Diff = "{}" }, record, default);
            Assert.Equal("protected_account", update.ErrorCode);
            var leave = await effects.ApplyAsync(new HrSyncItem { EmployeeNo = "HRADM1", Event = JmlEvents.Leave, Diff = "{}" }, record, default);
            Assert.Equal("protected_account", leave.ErrorCode);
        }
        Assert.Equal(1, await Count($"SELECT count(*) FROM iam.\"user\" WHERE email = '{adminEmail}' AND status = 'active' AND name_en <> 'Renamed Admin'"));
    }

    [Fact]
    public async Task Hr_source_keeps_secrets_out_of_responses_and_validates_mapping()
    {
        var c = Admin();
        var bad = await c.PutAsJsonAsync("/api/v1/int/hr-source", new { kind = "sftp_csv", mapping = new { email = "Mail" }, config = new { host = "sftp.test" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var saved = await Json(await c.PutAsJsonAsync("/api/v1/int/hr-source", new
        {
            kind = "sftp_csv", vendor = "Workday export", scheduleCron = "0 6 * * *",
            config = new { host = "sftp.hr.test", port = 22, path = "/upload/e.csv", username = "epms" }, secrets = new { password = "hr-sftp-pw-123" },
        }));
        Assert.Equal(["password"], saved.GetProperty("secretsSet").EnumerateArray().Select(e => e.GetString()));
        var got = await Admin().GetAsync("/api/v1/int/hr-source");
        Assert.DoesNotContain("hr-sftp-pw-123", await got.Content.ReadAsStringAsync());
        f.Outbound.Dns["sftp.internal.test"] = [IPAddress.Parse("10.9.9.9")];
        var ssrf = await c.PutAsJsonAsync("/api/v1/int/hr-source", new { kind = "sftp_csv", config = new { host = "sftp.internal.test", path = "/x", username = "u" } });
        Assert.Equal(HttpStatusCode.BadRequest, ssrf.StatusCode);
        Assert.DoesNotContain(f.Logs.Events, e => e.Json.Contains("hr-sftp-pw-123", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Okta_directory_dry_run_writes_nothing_and_sync_provisions_with_rules()
    {
        const string host = "nour-test.okta.test";
        f.Outbound.Responders[host] = r =>
        {
            string body = r.Url switch
            {
                var u when u.Contains("/api/v1/groups?q=") => """[{"id":"00gF","profile":{"name":"Finance"}}]""",
                var u when u.Contains("/api/v1/groups/00gF/users") => """[{"id":"00u1"}]""",
                var u when u.Contains("/api/v1/groups/00gS/users") || u.Contains("/api/v1/users") => """
                    [{"id":"00u1","status":"ACTIVE","profile":{"email":"dir.aya@test-b.example","firstName":"Aya","lastName":"Dir","title":"Analyst"}},
                     {"id":"00u2","status":"ACTIVE","profile":{"email":"dir.badr@test-b.example","displayName":"Badr Dir"}}]
                    """,
                _ => "[]",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        };
        var admin = Admin();
        admin.DefaultRequestHeaders.Remove("X-Dev-Permissions");
        admin.DefaultRequestHeaders.Add("X-Dev-Permissions", "integrations.manage,users.import");
        var body = new
        {
            kind = "okta", name = "Okta (test)", config = new { orgUrl = $"https://{host}", groupId = "00gS" }, secrets = new { apiToken = "okta-secret-token-1" },
            rules = new { groupRoles = new[] { new { group = "Finance", roleKey = "approver" } }, groupGroups = Array.Empty<object>(), deactivateOnRemoval = true },
            schedule = new { mode = "daily", at = "05:30" },
        };

        // An admin limited to integration permissions can't hand out a role with more power than they hold.
        var limited = f.Client(tenant: "test-b", user: "u01", roles: "employee");
        limited.DefaultRequestHeaders.Add("X-Dev-Permissions", "integrations.manage,users.import");
        var refused = await limited.PostAsJsonAsync("/api/v1/int/directories", body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("role_not_grantable", await refused.Content.ReadAsStringAsync());
        var noImport = f.Client(tenant: "test-b", user: "u01", roles: "employee");
        noImport.DefaultRequestHeaders.Add("X-Dev-Permissions", "integrations.manage");
        Assert.Equal(HttpStatusCode.Forbidden, (await noImport.GetAsync("/api/v1/int/directories")).StatusCode); // needs users.import too

        var dir = await Json(await admin.PostAsJsonAsync("/api/v1/int/directories", body));
        var id = dir.GetProperty("id").GetGuid();
        Assert.DoesNotContain("okta-secret-token-1", dir.GetRawText());
        Assert.True((await Json(await admin.PostAsync($"/api/v1/int/directories/{id}/test", null))).GetProperty("ok").GetBoolean());

        var dry = await Json(await admin.PostAsync($"/api/v1/int/directories/{id}/dry-run", null));
        Assert.True(dry.GetProperty("dryRun").GetBoolean());
        Assert.Equal(2, dry.GetProperty("created").GetInt32());
        Assert.Equal(0, await Count("SELECT count(*) FROM iam.\"user\" WHERE email LIKE 'dir.%@test-b.example'"));

        var sync = await Json(await admin.PostAsync($"/api/v1/int/directories/{id}/sync", null));
        Assert.Equal("success", sync.GetProperty("status").GetString());
        Assert.Equal(2, sync.GetProperty("created").GetInt32());
        Assert.Equal(2, await Count("SELECT count(*) FROM iam.\"user\" WHERE email LIKE 'dir.%@test-b.example' AND auth_source = 'sso'"));
        Assert.Equal(1, await Count("""
            SELECT count(*) FROM iam.user_role ur JOIN iam."user" u ON u.id = ur.user_id JOIN iam.role r ON r.id = ur.role_id
            WHERE u.email = 'dir.aya@test-b.example' AND (r.key = 'approver' OR r.template_key = 'approver')
            """));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Int.DirectorySyncCompleted' AND payload->>'connectorId' = '{id}'"));

        var runs = await Json(await admin.GetAsync($"/api/v1/int/directories/{id}/runs"));
        Assert.Equal(2, runs.GetProperty("items").GetArrayLength());
        var list = await Json(await admin.GetAsync("/api/v1/int/directories"));
        Assert.DoesNotContain("okta-secret-token-1", list.GetRawText());
        Assert.DoesNotContain(f.Logs.Events, e => e.Json.Contains("okta-secret-token-1", StringComparison.Ordinal));
        Assert.Contains(f.Outbound.To(host), r => r.Headers.TryGetValue("Authorization", out var a) && a == "SSWS okta-secret-token-1");
    }
}
