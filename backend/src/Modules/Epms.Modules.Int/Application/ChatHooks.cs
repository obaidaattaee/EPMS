using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Time;
using Epms.Modules.Int.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Epms.Modules.Int.Application;

/// <summary>Signing keys of the Bot Framework (Teams). Replaceable so tests can sign with their own key.</summary>
public interface IBotFrameworkKeys
{
    Task<IReadOnlyList<SecurityKey>> GetAsync(CancellationToken ct);
}

/// <summary>OpenID metadata → JWKS of login.botframework.com, through the outbound guard, cached for 24 hours.</summary>
internal sealed class BotFrameworkKeys(IOutboundHttp outbound, IClock clock) : IBotFrameworkKeys
{
    public const string Metadata = "https://login.botframework.com/v1/.well-known/openidconfiguration";
    private static (IReadOnlyList<SecurityKey> Keys, DateTimeOffset Until)? _cache;

    public async Task<IReadOnlyList<SecurityKey>> GetAsync(CancellationToken ct)
    {
        if (_cache is { } c && c.Until > clock.UtcNow) return c.Keys;
        using var http = await outbound.ClientAsync(ct);
        var meta = JsonNode.Parse(await http.GetStringAsync(Metadata, ct))!.AsObject();
        var jwks = new JsonWebKeySet(await http.GetStringAsync(meta["jwks_uri"]!.GetValue<string>(), ct));
        IReadOnlyList<SecurityKey> keys = [.. jwks.GetSigningKeys()];
        _cache = (keys, clock.UtcNow.AddHours(24));
        return keys;
    }
}

/// <summary>Bot Framework service-to-bot token rules: RS256 from the Bot Framework keys, issuer api.botframework.com, audience = the bot's
/// app id, not expired (5 min skew), and the serviceUrl claim equals the activity's service URL.</summary>
public static class TeamsTokenValidator
{
    public const string Issuer = "https://api.botframework.com";

    public static async Task<bool> ValidateAsync(string? authorization, string appId, string? serviceUrl, IReadOnlyList<SecurityKey> keys, DateTimeOffset now)
    {
        if (authorization is null || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(appId)) return false;
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(authorization[7..].Trim(), new TokenValidationParameters
        {
            ValidIssuer = Issuer, ValidAudience = appId, IssuerSigningKeys = keys, RequireSignedTokens = true, RequireExpirationTime = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ClockSkew = TimeSpan.FromMinutes(5),
            LifetimeValidator = (nbf, exp, _, _) => exp is { } e && e.AddMinutes(5) > now.UtcDateTime && (nbf is null || nbf.Value.AddMinutes(-5) <= now.UtcDateTime),
        });
        if (!result.IsValid) return false;
        var claimed = result.Claims.TryGetValue("serviceurl", out var su) ? su?.ToString() : result.Claims.TryGetValue("serviceUrl", out var su2) ? su2?.ToString() : null;
        return serviceUrl is null || claimed is null || string.Equals(claimed.TrimEnd('/'), serviceUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Inbound Slack events and interactivity (INT-04): signature + timestamp window + one-time use of every signed request.</summary>
internal sealed class SlackHooks(IConnectorSettingsReader connectors, SlackApi slack, ChatActions actions, ChatLinkService links, IConnectionMultiplexer redis,
    IClock clock, ILogger<SlackHooks> logger)
{
    public async Task<IResult> HandleAsync(HttpContext http, string kind, CancellationToken ct)
    {
        http.Request.EnableBuffering();
        string body;
        using (var reader = new StreamReader(http.Request.Body, Encoding.UTF8, leaveOpen: true)) body = await reader.ReadToEndAsync(ct);
        var settings = await connectors.GetAsync(ConnectorKinds.Slack, ct);
        if (settings is null) return Results.NotFound();
        var ts = http.Request.Headers["X-Slack-Request-Timestamp"].ToString();
        var sig = http.Request.Headers["X-Slack-Signature"].ToString();
        if (!SlackSignature.Verify(settings.Secret("signingSecret") ?? "", ts, sig, body, clock.UtcNow)) return Results.Unauthorized();
        // Replay protection inside the 5-minute window: a signed request is accepted once.
        var seen = $"int:slack:seen:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ts + sig)))}";
        if (!await redis.GetDatabase().StringSetAsync(seen, "1", TimeSpan.FromMinutes(10), When.NotExists)) return Results.Conflict();
        return kind == "events" ? await EventAsync(settings, body, ct) : await InteractAsync(settings, body, ct);
    }

    private async Task<IResult> EventAsync(ConnectorSettings s, string body, CancellationToken ct)
    {
        var o = JsonNode.Parse(body) as JsonObject ?? [];
        if (JsonCfg.Str(o, "type") == "url_verification") return Results.Json(new { challenge = JsonCfg.Str(o, "challenge") });
        if (o["event"] is JsonObject e && JsonCfg.Str(e, "type") is "message" or "app_mention" && e["bot_id"] is null && JsonCfg.Str(e, "user") is { } user)
        {
            var linked = await IsLinkedAsync(user, ct);
            var lang = "en";
            var text = linked ? ChatText.Get("linked", lang) : ChatText.Get("link", lang);
            var blocks = new JsonArray(new JsonObject { ["type"] = "section", ["text"] = new JsonObject { ["type"] = "mrkdwn", ["text"] = ChatCards.Escape(text) } });
            if (!linked)
            {
                var link = await links.NewLinkUrlAsync(ChatPlatforms.Slack, user, JsonCfg.Str(o, "team_id"), new JsonObject { ["channel"] = JsonCfg.Str(e, "channel") });
                blocks.Add(new JsonObject
                {
                    ["type"] = "actions",
                    ["elements"] = new JsonArray(new JsonObject { ["type"] = "button", ["url"] = link.Url, ["text"] = new JsonObject { ["type"] = "plain_text", ["text"] = ChatText.Get("link_button", lang) } }),
                });
                blocks.Add(new JsonObject { ["type"] = "section", ["text"] = new JsonObject { ["type"] = "mrkdwn", ["text"] = ChatCards.Escape(string.Format(System.Globalization.CultureInfo.InvariantCulture, ChatText.Get("link_code", lang), link.Code)) } });
            }
            try { await slack.CallAsync("chat.postMessage", s.Secret("botToken") ?? "", new JsonObject { ["channel"] = user, ["text"] = text, ["blocks"] = blocks }, ct); }
            catch (ChatSendException ex) { logger.LogWarning("Slack link message failed: {Code}", ex.Code); }
        }
        return Results.Ok();
    }

    private async Task<bool> IsLinkedAsync(string user, CancellationToken ct) => await actions.IsLinkedAsync(ChatPlatforms.Slack, user, ct);

    private async Task<IResult> InteractAsync(ConnectorSettings s, string body, CancellationToken ct)
    {
        var form = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(body);
        if (!form.TryGetValue("payload", out var raw) || JsonNode.Parse(raw.ToString()) is not JsonObject p) return Results.BadRequest();
        var user = JsonCfg.Str(p["user"] as JsonObject ?? [], "id") ?? "";
        var token = s.Secret("botToken") ?? "";
        switch (JsonCfg.Str(p, "type"))
        {
            case "block_actions":
            {
                var a = (p["actions"] as JsonArray)?.FirstOrDefault() as JsonObject;
                var action = a is null ? null : JsonCfg.Str(a, "action_id");
                if (action is null or "open") return Results.Ok();
                var parts = (JsonCfg.Str(a!, "value") ?? "").Split('|');
                if (parts.Length < 2) return Results.Ok();
                var channel = JsonCfg.Str(p["container"] as JsonObject ?? [], "channel_id") ?? JsonCfg.Str(p["channel"] as JsonObject ?? [], "id");
                var messageTs = JsonCfg.Str(p["container"] as JsonObject ?? [], "message_ts");
                if (action is "return" or "reject")
                {
                    // WF-03: a comment is required; collect it in a modal and act on submit.
                    await slack.CallAsync("views.open", token, new JsonObject
                    {
                        ["trigger_id"] = JsonCfg.Str(p, "trigger_id"),
                        ["view"] = new JsonObject
                        {
                            ["type"] = "modal", ["callback_id"] = "epms_decision",
                            ["private_metadata"] = new JsonObject { ["action"] = action, ["type"] = parts[0], ["id"] = parts[1], ["channel"] = channel, ["ts"] = messageTs }.ToJsonString(),
                            ["title"] = new JsonObject { ["type"] = "plain_text", ["text"] = ChatText.Get(action, "en") },
                            ["submit"] = new JsonObject { ["type"] = "plain_text", ["text"] = ChatText.Get(action, "en") },
                            ["blocks"] = new JsonArray(new JsonObject
                            {
                                ["type"] = "input", ["block_id"] = "comment",
                                ["label"] = new JsonObject { ["type"] = "plain_text", ["text"] = ChatText.Get("comment", "en") },
                                ["element"] = new JsonObject { ["type"] = "plain_text_input", ["action_id"] = "comment", ["multiline"] = true, ["min_length"] = 1 },
                            }),
                        },
                    }, ct);
                    return Results.Ok();
                }
                var r = await actions.RunAsync(ChatPlatforms.Slack, user, action, parts[0], parts[1], null, parts.ElementAtOrDefault(2), ct);
                await UpdateAsync(token, channel, messageTs, r, ct);
                return Results.Ok();
            }
            case "view_submission":
            {
                var view = p["view"] as JsonObject ?? [];
                var meta = JsonNode.Parse(JsonCfg.Str(view, "private_metadata") ?? "{}") as JsonObject ?? [];
                var comment = view["state"]?["values"]?["comment"]?["comment"]?["value"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(comment))
                    return Results.Json(new { response_action = "errors", errors = new Dictionary<string, string> { ["comment"] = ChatText.Get("err.comment_required", "en") } });
                var r = await actions.RunAsync(ChatPlatforms.Slack, user, JsonCfg.Str(meta, "action") ?? "", JsonCfg.Str(meta, "type") ?? "", JsonCfg.Str(meta, "id") ?? "",
                    comment, null, ct);
                await UpdateAsync(token, JsonCfg.Str(meta, "channel"), JsonCfg.Str(meta, "ts"), r, ct);
                return Results.Ok();
            }
            default:
                return Results.Ok();
        }
    }

    private async Task UpdateAsync(string token, string? channel, string? ts, ChatActionResult r, CancellationToken ct)
    {
        if (channel is null || ts is null) return;
        var card = r.Card ?? new ChatCard("", "", "en", new ChatObject(ChatObject.Other, ""), false, null, null);
        // A refusal keeps the buttons (with the reason); a success replaces them with the result.
        var blocks = r.Ok ? ChatCards.SlackBlocks(card, r.Text) : ChatCards.SlackBlocks(card);
        if (!r.Ok) blocks.Insert(1, new JsonObject { ["type"] = "context", ["elements"] = new JsonArray(new JsonObject { ["type"] = "mrkdwn", ["text"] = ChatCards.Escape(r.Text) }) });
        try { await slack.CallAsync("chat.update", token, new JsonObject { ["channel"] = channel, ["ts"] = ts, ["text"] = r.Text, ["blocks"] = blocks }, ct); }
        catch (ChatSendException e) { logger.LogWarning("Slack card update failed: {Code}", e.Code); }
    }
}

/// <summary>Inbound Teams activities (Bot Framework): JWT-verified; card submits and adaptiveCard/action invokes; unlinked users get the link card.</summary>
internal sealed class TeamsHooks(IConnectorSettingsReader connectors, IBotFrameworkKeys keys, TeamsApi teams, ChatActions actions, ChatLinkService links,
    IClock clock, ILogger<TeamsHooks> logger)
{
    public async Task<IResult> HandleAsync(HttpContext http, CancellationToken ct)
    {
        var settings = await connectors.GetAsync(ConnectorKinds.Teams, ct);
        if (settings is null) return Results.NotFound();
        JsonObject activity;
        try { activity = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) as JsonObject ?? []; }
        catch (JsonException) { return Results.BadRequest(); }
        var serviceUrl = JsonCfg.Str(activity, "serviceUrl");
        if (!await TeamsTokenValidator.ValidateAsync(http.Request.Headers.Authorization.ToString(), settings.Str("appId") ?? "", serviceUrl, await keys.GetAsync(ct), clock.UtcNow))
            return Results.Unauthorized();
        var from = activity["from"] as JsonObject ?? [];
        var user = JsonCfg.Str(from, "aadObjectId") ?? JsonCfg.Str(from, "id") ?? "";
        var conversationId = JsonCfg.Str(activity["conversation"] as JsonObject ?? [], "id") ?? "";
        var type = JsonCfg.Str(activity, "type");
        var invoke = type == "invoke" && JsonCfg.Str(activity, "name") == "adaptiveCard/action";
        var data = invoke ? activity["value"]?["action"]?["data"] as JsonObject : activity["value"] as JsonObject;

        if (!await actions.IsLinkedAsync(ChatPlatforms.Teams, user, ct))
        {
            var link = await links.NewLinkUrlAsync(ChatPlatforms.Teams, user, JsonCfg.Str(activity["channelData"]?["tenant"] as JsonObject ?? [], "id"),
                new JsonObject { ["serviceUrl"] = serviceUrl, ["conversationId"] = conversationId }, JsonCfg.Str(from, "name"));
            var card = new JsonObject
            {
                ["type"] = "AdaptiveCard", ["version"] = "1.5",
                ["body"] = new JsonArray(new JsonObject { ["type"] = "TextBlock", ["text"] = ChatText.Get("link", "en"), ["wrap"] = true },
                    new JsonObject { ["type"] = "TextBlock", ["text"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, ChatText.Get("link_code", "en"), link.Code), ["wrap"] = true }),
                ["actions"] = new JsonArray(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = ChatText.Get("link_button", "en"), ["url"] = link.Url }),
            };
            await TrySendAsync(settings, serviceUrl, conversationId, TeamsApi.CardActivity(card), null, ct);
            return invoke ? Results.Json(new { statusCode = 200, type = "application/vnd.microsoft.activity.message", value = ChatText.Get("err.not_linked", "en") }) : Results.Ok();
        }
        if (data is null || JsonCfg.Str(data, "action") is not { } action) return Results.Ok();
        var r = await actions.RunAsync(ChatPlatforms.Teams, user, action, JsonCfg.Str(data, "objectType") ?? "", JsonCfg.Str(data, "objectId") ?? "",
            JsonCfg.Str(data, "comment"), JsonCfg.Str(data, "hash"), ct);
        var baseCard = r.Card ?? new ChatCard("", "", "en", new ChatObject(ChatObject.Other, ""), false, null, null);
        var updated = r.Ok ? ChatCards.AdaptiveCard(baseCard, r.Text) : ChatCards.AdaptiveCard(baseCard);
        if (!r.Ok) (updated["body"] as JsonArray)!.Insert(1, new JsonObject { ["type"] = "TextBlock", ["text"] = r.Text, ["wrap"] = true, ["color"] = "Attention" });
        if (invoke) return Results.Json(new { statusCode = 200, type = "application/vnd.microsoft.card.adaptive", value = updated });
        await TrySendAsync(settings, serviceUrl, conversationId, TeamsApi.CardActivity(updated), JsonCfg.Str(activity, "replyToId"), ct);
        return Results.Ok();
    }

    private async Task TrySendAsync(ConnectorSettings s, string? serviceUrl, string conversationId, JsonObject activity, string? activityId, CancellationToken ct)
    {
        if (serviceUrl is null) return;
        try { await teams.SendAsync(s, serviceUrl, conversationId, activity, activityId, ct); }
        catch (Exception e) when (e is ChatSendException or HttpRequestException or OutboundBlockedException) { logger.LogWarning("Teams reply failed: {Type}", e.GetType().Name); }
    }
}
