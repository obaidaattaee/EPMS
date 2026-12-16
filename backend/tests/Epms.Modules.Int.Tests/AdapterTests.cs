using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;
using Epms.Modules.Rpt.Contracts;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Epms.Modules.Int.Tests;

/// <summary>M20 adapters: Slack and Teams request verification, chat cards, syslog framing, LTI claims, ITSM and BI payloads.</summary>
public sealed class AdapterTests
{
    // ── Slack signing (v0) ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Slack_signature_verifies_and_rejects_tampering_and_old_timestamps()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_766_000_000);
        const string body = "payload=%7B%22type%22%3A%22block_actions%22%7D";
        var ts = now.ToUnixTimeSeconds().ToString();
        var sig = SlackSignature.Sign("secret", ts, body);
        Assert.StartsWith("v0=", sig);
        Assert.True(SlackSignature.Verify("secret", ts, sig, body, now));
        Assert.True(SlackSignature.Verify("secret", ts, sig, body, now.AddMinutes(4)));
        Assert.False(SlackSignature.Verify("secret", ts, sig, body, now.AddMinutes(6)), "replay outside the 5-minute window");
        Assert.False(SlackSignature.Verify("other", ts, sig, body, now));
        Assert.False(SlackSignature.Verify("secret", ts, sig, body + "x", now));
        Assert.False(SlackSignature.Verify("secret", null, sig, body, now));
        Assert.False(SlackSignature.Verify("", ts, sig, body, now));
        // Slack's documented example (api.slack.com/authentication/verifying-requests-from-slack).
        Assert.Equal("v0=a2114d57b48eac39b9ad189dd8316235a7b4a8d21a10bd27519666489c69b503",
            SlackSignature.Sign("8f742231b10e8888abcd99yyyzzz85a5", "1531420618",
                "token=xyzz0WbapA4vBCDEFasx0q6G&team_id=T1DC2JH3J&team_domain=testteamnow&channel_id=G8PSS9T3V&channel_name=foobar&user_id=U2CERLKJA&user_name=roadrunner&command=%2Fwebhook-collect&text=&response_url=https%3A%2F%2Fhooks.slack.com%2Fcommands%2FT1DC2JH3J%2F397700885554%2F96rGlfmibIGlgcZRskXaIFfN&trigger_id=398738663015.47445629121.803a0bc887a14d10d2c447fce8b6703c"));
    }

    // ── Teams (Bot Framework JWT) ───────────────────────────────────────────────────────────────────────────────

    private static readonly System.Text.Json.JsonSerializerOptions Raw = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly RSA Key = RSA.Create(2048);
    private static readonly RsaSecurityKey Signing = new(Key) { KeyId = "test-kid" };

    private static string Token(string issuer = TeamsTokenValidator.Issuer, string audience = "app-1", DateTime? expires = null, string serviceUrl = "https://smba.trafficmanager.net/emea/",
        SecurityKey? key = null) =>
        "Bearer " + new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience, Expires = expires ?? DateTime.UtcNow.AddMinutes(30), NotBefore = DateTime.UtcNow.AddMinutes(-60),
            IssuedAt = DateTime.UtcNow.AddMinutes(-60),
            Claims = new Dictionary<string, object> { ["serviceurl"] = serviceUrl },
            SigningCredentials = new SigningCredentials(key ?? Signing, SecurityAlgorithms.RsaSha256),
        });

    [Fact]
    public async Task Teams_token_must_be_signed_issued_for_this_bot_and_current()
    {
        IReadOnlyList<SecurityKey> keys = [Signing];
        var now = DateTimeOffset.UtcNow;
        const string url = "https://smba.trafficmanager.net/emea/";
        Assert.True(await TeamsTokenValidator.ValidateAsync(Token(), "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync(Token(audience: "app-2"), "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync(Token(issuer: "https://evil.example"), "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync(Token(expires: DateTime.UtcNow.AddMinutes(-30)), "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync(Token(key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-kid" }), "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync(Token(serviceUrl: "https://attacker.example/"), "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync(null, "app-1", url, keys, now));
        Assert.False(await TeamsTokenValidator.ValidateAsync("Basic abc", "app-1", url, keys, now));
    }

    // ── Chat cards ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("approval.assigned", "https://nour.epms.app/approvals/WT-2301", "approval", "WT-2301")]
    [InlineData("attestation.reminder", "https://nour.epms.app/documents/POL-IT-0012", "attestation", "POL-IT-0012")]
    [InlineData("document.published", "https://nour.epms.app/documents/POL-IT-0012", "other", "")]
    [InlineData("exception.expiring", "https://nour.epms.app/exceptions/EXC-0042", "other", "")]
    public void Card_object_comes_from_the_deep_link(string evt, string link, string type, string id)
    {
        var o = ChatObject.From(evt, link);
        Assert.Equal(type, o.Type);
        Assert.Equal(id, o.Id);
    }

    private static ChatCard Card(string type, bool ack = false, string lang = "en") =>
        new("POL-IT-0012 · Acceptable Use Policy", "https://nour.epms.app/approvals/WT-1", lang, new ChatObject(type, "WT-1"), ack, ack ? "I have read and accept." : null,
            ack ? "abc" : null);

    [Fact]
    public void Approval_cards_carry_decisions_and_the_link_only()
    {
        var slack = ChatCards.SlackBlocks(Card(ChatObject.Approval)).ToJsonString();
        foreach (var a in new[] { "\"approve\"", "\"return\"", "\"reject\"" }) Assert.Contains(a, slack);
        Assert.Contains("https://nour.epms.app/approvals/WT-1", slack);
        var teams = ChatCards.AdaptiveCard(Card(ChatObject.Approval));
        Assert.Equal(3, teams["actions"]!.AsArray().Count(a => a!["type"]!.GetValue<string>() == "Action.Submit"));
        Assert.Contains(teams["body"]!.AsArray(), b => b!["id"]?.GetValue<string>() == "comment");
        Assert.Null(teams["rtl"]);
        // Only the title and the link: no other text block than the title and the comment input.
        Assert.Single(teams["body"]!.AsArray(), b => b!["type"]!.GetValue<string>() == "TextBlock");
    }

    [Fact]
    public void Attestation_cards_offer_acknowledge_only_without_read_proof()
    {
        var withProof = ChatCards.SlackBlocks(Card(ChatObject.Attestation, ack: false)).ToJsonString();
        Assert.DoesNotContain("\"acknowledge\"", withProof);
        Assert.Contains("Open to read", withProof);
        var none = ChatCards.SlackBlocks(Card(ChatObject.Attestation, ack: true)).ToJsonString();
        Assert.Contains("\"acknowledge\"", none);
        Assert.Contains("I have read and accept.", none);
        var teams = ChatCards.AdaptiveCard(Card(ChatObject.Attestation, ack: false));
        Assert.DoesNotContain(teams["actions"]!.AsArray(), a => a!["type"]!.GetValue<string>() == "Action.Submit");
    }

    [Fact]
    public void Arabic_cards_are_right_to_left_and_results_replace_the_buttons()
    {
        var ar = ChatCards.AdaptiveCard(Card(ChatObject.Approval, lang: "ar"));
        Assert.True(ar["rtl"]!.GetValue<bool>());
        Assert.Contains("اعتماد", ar.ToJsonString(Raw));
        var done = ChatCards.SlackBlocks(Card(ChatObject.Approval), ChatText.Get("done.approve", "en", "10:42")).ToJsonString(Raw);
        Assert.Contains("Approved by you · 10:42", done);
        Assert.DoesNotContain("\"approve\"", done);
        Assert.Equal("You can't approve your own change.", ChatText.Error("sod_violation", "en"));
    }

    [Fact]
    public void Slack_titles_are_escaped()
    {
        var blocks = ChatCards.SlackBlocks(Card(ChatObject.Other) with { Title = "<!channel> & <https://x|y>" }).ToJsonString(Raw);
        Assert.Contains("&lt;!channel&gt; &amp; &lt;https://x|y&gt;", blocks);
    }

    // ── Syslog (RFC 5424 / 6587) ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Syslog_messages_are_rfc5424_with_json_and_octet_counted()
    {
        var e = new SiemEvent(42, Guid.Parse("018f0000-0000-7000-8000-000000000001"), new DateTimeOffset(2026, 12, 16, 9, 30, 0, TimeSpan.Zero), "u-1", "user",
            "doc.published", "document", "POL-1", "abc123", "10.0.0.1", null);
        var msg = SyslogFormatter.Message(e, "nour", "epms-api");
        Assert.StartsWith("<134>1 2026-12-16T09:30:00.000000Z epms-api epms - doc.published [epms@32473 tenant=\"nour\" seq=\"42\"] {", msg);
        var json = JsonNode.Parse(msg[msg.IndexOf('{')..])!.AsObject();
        Assert.Equal("nour", json["tenant"]!.GetValue<string>());
        Assert.Equal("abc123", json["hash"]!.GetValue<string>());
        Assert.Null(json["before"]);
        Assert.Null(json["after"]);
        var frame = SyslogFormatter.Frame(msg);
        var text = Encoding.UTF8.GetString(frame);
        var space = text.IndexOf(' ');
        Assert.Equal(Encoding.UTF8.GetByteCount(msg), int.Parse(text[..space]));
        Assert.Equal("a\\]b\\\"c", SyslogFormatter.SdEscape("a]b\"c"));
        Assert.Equal("-", SyslogFormatter.Token(" "));
    }

    // ── LTI 1.3 ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Lti_launch_claims_are_a_resource_link_request_for_a_learner()
    {
        var c = LtiClaims.For(new LtiClaims.Launch("https://nour.epms.app", "client-1", "dep-1", "u-1", "n-1", "https://lms.example/launch", Guid.Empty,
            "POL-1", "COURSE-9", "ar", "https://nour.epms.app/documents/POL-1"));
        Assert.Equal("LtiResourceLinkRequest", c[LtiClaims.MessageType]);
        Assert.Equal("1.3.0", c[LtiClaims.Version]);
        Assert.Equal("dep-1", c[LtiClaims.DeploymentId]);
        Assert.Equal("client-1", c["aud"]);
        Assert.Equal("n-1", c["nonce"]);
        Assert.Contains(LtiClaims.LearnerRole, (string[])c[LtiClaims.Roles]);
        Assert.False(c.ContainsKey("email"));
        Assert.False(c.ContainsKey("name"));
    }

    [Fact]
    public void Lti_form_post_encodes_values()
    {
        var html = LtiService.FormPost("https://lms.example/launch?a=1&b=2", new Dictionary<string, string> { ["id_token"] = "x\"><script>", ["state"] = "s" });
        Assert.Contains("action=\"https://lms.example/launch?a=1&amp;b=2\"", html);
        Assert.DoesNotContain("<script>", html);
    }

    // ── ITSM ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Case_tickets_never_carry_the_reporter()
    {
        var t = ItsmPayloads.ForCase(Guid.NewGuid(), new Dictionary<string, string?>
        {
            ["reference"] = "CASE-0007", ["category"] = "Harassment", ["reporter_name"] = "Secret Person", ["reporterEmail"] = "x@y.z", ["status"] = "triage",
        }, "https://nour.epms.app/cases/1");
        Assert.Equal("EPMS violation case CASE-0007", t.Summary);
        Assert.Contains("category: Harassment", t.Description);
        Assert.DoesNotContain("Secret Person", t.Description);
        Assert.DoesNotContain("x@y.z", t.Description);
        var jira = ItsmPayloads.Jira(t, "SEC", null);
        Assert.Equal("SEC", jira["fields"]!["project"]!["key"]!.GetValue<string>());
        Assert.Equal("Task", jira["fields"]!["issuetype"]!["name"]!.GetValue<string>());
        Assert.Equal("doc", jira["fields"]!["description"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void Exception_tickets_hold_ids_dates_and_the_link()
    {
        var t = ItsmPayloads.ForException("EXC-0042", "medium", new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), "https://nour.epms.app/exceptions/EXC-0042");
        var sn = ItsmPayloads.ServiceNow(t);
        Assert.Equal("EXC-0042", sn["correlation_id"]!.GetValue<string>());
        Assert.Contains("2026-06-30", sn["description"]!.GetValue<string>());
    }

    // ── BI feed ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Bi_csv_is_formula_safe_and_the_manifest_has_hashes()
    {
        var r = new DatasetResult("documents", "department", ["documents", "published"],
            [new Dictionary<string, object?> { ["department"] = "=HYPERLINK(\"x\")", ["documents"] = 12, ["published"] = 10.5m }], false);
        var csv = BiFeedFiles.Csv(r);
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("department,documents,published", lines[0]);
        Assert.StartsWith("\"'=HYPERLINK", lines[1]);
        Assert.EndsWith(",12,10.5", lines[1]);
        var content = Encoding.UTF8.GetBytes(csv);
        var m = BiFeedFiles.Manifest("nour", DateTimeOffset.UnixEpoch, [("documents", "documents-20261216.csv", 1, content)]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), m["files"]![0]!["sha256"]!.GetValue<string>());
        Assert.Equal(1, m["files"]![0]!["rows"]!.GetValue<int>());
    }

    [Fact]
    public void Import_sheet_keeps_source_metadata_and_is_formula_safe()
    {
        var csv = DocImportSheet.Csv([new SourceFile("=evil.docx", "https://x", "Huda", new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), "/Policies", "https://sp/x.docx",
            new Dictionary<string, string?> { ["Title"] = "Travel policy" }, false)],
            new DocImportRequest(null, null, "POL", "finance", "FIN", "owner@nour.example", null, new() { ["title_en"] = "Title" }));
        var row = csv.Split(Environment.NewLine)[1];
        Assert.StartsWith("Travel policy,POL,finance,FIN,owner@nour.example,internal,'=evil.docx,", row);
        Assert.Contains("source_url=https://sp/x.docx", row);
        Assert.Contains("source_author=Huda", row);
        Assert.Contains("source_modified=2026-03-01", row);
    }
}
