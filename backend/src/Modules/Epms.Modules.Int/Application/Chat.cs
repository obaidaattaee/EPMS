using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Epms.Modules.Int.Application;

/// <summary>Runs work as a given user in a fresh tenant scope: their permissions, SoD and language apply (chat actions, BI feed).</summary>
internal sealed class IntRunAs(ITenantScopeFactory scopes, ITenantContext tenant)
{
    public async Task<(bool Ok, T? Result)> ExecuteAsync<T>(Guid userId, string authMethod, Func<IServiceProvider, ResolvedPrincipal, Task<T>> work, CancellationToken ct)
    {
        await using var scope = await scopes.CreateAsync(tenant.TenantId, authMethod, ct);
        var sp = scope.ServiceProvider;
        var subject = new PrincipalRef(PrincipalRefKind.UserId, userId.ToString());
        var principal = await sp.GetRequiredService<IPrincipalResolver>().ResolveAsync(subject, ct);
        if (principal is null || principal.Status != "active") return (false, default);
        sp.GetRequiredService<CurrentUser>().SignIn(principal, new IdentityClaim(subject, tenant.Tenant?.Slug, authMethod));
        return (true, await work(sp, principal));
    }
}

/// <summary>Opens a tenant scope for an inbound hook named by slug (<c>/hooks/…/{tenant}/…</c>; /hooks is tenantless in the kernel).</summary>
internal static class HookScope
{
    public static async Task<AsyncServiceScope?> OpenAsync(IServiceProvider root, string slug, string actor, CancellationToken ct)
    {
        var t = await root.GetRequiredService<ITenantDirectoryReader>().FindBySlugAsync(slug, ct);
        if (t is null || t.Status is not ("active" or "trial")) return null;
        return await root.GetRequiredService<ITenantScopeFactory>().CreateAsync(t.Id, actor, ct);
    }
}

public sealed record ChatLinkToken(Guid TenantId, string Platform, string ExternalUserId, string? TeamId, string ConversationRef, string? DisplayName = null,
    string Code = "", DateTimeOffset ExpiresAt = default, int Attempts = 0);

/// <summary>What the link page shows before the person confirms: whose chat account this is.</summary>
public sealed record ChatLinkPreview(string Platform, string? Workspace, string? DisplayName, string ExternalUserId, DateTimeOffset ExpiresAt);

public sealed record ChatLinkRequest(string Url, string Code);

public sealed record ChatLinkDto(string Platform, string ExternalUserId, DateTimeOffset LinkedAt);

/// <summary>
/// Chat account linking (INT-04, security review D-M20-12). The bot sends the unlinked chat user a one-time link (15 minutes) and a 6-digit
/// code shown only in the chat app. The EPMS page shows whose chat account it is (platform, workspace, display name) and links only after the
/// signed-in person types the code and confirms; nothing happens on page load. A used or expired token answers 410, a wrong code 422 (five
/// wrong codes burn the token). The person is told by e-mail and in-app, with the unlink action on their profile.
/// </summary>
internal sealed class ChatLinkService(IntDbContext db, IConnectionMultiplexer redis, ITenantContext tenant, IntAccess access, IUnitOfWork uow,
    IAuditWriter audit, IClock clock, IOptions<IntOptions> options, Epms.Kernel.Notifications.INotifier notifier)
{
    public const int MaxAttempts = 5;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private static string Key(string token) => $"int:chatlink:{Convert.ToHexStringLower(Credentials.Hash(token))}";
    private static string AttemptsKey(string token) => $"int:chatlink-attempts:{Convert.ToHexStringLower(Credentials.Hash(token))}";

    public async Task<ChatLinkRequest> NewLinkUrlAsync(string platform, string externalUserId, string? teamId, JsonObject conversationRef, string? displayName = null)
    {
        var token = Credentials.NewSecret("cl_", 24);
        var code = System.Security.Cryptography.RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var value = JsonSerializer.Serialize(new ChatLinkToken(tenant.TenantId, platform, externalUserId, teamId, conversationRef.ToJsonString(),
            displayName?.Length > 120 ? displayName[..120] : displayName, code, clock.UtcNow + Lifetime));
        await redis.GetDatabase().StringSetAsync(Key(token), value, Lifetime);
        return new ChatLinkRequest($"{options.Value.WebFor(tenant.Tenant!.Slug)}/link-chat?token={Uri.EscapeDataString(token)}", code);
    }

    private async Task<ChatLinkToken> ReadAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200) throw new EpmsProblemException(410, "chat_link_invalid");
        var raw = await redis.GetDatabase().StringGetAsync(Key(token));
        var t = raw.IsNullOrEmpty ? null : JsonSerializer.Deserialize<ChatLinkToken>(raw.ToString());
        if (t is null || t.TenantId != tenant.TenantId || t.ExpiresAt <= clock.UtcNow) throw new EpmsProblemException(410, "chat_link_invalid");
        return t;
    }

    /// <summary>Read-only: shows the chat identity behind the link. Never links.</summary>
    public async Task<ChatLinkPreview> PreviewAsync(string? token, CancellationToken ct)
    {
        _ = access.Me;
        var t = await ReadAsync(token);
        return new ChatLinkPreview(t.Platform, t.TeamId, t.DisplayName, t.ExternalUserId, t.ExpiresAt);
    }

    public async Task<ChatLinkDto> LinkAsync(string? token, string? code, bool confirm, CancellationToken ct)
    {
        var me = access.Me;
        if (!confirm) throw new EpmsProblemException(422, "chat_link_unconfirmed");
        var t = await ReadAsync(token);
        var dbv = redis.GetDatabase();
        if ((long?)await dbv.StringGetAsync(AttemptsKey(token!)) >= MaxAttempts) throw new EpmsProblemException(410, "chat_link_invalid");
        if (string.IsNullOrEmpty(code) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(code.Trim()), System.Text.Encoding.ASCII.GetBytes(t.Code)))
        {
            // Atomic: wrong codes are counted with INCR on a separate key that expires with the token; the fifth burns the token.
            var attempts = await dbv.StringIncrementAsync(AttemptsKey(token!));
            if (attempts == 1) await dbv.KeyExpireAsync(AttemptsKey(token!), t.ExpiresAt - clock.UtcNow);
            if (attempts >= MaxAttempts) await dbv.KeyDeleteAsync([Key(token!), AttemptsKey(token!)]);
            throw new EpmsProblemException(422, "chat_link_code_invalid");
        }
        // Single use: whoever deletes the key first links; a replay finds nothing.
        if (!await dbv.KeyDeleteAsync(Key(token!))) throw new EpmsProblemException(410, "chat_link_invalid");
        await dbv.KeyDeleteAsync(AttemptsKey(token!));
        var now = clock.UtcNow;
        await uow.ExecuteAsync(async c =>
        {
            // A chat identity belongs to one person, and a person has one identity per platform.
            await db.ChatLinks.Where(l => l.Platform == t.Platform && (l.UserId == me || l.ExternalUserId == t.ExternalUserId)).ExecuteDeleteAsync(c);
            db.ChatLinks.Add(new ChatLink
            {
                Platform = t.Platform, ExternalUserId = t.ExternalUserId, UserId = me, ExternalTeamId = t.TeamId, ConversationRef = t.ConversationRef, LinkedAt = now,
            });
            audit.Record("int.chat.linked", "int.chat_link", me.ToString(), after: new { t.Platform, t.ExternalUserId, t.TeamId });
            await notifier.RaiseAsync(new Epms.Kernel.Notifications.NotificationRequest(IntNotifications.ChatLinked, [me],
                new Epms.Kernel.Notifications.NotificationObject(IntNotifications.ProfileObject, me.ToString()),
                new Dictionary<string, string> { ["platform"] = t.Platform == ChatPlatforms.Teams ? "Microsoft Teams" : "Slack", ["chat.name"] = t.DisplayName ?? t.ExternalUserId }), c);
        }, ct);
        return new ChatLinkDto(t.Platform, t.ExternalUserId, now);
    }

    public async Task<IReadOnlyList<ChatLinkDto>> MineAsync(CancellationToken ct)
    {
        var me = access.Me;
        return await db.ChatLinks.AsNoTracking().Where(l => l.UserId == me).Select(l => new ChatLinkDto(l.Platform, l.ExternalUserId, l.LinkedAt)).ToListAsync(ct);
    }

    public async Task UnlinkAsync(string platform, CancellationToken ct)
    {
        var me = access.Me;
        await uow.ExecuteAsync(async c =>
        {
            if (await db.ChatLinks.Where(l => l.UserId == me && l.Platform == platform).ExecuteDeleteAsync(c) > 0)
                audit.Record("int.chat.unlinked", "int.chat_link", me.ToString(), before: new { platform });
        }, ct);
    }
}

/// <summary>Slack Web API (bot token) through the outbound guard.</summary>
internal sealed class SlackApi(IOutboundHttp outbound)
{
    public const string Base = "https://slack.com/api/";

    public async Task<JsonObject> CallAsync(string method, string botToken, JsonObject body, CancellationToken ct)
    {
        using var http = await outbound.ClientAsync(ct);
        using var req = new HttpRequestMessage(HttpMethod.Post, Base + method) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", botToken);
        using var res = await http.SendAsync(req, ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        var o = (string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject) ?? [];
        if (!res.IsSuccessStatusCode || o["ok"]?.GetValue<bool>() != true) throw new ChatSendException(o["error"]?.GetValue<string>() ?? $"http_{(int)res.StatusCode}");
        return o;
    }
}

/// <summary>Bot Framework connector API (Teams): app token from Entra ID, then activities to the conversation's service URL.</summary>
internal sealed class TeamsApi(IOutboundHttp outbound, IClock clock, ITenantContext tenant)
{
    /// <summary>Cache key: tenant, app id and a hash of the app password, so tenants (or a rotated password) never share a token.</summary>
    internal static string CacheKey(Guid tenantId, string appId, string? secret) =>
        $"{tenantId:N}:{appId}:{Convert.ToHexStringLower(Credentials.Hash(secret ?? ""))[..16]}";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> Tokens = new();
    public const string LoginUrl = "https://login.microsoftonline.com/botframework.com/oauth2/v2.0/token";

    public async Task<string> TokenAsync(ConnectorSettings s, CancellationToken ct)
    {
        var appId = s.Str("appId") ?? throw new ChatSendException("not_configured");
        var key = CacheKey(tenant.TenantId, appId, s.Secret("appPassword"));
        if (Tokens.TryGetValue(key, out var hit) && hit.Until > clock.UtcNow.AddMinutes(2)) return hit.Token;
        using var http = await outbound.ClientAsync(ct);
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = appId, ["client_secret"] = s.Secret("appPassword") ?? "",
            ["scope"] = "https://api.botframework.com/.default",
        });
        using var res = await http.PostAsync(LoginUrl, form, ct);
        if (!res.IsSuccessStatusCode) throw new ChatSendException($"token_http_{(int)res.StatusCode}");
        var o = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!.AsObject();
        var token = o["access_token"]!.GetValue<string>();
        var expires = o["expires_in"] is { } e ? int.Parse(e.ToString(), CultureInfo.InvariantCulture) : 3600;
        Tokens[key] = (token, clock.UtcNow.AddSeconds(expires));
        return token;
    }

    /// <summary>Sends (activityId null) or updates an activity; returns the activity id.</summary>
    public async Task<string?> SendAsync(ConnectorSettings s, string serviceUrl, string conversationId, JsonObject activity, string? activityId, CancellationToken ct)
    {
        var token = await TokenAsync(s, ct);
        using var http = await outbound.ClientAsync(ct);
        var url = $"{serviceUrl.TrimEnd('/')}/v3/conversations/{Uri.EscapeDataString(conversationId)}/activities" + (activityId is null ? "" : "/" + Uri.EscapeDataString(activityId));
        using var req = new HttpRequestMessage(activityId is null ? HttpMethod.Post : HttpMethod.Put, url)
        {
            Content = new StringContent(activity.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new ChatSendException($"http_{(int)res.StatusCode}");
        var body = await res.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(body) ? activityId : (JsonNode.Parse(body) as JsonObject)?["id"]?.GetValue<string>() ?? activityId;
    }

    public static JsonObject CardActivity(JsonObject card) => new()
    {
        ["type"] = "message",
        ["attachments"] = new JsonArray(new JsonObject { ["contentType"] = "application/vnd.microsoft.card.adaptive", ["content"] = card }),
    };
}

public sealed class ChatSendException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Builds the card for one recipient: the object from the deep link, and for attestations the recipient's own request (as them).</summary>
internal sealed class ChatCardFactory(IntRunAs runAs, IDocumentCatalogue docs)
{
    public async Task<ChatCard> BuildAsync(RenderedMessage m, Guid userId, CancellationToken ct)
    {
        var obj = ChatObject.From(m.EventKey, m.DeepLink);
        if (obj.Type != ChatObject.Attestation) return new ChatCard(m.Title, m.DeepLink, m.Language, obj, false, null, null);
        var doc = await docs.GetByCodeAsync(obj.Id, ct);
        if (doc is null) return new ChatCard(m.Title, m.DeepLink, m.Language, new ChatObject(ChatObject.Other, ""), false, null, null);
        var (_, att) = await runAs.ExecuteAsync(userId, "chat", (sp, _) => sp.GetRequiredService<IChannelAttestation>().ForDocumentAsync(doc.Id, ct), ct);
        if (att is null) return new ChatCard(m.Title, m.DeepLink, m.Language, new ChatObject(ChatObject.Other, ""), false, null, null);
        var st = att.Statements.FirstOrDefault(s => s.Language == m.Language) ?? att.Statements.FirstOrDefault();
        return new ChatCard(m.Title, m.DeepLink, m.Language, new ChatObject(ChatObject.Attestation, att.Id.ToString()), att.CanAcknowledge && st is not null,
            st?.Text, st?.Hash);
    }
}

/// <summary>
/// The Slack and Teams channels of M07's router (NTF-01): enabled while the connector is connected; delivered only to linked people;
/// idempotent per delivery id (int.chat_message); failures are reported, never thrown.
/// </summary>
internal abstract class ChatChannelBase(IntDbContext db, IConnectorSettingsReader connectors, ChatCardFactory cards, IUnitOfWork uow, IClock clock,
    ILogger logger) : INotificationChannel
{
    public abstract string Key { get; }
    protected abstract string Kind { get; }

    public async Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct) => await connectors.GetAsync(Kind, ct) is not null;

    public async Task<ChannelSendResult> SendAsync(Guid deliveryId, RenderedMessage message, NotificationRecipient recipient, CancellationToken ct)
    {
        try
        {
            var settings = await connectors.GetAsync(Kind, ct);
            if (settings is null) return new ChannelSendResult(false, null, "not_connected", true);
            var existing = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(x => x.Platform == Key && x.NotificationDelivery == deliveryId, ct);
            if (existing is { Status: "sent" }) return new ChannelSendResult(true, existing.ExternalMessageId);
            var link = await db.ChatLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Platform == Key && l.UserId == recipient.UserId, ct);
            if (link is null) return new ChannelSendResult(false, null, "not_linked", true);
            var card = await cards.BuildAsync(message with { Language = recipient.Language == "ar" ? "ar" : message.Language }, recipient.UserId, ct);
            var (externalId, convRef) = await PostAsync(settings, link, card, ct);
            await uow.ExecuteAsync(_ =>
            {
                db.ChatMessages.Add(new ChatMessage
                {
                    Id = Guid.CreateVersion7(), Platform = Key, UserId = recipient.UserId, NotificationDelivery = deliveryId, ObjectType = card.Object.Type,
                    ObjectId = card.Object.Id, ExternalMessageId = externalId, ConversationRef = convRef.ToJsonString(), Status = "sent",
                    Result = JsonSerializer.Serialize(card), CreatedAt = clock.UtcNow, UpdatedAt = clock.UtcNow,
                });
                return Task.CompletedTask;
            }, ct);
            await connectors.ReportAsync(Kind, true, null, ct);
            return new ChannelSendResult(true, externalId);
        }
        catch (ChatSendException e)
        {
            logger.LogWarning("Chat delivery {Delivery} on {Channel} failed: {Code}", deliveryId, Key, e.Code);
            await connectors.ReportAsync(Kind, false, e.Code, ct);
            return new ChannelSendResult(false, null, e.Code);
        }
        catch (OutboundBlockedException e)
        {
            await connectors.ReportAsync(Kind, false, e.Code, ct);
            return new ChannelSendResult(false, null, e.Code, true);
        }
        catch (HttpRequestException)
        {
            return new ChannelSendResult(false, null, "connection_failed");
        }
    }

    protected abstract Task<(string? ExternalId, JsonObject ConversationRef)> PostAsync(ConnectorSettings s, ChatLink link, ChatCard card, CancellationToken ct);
}

internal sealed class SlackChannel(IntDbContext db, IConnectorSettingsReader connectors, ChatCardFactory cards, IUnitOfWork uow, IClock clock,
    SlackApi slack, ILogger<SlackChannel> logger) : ChatChannelBase(db, connectors, cards, uow, clock, logger)
{
    public override string Key => NotificationChannels.Slack;
    protected override string Kind => ConnectorKinds.Slack;

    protected override async Task<(string?, JsonObject)> PostAsync(ConnectorSettings s, ChatLink link, ChatCard card, CancellationToken ct)
    {
        var res = await slack.CallAsync("chat.postMessage", s.Secret("botToken") ?? "", new JsonObject
        {
            ["channel"] = link.ExternalUserId, ["text"] = card.Title, ["blocks"] = ChatCards.SlackBlocks(card), ["unfurl_links"] = false,
        }, ct);
        var ts = res["ts"]?.GetValue<string>();
        return (ts, new JsonObject { ["channel"] = res["channel"]?.GetValue<string>(), ["ts"] = ts });
    }
}

internal sealed class TeamsChannel(IntDbContext db, IConnectorSettingsReader connectors, ChatCardFactory cards, IUnitOfWork uow, IClock clock,
    TeamsApi teams, ILogger<TeamsChannel> logger) : ChatChannelBase(db, connectors, cards, uow, clock, logger)
{
    public override string Key => NotificationChannels.Teams;
    protected override string Kind => ConnectorKinds.Teams;

    protected override async Task<(string?, JsonObject)> PostAsync(ConnectorSettings s, ChatLink link, ChatCard card, CancellationToken ct)
    {
        var conv = JsonCfg.Parse(link.ConversationRef);
        var serviceUrl = JsonCfg.Str(conv, "serviceUrl") ?? throw new ChatSendException("no_conversation");
        var conversationId = JsonCfg.Str(conv, "conversationId") ?? throw new ChatSendException("no_conversation");
        var id = await teams.SendAsync(s, serviceUrl, conversationId, TeamsApi.CardActivity(ChatCards.AdaptiveCard(card)), null, ct);
        return (id, new JsonObject { ["serviceUrl"] = serviceUrl, ["conversationId"] = conversationId, ["activityId"] = id });
    }
}

public sealed record ChatActionResult(bool Ok, string Text, ChatCard? Card);

/// <summary>
/// A button press from chat: re-checked server-side as the linked person (permissions, SoD, read-proof) through M08 and M10, audited with the
/// platform, and answered with the text that replaces the buttons ("Approved by you · 10:42").
/// </summary>
internal sealed class ChatActions(IntDbContext db, IntRunAs runAs, ITenantContext tenant, IClock clock)
{
    public async Task<ChatActionResult> RunAsync(string platform, string externalUserId, string action, string objectType, string objectId, string? comment,
        string? statementHash, CancellationToken ct)
    {
        var link = await db.ChatLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Platform == platform && l.ExternalUserId == externalUserId, ct);
        if (link is null) return new ChatActionResult(false, ChatText.Get("err.not_linked", "en"), null);
        var stored = await db.ChatMessages.AsNoTracking().Where(m => m.Platform == platform && m.UserId == link.UserId && m.ObjectId == objectId)
            .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        var card = stored?.Result is { } r ? JsonSerializer.Deserialize<ChatCard>(r) : null;
        var lang = card?.Language ?? "en";
        var (ok, result) = await runAs.ExecuteAsync(link.UserId, platform, async (sp, principal) =>
        {
            lang = principal.PreferredLanguage == "ar" ? "ar" : card?.Language ?? "en";
            try
            {
                await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
                {
                    if (objectType == ChatObject.Approval && action is "approve" or "return" or "reject")
                    {
                        var task = (await sp.GetRequiredService<IApprovalReader>().PendingForUserAsync(link.UserId, c)).FirstOrDefault(t => t.Code == objectId)
                                   ?? throw new EpmsProblemException(409, "already_decided");
                        await sp.GetRequiredService<IApprovalEngine>().DecideAsync(task.TaskId, action, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), c);
                    }
                    else if (objectType == ChatObject.Attestation && action == "acknowledge" && Guid.TryParse(objectId, out var attId))
                        await sp.GetRequiredService<IChannelAttestation>().AcknowledgeAsync(attId, lang, statementHash ?? "", platform == ChatPlatforms.Slack ? "Slack" : "Microsoft Teams", c);
                    else throw new ForbiddenException();
                    sp.GetRequiredService<IAuditWriter>().Record("int.chat.action", objectType, objectId, after: new { action, channel = platform, platform });
                }, ct);
                var tz = TimeZoneInfo.TryFindSystemTimeZoneById(tenant.Tenant?.TimeZone ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;
                var at = TimeZoneInfo.ConvertTime(clock.UtcNow, tz).ToString("HH:mm", CultureInfo.InvariantCulture);
                return new ChatActionResult(true, ChatText.Get("done." + action, lang, at), card);
            }
            catch (EpmsProblemException e)
            {
                var code = e.Code is "subject_changed" ? "already_decided" : e.Code;
                return new ChatActionResult(false, ChatText.Error(code, lang), card);
            }
        }, ct);
        if (!ok) return new ChatActionResult(false, ChatText.Get("err.forbidden", lang), card);
        if (stored is not null && result!.Ok)
            await db.ChatMessages.Where(m => m.Id == stored.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, "acted").SetProperty(m => m.UpdatedAt, clock.UtcNow), ct);
        return result!;
    }

    public Task<bool> IsLinkedAsync(string platform, string externalUserId, CancellationToken ct) =>
        db.ChatLinks.AsNoTracking().AnyAsync(l => l.Platform == platform && l.ExternalUserId == externalUserId, ct);

    public async Task<ChatMessage?> MessageAsync(string platform, string externalUserId, string objectId, CancellationToken ct)
    {
        var link = await db.ChatLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Platform == platform && l.ExternalUserId == externalUserId, ct);
        return link is null ? null : await db.ChatMessages.AsNoTracking().Where(m => m.Platform == platform && m.UserId == link.UserId && m.ObjectId == objectId)
            .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
    }
}
