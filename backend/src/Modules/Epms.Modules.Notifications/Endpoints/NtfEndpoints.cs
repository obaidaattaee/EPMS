using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Modules.Notifications.Application;
using Epms.Modules.Notifications.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Notifications.Endpoints;

public sealed record DevRaiseRequest(string EventKey, List<Guid> Recipients, string? ObjectType, string? ObjectId, string? Action,
    Dictionary<string, string>? Placeholders, string? DedupKey);

/// <summary>Notification endpoints under /api/v1/ntf (M07 §6) and the provider webhooks under /hooks/ntf.</summary>
internal static class NtfEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var ntf = app.MapGroup("/api/v1/ntf").WithTags("ntf").RequireUser();

        // ── Inbox (own items only) ──
        ntf.MapGet("/inbox", async (string? filter, string? cursor, int? limit, InboxService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(filter, cursor, limit ?? 20, ct))).WithName("ListInbox");
        ntf.MapGet("/inbox/unread-count", async (InboxService s, CancellationToken ct) =>
            Results.Ok(new { count = await s.UnreadAsync(ct) })).WithName("GetUnreadCount");
        ntf.MapPost("/inbox/{id:guid}/read", async (Guid id, InboxService s, CancellationToken ct) =>
            Results.Ok(new { count = await s.ReadAsync(id, ct) })).WithName("MarkNotificationRead");
        ntf.MapPost("/inbox/read-all", async (InboxService s, CancellationToken ct) =>
            Results.Ok(new { count = await s.ReadAllAsync(ct) })).WithName("MarkAllNotificationsRead");

        // ── Preferences ──
        ntf.MapGet("/preferences", async (PreferenceService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct))).WithName("GetNotificationPreferences");
        ntf.MapPut("/preferences", async (PreferencesRequest body, PreferenceService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(body, ct))).WithName("SaveNotificationPreferences");

        // ── Templates (config.documents) ──
        ntf.MapGet("/templates", async (TemplateService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListNotificationTemplates");
        ntf.MapGet("/templates/{eventKey}/{channel}", async (string eventKey, string channel, TemplateService s, CancellationToken ct) =>
            Results.Ok(await s.GetAsync(eventKey, channel, ct))).WithName("GetNotificationTemplate");
        ntf.MapPut("/templates/{eventKey}/{channel}", async (string eventKey, string channel, SaveTemplateRequest body, TemplateService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(eventKey, channel, body, ct))).WithName("SaveNotificationTemplate");
        ntf.MapPost("/templates/{eventKey}/{channel}/preview", async (string eventKey, string channel, PreviewRequest body, TemplateService s, CancellationToken ct) =>
            Results.Ok(await s.PreviewAsync(eventKey, channel, body, ct))).WithName("PreviewNotificationTemplate");
        ntf.MapPost("/templates/{eventKey}/{channel}/test", async (string eventKey, string channel, string? lang, TemplateService s, CancellationToken ct) =>
        {
            await s.SendTestAsync(eventKey, channel, lang, ct);
            return Results.NoContent();
        }).WithName("SendTestNotification");

        // ── Delivery log (config.documents or config.org) ──
        ntf.MapGet("/deliveries", async (string? status, string? @event, string? channel, DateTimeOffset? from, DateTimeOffset? to, int? limit, string? format,
            DeliveryLogService s, CancellationToken ct) =>
        {
            var log = await s.ListAsync(status, @event, channel, from, to, limit ?? (format == "csv" ? 1000 : 200), ct);
            return format == "csv"
                ? Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(DeliveryLogService.Csv(log))).ToArray(), "text/csv", "deliveries.csv")
                : Results.Ok(log);
        }).WithName("ListDeliveries");

        // ── Sender domain (config.org) ──
        ntf.MapGet("/sender-domain", async (SenderDomainService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct))).WithName("GetSenderDomain");
        ntf.MapPut("/sender-domain", async (SenderDomainRequest body, SenderDomainService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(body, ct))).WithName("SaveSenderDomain");
        ntf.MapPost("/sender-domain/verify", async (SenderDomainService s, CancellationToken ct) => Results.Ok(await s.VerifyAsync(ct))).WithName("VerifySenderDomain");

        // ── Provider webhooks: no session, HMAC-signed ──
        app.MapPost("/hooks/ntf/{provider}", async (string provider, HttpRequest req, WebhookService hooks, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(ct);
            if (!hooks.Verify(provider, body, req.Headers["X-Epms-Signature"].FirstOrDefault())) return Results.Problem(statusCode: 401, title: "invalid_signature");
            WebhookPayload? payload;
            try { payload = JsonSerializer.Deserialize<WebhookPayload>(body, JsonOpts.Web); }
            catch (JsonException) { return Results.BadRequest(); }
            if (payload is null || string.IsNullOrWhiteSpace(payload.MessageId)) return Results.BadRequest();
            var applied = await hooks.ApplyAsync(payload, ct);
            return Results.Ok(new { applied });
        }).AllowAnonymous().ExcludeFromDescription().WithName("NotificationWebhook");

        // ── Development only: raise an event and run the digest now (demo script steps 3 and 5) ──
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            ntf.MapPost("/dev/raise", async (DevRaiseRequest body, INotifier notifier, IUnitOfWork uow, CancellationToken ct) =>
            {
                if (NotificationEventCatalog.Find(body.EventKey) is null) throw new NotFoundException("event_not_found");
                var obj = body.ObjectType is null || body.ObjectId is null ? null : new NotificationObject(body.ObjectType, body.ObjectId, body.Action);
                await uow.ExecuteAsync(c => notifier.RaiseAsync(new NotificationRequest(body.EventKey, body.Recipients, obj, body.Placeholders, body.DedupKey), c), ct);
                return Results.Accepted();
            }).WithName("DevRaiseNotification").ExcludeFromDescription();
            ntf.MapPost("/dev/digest", async (DigestJob job, CancellationToken ct) => Results.Ok(new { sent = await job.SendDueAsync(true, ct) }))
                .WithName("DevRunDigest").ExcludeFromDescription();
        }
    }
}
