using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Epms.Kernel.Tenancy;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Infrastructure;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Epms.Modules.Notifications.Application;

public sealed record OutgoingEmail(string FromName, string FromAddress, string To, string Subject, string Html, string Text, string MessageId, bool IsTest);

/// <summary>An e-mail provider adapter. "smtp" and "postmark" ship; the region's configuration picks one (INT-03).</summary>
public interface IEmailTransport
{
    string Provider { get; }
    Task<ChannelSendResult> SendAsync(OutgoingEmail email, CancellationToken ct);
}

internal sealed class SmtpTransport(IOptions<NtfOptions> options, ILogger<SmtpTransport> logger) : IEmailTransport
{
    public string Provider => "smtp";

    public async Task<ChannelSendResult> SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var o = options.Value;
        var msg = new MimeMessage { Subject = email.Subject, MessageId = email.MessageId };
        msg.From.Add(new MailboxAddress(email.FromName, email.FromAddress));
        msg.To.Add(MailboxAddress.Parse(email.To));
        if (email.IsTest) msg.Headers.Add("X-EPMS-Test", "true");
        msg.Body = new BodyBuilder { HtmlBody = email.Html, TextBody = email.Text }.ToMessageBody();
        try
        {
            using var client = new SmtpClient();
            await client.ConnectAsync(o.SmtpHost, o.SmtpPort, o.SmtpStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None, ct);
            if (!string.IsNullOrEmpty(o.SmtpUser)) await client.AuthenticateAsync(o.SmtpUser, o.SmtpPassword ?? "", ct);
            await client.SendAsync(new SendRequest(msg), ct);
            await client.DisconnectAsync(true, ct);
            return new ChannelSendResult(true, email.MessageId);
        }
        catch (SmtpCommandException ex) when ((int)ex.StatusCode >= 500)
        {
            return new ChannelSendResult(false, null, $"smtp {(int)ex.StatusCode}", Permanent: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No PII in logs (SDC-22): the error type only.
            logger.LogWarning("SMTP send failed: {Error}", ex.GetType().Name);
            return new ChannelSendResult(false, null, ex.GetType().Name);
        }
    }
}

/// <summary>Postmark-style HTTP API adapter (the "one API provider" of M07 §13).</summary>
internal sealed class PostmarkTransport(IHttpClientFactory http, IOptions<NtfOptions> options) : IEmailTransport
{
    public string Provider => "postmark";

    private sealed record Body(
        [property: JsonPropertyName("From")] string From, [property: JsonPropertyName("To")] string To,
        [property: JsonPropertyName("Subject")] string Subject, [property: JsonPropertyName("HtmlBody")] string HtmlBody,
        [property: JsonPropertyName("TextBody")] string TextBody, [property: JsonPropertyName("MessageStream")] string Stream,
        [property: JsonPropertyName("Headers")] object[] Headers);

    private sealed record Reply([property: JsonPropertyName("MessageID")] string? MessageId, [property: JsonPropertyName("ErrorCode")] int ErrorCode,
        [property: JsonPropertyName("Message")] string? Message);

    public async Task<ChannelSendResult> SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var o = options.Value;
        var client = http.CreateClient("ntf.postmark");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{o.PostmarkUrl.TrimEnd('/')}/email")
        {
            Content = JsonContent.Create(new Body($"{email.FromName} <{email.FromAddress}>", email.To, email.Subject, email.Html, email.Text, "outbound",
                [new { Name = "Message-ID", Value = email.MessageId }]))
        };
        req.Headers.Add("X-Postmark-Server-Token", o.PostmarkToken ?? "");
        try
        {
            using var res = await client.SendAsync(req, ct);
            var reply = await res.Content.ReadFromJsonAsync<Reply>(ct);
            if (res.IsSuccessStatusCode && reply?.ErrorCode == 0) return new ChannelSendResult(true, email.MessageId);
            return new ChannelSendResult(false, null, $"postmark {reply?.ErrorCode}", Permanent: (int)res.StatusCode == 422);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ChannelSendResult(false, null, ex.GetType().Name);
        }
    }
}

/// <summary>E-mail: titles and links only (SDC-13). From the tenant's verified domain, else the platform sender (INT-03).</summary>
internal sealed class EmailChannel(IEnumerable<IEmailTransport> transports, IOptions<NtfOptions> options, NtfDbContext db, ITenantContext tenant)
    : INotificationChannel
{
    public string Key => NotificationChannels.Email;

    public Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(true);

    public async Task<ChannelSendResult> SendAsync(Guid deliveryId, RenderedMessage message, NotificationRecipient recipient, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(recipient.Email)) return new ChannelSendResult(false, null, "no_address", Permanent: true);
        var o = options.Value;
        var transport = transports.FirstOrDefault(t => string.Equals(t.Provider, o.Provider, StringComparison.OrdinalIgnoreCase)) ?? transports.First();
        var from = await FromAddressAsync(ct);
        // The message id carries the delivery and the tenant, so a provider webhook finds its way back (M07 §6).
        var messageId = $"{deliveryId:N}.{tenant.Tenant?.Slug ?? "x"}@epms";
        return await transport.SendAsync(new OutgoingEmail(o.SenderName, from, recipient.Email!, message.Subject, message.Html, message.Text, messageId, message.IsTest), ct);
    }

    public async Task<string> FromAddressAsync(CancellationToken ct)
    {
        var domain = await db.SenderDomains.AsNoTracking().FirstOrDefaultAsync(ct);
        return domain is { VerifiedAt: not null, SpfOk: true, DkimOk: true } ? $"no-reply@{domain.Domain}" : options.Value.PlatformSender;
    }
}

/// <summary>In-app: the notification row is the message, so sending is a no-op (the item is already in the inbox).</summary>
internal sealed class InAppChannel : INotificationChannel
{
    public string Key => NotificationChannels.InApp;
    public Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(true);
    public Task<ChannelSendResult> SendAsync(Guid deliveryId, RenderedMessage message, NotificationRecipient recipient, CancellationToken ct) =>
        Task.FromResult(new ChannelSendResult(true, $"inapp:{deliveryId:N}"));
}

/// <summary>NTF-07 (Could): SMS / WhatsApp interface only. Disabled; real providers are out of scope.</summary>
internal sealed class SmsChannel : INotificationChannel
{
    public string Key => NotificationChannels.Sms;
    public Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(false);
    public Task<ChannelSendResult> SendAsync(Guid deliveryId, RenderedMessage message, NotificationRecipient recipient, CancellationToken ct) =>
        Task.FromResult(new ChannelSendResult(false, null, "channel_disabled", Permanent: true));
}

/// <summary>Channels a tenant has, in display order (email, in-app, then extension channels when enabled).</summary>
internal sealed class ChannelRegistry(IEnumerable<INotificationChannel> channels)
{
    public INotificationChannel? Get(string key) => channels.FirstOrDefault(c => c.Key == key);

    public async Task<IReadOnlyList<string>> EnabledAsync(Guid tenantId, CancellationToken ct)
    {
        var list = new List<string>();
        foreach (var key in NotificationChannels.All)
            if (Get(key) is { } c && await c.IsEnabledAsync(tenantId, ct)) list.Add(key);
        return list;
    }
}
