using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Epms.Modules.Int.Domain;

/// <summary>What a chat card is about, read from the notification's deep link (NTF-05): an approval task or a document attestation.</summary>
public sealed record ChatObject(string Type, string Id)
{
    public const string Approval = "approval", Attestation = "attestation", Other = "other";

    /// <summary><c>/approvals/{taskCode}</c> → approval; attestation events on <c>/documents/{code}</c> → attestation; else a plain link.</summary>
    public static ChatObject From(string eventKey, string deepLink)
    {
        var path = Uri.TryCreate(deepLink, UriKind.Absolute, out var u) ? u.AbsolutePath : deepLink.Split('?')[0];
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0] == "approvals") return new ChatObject(Approval, Uri.UnescapeDataString(parts[1]));
        if (eventKey.StartsWith("attestation.", StringComparison.Ordinal) && parts.Length >= 2 && parts[0] == "documents")
            return new ChatObject(Attestation, Uri.UnescapeDataString(parts[1]));
        return new ChatObject(Other, "");
    }
}

/// <summary>Localised card text (EN/AR). Cards carry no content beyond the rendered title and the link (NTF-04, SDC-13).</summary>
public static class ChatText
{
    private static readonly Dictionary<string, (string En, string Ar)> Texts = new()
    {
        ["approve"] = ("Approve", "اعتماد"),
        ["return"] = ("Return", "إرجاع"),
        ["reject"] = ("Reject", "رفض"),
        ["open"] = ("Open in EPMS", "فتح في النظام"),
        ["open_to_read"] = ("Open to read", "فتح للقراءة"),
        ["acknowledge"] = ("Acknowledge", "إقرار"),
        ["comment"] = ("Comment (required to return or reject)", "تعليق (مطلوب للإرجاع أو الرفض)"),
        ["link"] = ("Link your EPMS account to act from chat.", "اربط حسابك في النظام لتتمكن من الإجراء من المحادثة."),
        ["link_button"] = ("Link account", "ربط الحساب"),
        ["link_code"] = ("Your confirmation code: {0}. Enter it on the EPMS page; the link works once, for 15 minutes.", "رمز التأكيد: {0}. أدخله في صفحة النظام؛ يعمل الرابط مرة واحدة ولمدة 15 دقيقة."),
        ["linked"] = ("Your EPMS account is linked.", "تم ربط حسابك في النظام."),
        ["done.approve"] = ("Approved by you · {0}", "اعتمدته أنت · {0}"),
        ["done.return"] = ("Returned by you · {0}", "أرجعته أنت · {0}"),
        ["done.reject"] = ("Rejected by you · {0}", "رفضته أنت · {0}"),
        ["done.acknowledge"] = ("Acknowledged by you · {0}", "أقررت به · {0}"),
        ["err.sod_violation"] = ("You can't approve your own change.", "لا يمكنك اعتماد تغيير أجريته بنفسك."),
        ["err.comment_required"] = ("A comment is required to return or reject.", "التعليق مطلوب للإرجاع أو الرفض."),
        ["err.not_linked"] = ("Link your account first.", "اربط حسابك أولًا."),
        ["err.forbidden"] = ("You can't do this from chat. Open EPMS instead.", "لا يمكنك تنفيذ ذلك من المحادثة. افتح النظام."),
        ["err.already_decided"] = ("This task was already decided.", "تم البت في هذه المهمة مسبقًا."),
        ["err.read_proof_not_met"] = ("This document must be read in EPMS first.", "يجب قراءة هذه الوثيقة في النظام أولًا."),
        ["err.failed"] = ("That didn't work. Open EPMS to finish.", "لم تنجح العملية. افتح النظام لإكمالها."),
    };

    public static string Get(string key, string lang, params object[] args)
    {
        var (en, ar) = Texts.TryGetValue(key, out var t) ? t : Texts["err.failed"];
        var s = lang == "ar" ? ar : en;
        return args.Length == 0 ? s : string.Format(CultureInfo.InvariantCulture, s, args);
    }

    public static string Error(string code, string lang) => Texts.ContainsKey("err." + code) ? Get("err." + code, lang) : Get("err.failed", lang);
}

/// <summary>A card to send: title and link always; actions only for approvals, and for attestations that need no reading in EPMS.</summary>
public sealed record ChatCard(string Title, string DeepLink, string Language, ChatObject Object, bool CanAcknowledge, string? Statement, string? StatementHash);

/// <summary>Slack Block Kit and Teams Adaptive Card builders (pure, tested).</summary>
public static class ChatCards
{
    public static JsonArray SlackBlocks(ChatCard c, string? result = null)
    {
        var blocks = new JsonArray
        {
            new JsonObject { ["type"] = "section", ["text"] = new JsonObject { ["type"] = "mrkdwn", ["text"] = $"*{Escape(c.Title)}*" } },
        };
        if (c.Statement is { Length: > 0 } st && c.CanAcknowledge)
            blocks.Add(new JsonObject { ["type"] = "context", ["elements"] = new JsonArray(new JsonObject { ["type"] = "plain_text", ["text"] = st }) });
        if (result is not null)
        {
            blocks.Add(new JsonObject { ["type"] = "context", ["elements"] = new JsonArray(new JsonObject { ["type"] = "mrkdwn", ["text"] = Escape(result) }) });
            blocks.Add(new JsonObject { ["type"] = "actions", ["elements"] = new JsonArray(LinkButton(c, "open")) });
            return blocks;
        }
        var actions = new JsonArray();
        var value = $"{c.Object.Type}|{c.Object.Id}";
        if (c.Object.Type == ChatObject.Approval)
        {
            actions.Add(Button("approve", value, c.Language, "primary"));
            actions.Add(Button("return", value, c.Language, null));
            actions.Add(Button("reject", value, c.Language, "danger"));
            actions.Add(LinkButton(c, "open"));
        }
        else if (c.Object.Type == ChatObject.Attestation)
        {
            if (c.CanAcknowledge) actions.Add(Button("acknowledge", $"{value}|{c.StatementHash}", c.Language, "primary"));
            actions.Add(LinkButton(c, c.CanAcknowledge ? "open" : "open_to_read"));
        }
        else actions.Add(LinkButton(c, "open"));
        blocks.Add(new JsonObject { ["type"] = "actions", ["elements"] = actions });
        return blocks;
    }

    private static JsonObject Button(string action, string value, string lang, string? style)
    {
        var b = new JsonObject
        {
            ["type"] = "button", ["action_id"] = action, ["value"] = value,
            ["text"] = new JsonObject { ["type"] = "plain_text", ["text"] = ChatText.Get(action, lang) },
        };
        if (style is not null) b["style"] = style;
        return b;
    }

    private static JsonObject LinkButton(ChatCard c, string key) => new()
    {
        ["type"] = "button", ["action_id"] = "open", ["url"] = c.DeepLink,
        ["text"] = new JsonObject { ["type"] = "plain_text", ["text"] = ChatText.Get(key, c.Language) },
    };

    /// <summary>Slack mrkdwn escaping (&amp;, &lt;, &gt;) so a title can't inject links or mentions.</summary>
    public static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Adaptive Card 1.5; Arabic cards set <c>rtl</c> (Teams renders them right to left).</summary>
    public static JsonObject AdaptiveCard(ChatCard c, string? result = null)
    {
        var body = new JsonArray { new JsonObject { ["type"] = "TextBlock", ["text"] = c.Title, ["weight"] = "Bolder", ["wrap"] = true } };
        if (c.Statement is { Length: > 0 } st && c.CanAcknowledge && result is null)
            body.Add(new JsonObject { ["type"] = "TextBlock", ["text"] = st, ["wrap"] = true, ["isSubtle"] = true });
        var actions = new JsonArray();
        if (result is not null) body.Add(new JsonObject { ["type"] = "TextBlock", ["text"] = result, ["wrap"] = true, ["color"] = "Good" });
        else if (c.Object.Type == ChatObject.Approval)
        {
            body.Add(new JsonObject
            {
                ["type"] = "Input.Text", ["id"] = "comment", ["isMultiline"] = true, ["placeholder"] = ChatText.Get("comment", c.Language),
            });
            foreach (var a in new[] { "approve", "return", "reject" })
                actions.Add(new JsonObject
                {
                    ["type"] = "Action.Submit", ["title"] = ChatText.Get(a, c.Language),
                    ["data"] = new JsonObject { ["action"] = a, ["objectType"] = c.Object.Type, ["objectId"] = c.Object.Id },
                });
        }
        else if (c.Object.Type == ChatObject.Attestation && c.CanAcknowledge)
            actions.Add(new JsonObject
            {
                ["type"] = "Action.Submit", ["title"] = ChatText.Get("acknowledge", c.Language),
                ["data"] = new JsonObject { ["action"] = "acknowledge", ["objectType"] = c.Object.Type, ["objectId"] = c.Object.Id, ["hash"] = c.StatementHash },
            });
        var openKey = c.Object.Type == ChatObject.Attestation && !c.CanAcknowledge && result is null ? "open_to_read" : "open";
        actions.Add(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = ChatText.Get(openKey, c.Language), ["url"] = c.DeepLink });
        var card = new JsonObject
        {
            ["type"] = "AdaptiveCard", ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json", ["version"] = "1.5",
            ["body"] = body, ["actions"] = actions,
        };
        if (c.Language == "ar") card["rtl"] = true;
        return card;
    }
}

/// <summary>
/// Slack request signing (v0): <c>X-Slack-Signature = v0=hex(HMAC_SHA256(signing secret, "v0:" + timestamp + ":" + raw body))</c>, and the
/// timestamp must be within 5 minutes (replay protection).
/// </summary>
public static class SlackSignature
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    public static string Sign(string secret, string timestamp, string body) =>
        "v0=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"v0:{timestamp}:{body}")));

    public static bool Verify(string secret, string? timestamp, string? signature, string body, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(secret) || timestamp is null || signature is null) return false;
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var ts)) return false;
        if (Math.Abs(now.ToUnixTimeSeconds() - ts) > Window.TotalSeconds) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(secret, timestamp, body)), Encoding.ASCII.GetBytes(signature));
    }
}
