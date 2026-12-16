using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Events;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M20 adapters on the real host: approve from Slack as the linked approver (signed, replay refused, card updated), ServiceNow ticket on approval
/// and the signed status callback, the LTI 1.3 launch (login redirect → id_token verified against /lti/jwks), SIEM shipping with the cursor kept on
/// failure, and cloud connectors unavailable when air-gapped.
/// </summary>
[Collection("epms")]
public sealed class IntAdapterTests(EpmsFixture f)
{
    private const string Admin = "u09", Sara = "u01";
    private const string SigningSecret = "slack-test-signing-secret";

    private HttpClient C(string user) => f.Client(user: user);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<string> ScalarText(string sql)
    {
        await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        return (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
    }

    /// <summary>Sara requests a low-risk exception; it goes to one approver (the document owner). Returns the task code and the approver's handle.</summary>
    private async Task<(string Code, string Handle, string ExceptionCode)> PendingApprovalAsync()
    {
        var m = new HttpRequestMessage(HttpMethod.Post, "/api/v1/exceptions")
        {
            Content = JsonContent.Create(new
            {
                documentCode = "POL-IT-0012", clauseKeys = new[] { "3.4" }, titleEn = "Chat approval test", justification = "Needed for the test", likelihood = 1, impact = 2,
                startDate = DateTime.UtcNow.ToString("yyyy-MM-dd"), months = 3, submit = true,
            }),
        };
        m.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var d = await Json(await C(Sara).SendAsync(m));
        var code = d.GetProperty("row").GetProperty("code").GetString()!;
        var task = d.GetProperty("route").EnumerateArray().SelectMany(s => s.GetProperty("tasks").EnumerateArray()).First(t => t.GetProperty("status").GetString() == "open");
        var taskId = task.GetProperty("taskId").GetGuid();
        var number = await ScalarText($"SELECT number FROM wf.task WHERE id = '{taskId}'");
        var handle = await ScalarText($"SELECT u.handle FROM wf.task t JOIN iam.\"user\" u ON u.id = t.assignee_id WHERE t.id = '{taskId}'");
        Assert.False(string.IsNullOrEmpty(handle), "the approver has a dev handle");
        return ($"WT-{number}", handle, code);
    }

    private async Task LinkAsync(string platform, string externalUserId, string handle)
    {
        ChatLinkRequest link;
        await using (var scope = await f.TenantScope(f.Nour))
            link = await scope.ServiceProvider.GetRequiredService<ChatLinkService>().NewLinkUrlAsync(platform, externalUserId, "T1", new JsonObject { ["channel"] = "D1" },
                "Chat Person");
        var token = Uri.UnescapeDataString(link.Url[(link.Url.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        // Opening the page shows whose chat account it is and links nothing.
        var preview = await Json(await C(handle).GetAsync($"/api/v1/int/chat/link?token={Uri.EscapeDataString(token)}"));
        Assert.Equal("Chat Person", preview.GetProperty("displayName").GetString());
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM int.chat_link WHERE external_user_id = '{externalUserId}'", f.Nour.Id));
        // No confirmation, or a wrong code: refused, still not linked.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await C(handle).PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = link.Code })).StatusCode);
        var wrong = link.Code == "000000" ? "111111" : "000000";
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await C(handle).PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = wrong, confirm = true })).StatusCode);
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM int.chat_link WHERE external_user_id = '{externalUserId}'", f.Nour.Id));
        await Json(await C(handle).PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = link.Code, confirm = true }));
        // A link token is single use: a replay is 410 Gone.
        Assert.Equal(HttpStatusCode.Gone, (await C(handle).PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = link.Code, confirm = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await C(handle).GetAsync($"/api/v1/int/chat/link?token={Uri.EscapeDataString(token)}")).StatusCode);
        Assert.True(await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ntf.NotificationRaised' AND payload::text LIKE '%integration.chat_linked%'", f.Nour.Id) >= 1);
    }

    [Fact]
    public async Task Five_wrong_chat_link_codes_burn_the_token()
    {
        ChatLinkRequest link;
        await using (var scope = await f.TenantScope(f.Nour))
            link = await scope.ServiceProvider.GetRequiredService<ChatLinkService>().NewLinkUrlAsync(ChatPlatforms.Slack, "U-BRUTE", "T1", new JsonObject());
        var token = Uri.UnescapeDataString(link.Url[(link.Url.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        var wrong = link.Code == "000000" ? "111111" : "000000";
        // Concurrent guesses are counted atomically.
        var guesses = await Task.WhenAll(Enumerable.Range(0, ChatLinkService.MaxAttempts).Select(_ =>
            C("u01").PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = wrong, confirm = true })));
        Assert.All(guesses, g => Assert.True(g.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Gone));
        Assert.Equal(HttpStatusCode.Gone, (await C("u01").PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = link.Code, confirm = true })).StatusCode);
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM int.chat_link WHERE external_user_id = 'U-BRUTE'", f.Nour.Id));
    }

    [Fact]
    public async Task Expired_chat_link_is_gone_and_links_nothing()
    {
        ChatLinkRequest link;
        await using (var scope = await f.TenantScope(f.Nour))
            link = await scope.ServiceProvider.GetRequiredService<ChatLinkService>().NewLinkUrlAsync(ChatPlatforms.Slack, "U-EXPIRED", "T1", new JsonObject());
        var token = Uri.UnescapeDataString(link.Url[(link.Url.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        try
        {
            f.Clock.Offset = TimeSpan.FromMinutes(16);
            Assert.Equal(HttpStatusCode.Gone, (await C("u01").PostAsJsonAsync("/api/v1/int/chat/link", new { token, code = link.Code, confirm = true })).StatusCode);
        }
        finally { f.Clock.Offset = TimeSpan.Zero; }
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM int.chat_link WHERE external_user_id = 'U-EXPIRED'", f.Nour.Id));
    }

    private static HttpRequestMessage SlackRequest(string body, DateTimeOffset at)
    {
        var ts = at.ToUnixTimeSeconds().ToString();
        var req = new HttpRequestMessage(HttpMethod.Post, "/hooks/slack/nour/interactivity") { Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded") };
        req.Headers.Add("X-Slack-Request-Timestamp", ts);
        req.Headers.Add("X-Slack-Signature", SlackSignature.Sign(SigningSecret, ts, body));
        return req;
    }

    [Fact]
    public async Task Approve_from_slack_as_the_linked_approver_with_replay_refused()
    {
        await Json(await C(Admin).PutAsJsonAsync("/api/v1/int/connectors/slack", new
        {
            config = new { teamId = "T1", appId = "A1" }, secrets = new { botToken = "xoxb-test", signingSecret = SigningSecret },
        }));
        f.Outbound.Responders["slack.com"] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"channel":"D1","ts":"1.2"}""") };
        var (task, handle, exc) = await PendingApprovalAsync();
        var slackUser = $"U{Guid.NewGuid():N}"[..12];
        await LinkAsync(ChatPlatforms.Slack, slackUser, handle);
        var links = await Json(await C(handle).GetAsync("/api/v1/int/chat/links/me"));
        Assert.Contains(links.GetProperty("items").EnumerateArray(), l => l.GetProperty("externalUserId").GetString() == slackUser);

        var payload = new JsonObject
        {
            ["type"] = "block_actions", ["user"] = new JsonObject { ["id"] = slackUser }, ["trigger_id"] = "tr1",
            ["container"] = new JsonObject { ["channel_id"] = "D1", ["message_ts"] = "1.2" },
            ["actions"] = new JsonArray(new JsonObject { ["action_id"] = "approve", ["value"] = $"approval|{task}" }),
        };
        var body = "payload=" + Uri.EscapeDataString(payload.ToJsonString());
        var at = DateTimeOffset.UtcNow;

        // Unsigned / badly signed / stale requests are refused before anything happens.
        var bad = SlackRequest(body, at);
        bad.Headers.Remove("X-Slack-Signature");
        bad.Headers.Add("X-Slack-Signature", "v0=00");
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Client(user: null).SendAsync(bad)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Client(user: null).SendAsync(SlackRequest(body, at.AddMinutes(-10)))).StatusCode);

        var before = f.Outbound.To("slack.com").Count;
        Assert.Equal(HttpStatusCode.OK, (await f.Client(user: null).SendAsync(SlackRequest(body, at))).StatusCode);
        Assert.Equal("approve", await ScalarText($"SELECT decision FROM wf.task WHERE number = {task[3..]} AND tenant_id = '{f.Nour.Id}'"));
        var update = f.Outbound.To("slack.com").Skip(before).Single(r => r.Url.EndsWith("chat.update", StringComparison.Ordinal));
        Assert.Contains("Approved by you", update.Body);
        Assert.Equal("1", await ScalarText($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = '{f.Nour.Id}' AND action = 'int.chat.action' AND object_id = '{task}'"));

        // The same signed request again (inside the window) is a replay.
        Assert.Equal(HttpStatusCode.Conflict, (await f.Client(user: null).SendAsync(SlackRequest(body, at))).StatusCode);

        // Another tenant's slug can't be used to reach nour's connector, and an unknown tenant is 404.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: null).SendAsync(new HttpRequestMessage(HttpMethod.Post, "/hooks/slack/nobody/interactivity"))).StatusCode);

        // Approved (single step) → ServiceNow ticket (seeded connector), then the signed status callback.
        f.Outbound.Responders["nour-dev.service-now.com"] = _ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{"result":{"sys_id":"abc123","number":"INC0099001"}}"""),
        };
        await DispatchAsync();
        var exceptionId = await ScalarText($"SELECT id FROM exc.exception WHERE code = '{exc}' AND tenant_id = '{f.Nour.Id}'");
        var status = await ScalarText($"SELECT status FROM exc.exception WHERE id = '{exceptionId}'");
        if (status == "approved")
        {
            var tickets = await Json(await C(Admin).GetAsync($"/api/v1/int/tickets?objectType=exception&objectId={exceptionId}"));
            var t = Assert.Single(tickets.GetProperty("items").EnumerateArray());
            Assert.Equal("INC0099001", t.GetProperty("externalId").GetString());
            var sn = f.Outbound.To("nour-dev.service-now.com").Last();
            Assert.DoesNotContain("Needed for the test", sn.Body); // no justification text leaves EPMS
            const string cb = """{"externalId":"INC0099001","status":"closed"}""";
            var unsigned = new HttpRequestMessage(HttpMethod.Post, "/hooks/itsm/nour/servicenow") { Content = new StringContent(cb, Encoding.UTF8, "application/json") };
            Assert.Equal(HttpStatusCode.Unauthorized, (await f.Client(user: null).SendAsync(unsigned)).StatusCode);
            var signed = new HttpRequestMessage(HttpMethod.Post, "/hooks/itsm/nour/servicenow") { Content = new StringContent(cb, Encoding.UTF8, "application/json") };
            signed.Headers.TryAddWithoutValidation(WebhookSignature.Header, WebhookSignature.Sign("dev-placeholder-servicenow-callback", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), cb));
            Assert.Equal(HttpStatusCode.NoContent, (await f.Client(user: null).SendAsync(signed)).StatusCode);
            Assert.Equal("closed", await ScalarText($"SELECT status FROM int.external_ticket WHERE external_id = 'INC0099001'"));
            Assert.True(long.Parse(await ScalarText("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Int.ExternalTicketUpdated'")) >= 1);
        }
    }

    [Fact]
    public async Task Lti_launch_redirects_to_the_tool_and_signs_a_verifiable_id_token()
    {
        await Json(await C(Admin).PutAsJsonAsync("/api/v1/int/connectors/lms_lti", new
        {
            config = new { issuer = "https://lms.test", clientId = "epms-client", deploymentId = "dep-1", loginUrl = "https://lms.test/login", launchUrl = "https://lms.test/launch" },
        }));
        var doc = (await Json(await C(Sara).GetAsync("/api/v1/lib/documents/POL-IT-0012"))).GetProperty("document").GetProperty("id").GetGuid();
        await Json(await C(Admin).PutAsJsonAsync($"/api/v1/int/lms/documents/{doc}", new { courseRef = "SEC-101", launchUrl = "https://lms.test/launch" }));
        var course = await Json(await C(Sara).GetAsync($"/api/v1/int/lms/documents/{doc}/course"));
        Assert.True(course.GetProperty("linked").GetBoolean());

        var launch = await C(Sara).GetAsync($"/api/v1/int/lti/launch/{doc}");
        Assert.Equal(HttpStatusCode.Redirect, launch.StatusCode);
        var login = launch.Headers.Location!;
        Assert.StartsWith("https://lms.test/login", login.ToString());
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(login.Query);
        Assert.Equal("epms-client", q["client_id"].ToString());

        string Authorize(string hint) => "/lti/authorize?scope=openid&response_type=id_token&response_mode=form_post&prompt=none&client_id=epms-client" +
            $"&redirect_uri={Uri.EscapeDataString("https://lms.test/launch")}&login_hint={Uri.EscapeDataString(hint)}&state=st&nonce=nonce-1";
        // Another person can't use Sara's login hint.
        Assert.Equal(HttpStatusCode.BadRequest, (await C("u05").GetAsync(Authorize("nope"))).StatusCode);
        var html = await (await C(Sara).GetAsync(Authorize(q["login_hint"].ToString()))).Content.ReadAsStringAsync();
        Assert.Contains("action=\"https://lms.test/launch\"", html);
        var tokenStart = html.IndexOf("name=\"id_token\" value=\"", StringComparison.Ordinal) + 23;
        var idToken = WebUtility.HtmlDecode(html[tokenStart..html.IndexOf('"', tokenStart)]);
        // The hint is single use.
        Assert.Equal(HttpStatusCode.BadRequest, (await C(Sara).GetAsync(Authorize(q["login_hint"].ToString()))).StatusCode);

        var jwks = new JsonWebKeySet(await (await f.Client(user: null).GetAsync("/lti/jwks")).Content.ReadAsStringAsync());
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = "https://nour.epms.test", ValidateIssuer = false, ValidAudience = "epms-client", IssuerSigningKeys = jwks.GetSigningKeys(),
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        Assert.Equal("nonce-1", result.Claims["nonce"].ToString());
        Assert.Equal("LtiResourceLinkRequest", result.Claims[LtiClaims.MessageType].ToString());
        Assert.Equal("dep-1", result.Claims[LtiClaims.DeploymentId].ToString());
    }

    private sealed class FakeSyslog : ISyslogTransport
    {
        public bool Fail { get; set; }
        public List<string> Messages { get; } = [];
        public Task SendAsync(string host, int port, bool tls, string? caPem, IReadOnlyList<byte[]> frames, CancellationToken ct)
        {
            if (Fail) throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused);
            Messages.AddRange(frames.Select(Encoding.UTF8.GetString));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Siem_ships_audit_events_in_order_and_keeps_the_cursor_on_failure()
    {
        await f.ScalarAsync($"""
            INSERT INTO kernel.feature_flag (tenant_id, key, enabled, source) VALUES ('{f.Nour.Id}', 'siem.streaming', true, 'override')
            ON CONFLICT (tenant_id, key) DO UPDATE SET enabled = true RETURNING 1
            """);
        var transport = new FakeSyslog { Fail = true };
        async Task<int> ShipAsync()
        {
            await using var scope = await f.TenantScope(f.Nour);
            return await ActivatorUtilities.CreateInstance<SiemShipJob>(scope.ServiceProvider, (ISyslogTransport)transport).ShipAsync(default);
        }
        var cursorBefore = await ScalarText($"SELECT coalesce(max(position), 0) FROM int.feed_cursor WHERE tenant_id = '{f.Nour.Id}' AND feed = 'siem'");
        Assert.Equal(0, await ShipAsync());
        Assert.Equal(cursorBefore, await ScalarText($"SELECT coalesce(max(position), 0) FROM int.feed_cursor WHERE tenant_id = '{f.Nour.Id}' AND feed = 'siem'"));
        Assert.Equal("failed", await ScalarText($"SELECT status FROM int.feed_run WHERE tenant_id = '{f.Nour.Id}' AND feed = 'siem' ORDER BY started_at DESC LIMIT 1"));

        transport.Fail = false;
        var shipped = await ShipAsync();
        Assert.True(shipped > 0);
        Assert.All(transport.Messages, m => Assert.StartsWith("<134>1 ", m[(m.IndexOf(' ') + 1)..]));
        Assert.DoesNotContain(transport.Messages, m => m.Contains("\"before\"", StringComparison.Ordinal) || m.Contains("\"after\"", StringComparison.Ordinal));
        var seqs = transport.Messages.Select(m => long.Parse(m[(m.IndexOf("seq=\"", StringComparison.Ordinal) + 5)..].Split('"')[0])).ToList();
        Assert.Equal(seqs.Order().ToList(), seqs);
        Assert.Equal(seqs[^1].ToString(), await ScalarText($"SELECT position FROM int.feed_cursor WHERE tenant_id = '{f.Nour.Id}' AND feed = 'siem'"));
    }

    [Fact]
    public async Task Cloud_connectors_are_unavailable_when_air_gapped()
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        var normal = sp.GetRequiredService<IConnectorSettingsReader>();
        Assert.NotNull(await normal.GetAsync(ConnectorKinds.Teams, default));
        var airGapped = ActivatorUtilities.CreateInstance<ConnectorService>(sp, Options.Create(new IntOptions { AirGapped = true }));
        Assert.Null(await airGapped.GetAsync(ConnectorKinds.Teams, default));
        Assert.Null(await airGapped.GetAsync(ConnectorKinds.SharePoint, default));
        Assert.NotNull(await airGapped.GetAsync(ConnectorKinds.SiemSyslog, default)); // on-prem SIEM keeps working
    }
}
