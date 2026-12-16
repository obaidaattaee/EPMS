using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Flags;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Int.Application;

/// <summary>Sends framed syslog messages to the SIEM (TLS 1.2+). Replaceable in tests.</summary>
public interface ISyslogTransport
{
    Task SendAsync(string host, int port, bool tls, string? caPem, IReadOnlyList<byte[]> frames, CancellationToken ct);
}

/// <summary>TCP with RFC 5425 TLS (optionally pinned to the configured CA); the host is checked against the outbound policy first.</summary>
internal sealed class TcpSyslogTransport : ISyslogTransport
{
    public async Task SendAsync(string host, int port, bool tls, string? caPem, IReadOnlyList<byte[]> frames, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await client.ConnectAsync(host, port, timeout.Token);
        Stream stream = client.GetStream();
        if (tls)
        {
            var ssl = new SslStream(stream, false, (_, cert, chain, errors) => Validate(cert, chain, errors, caPem));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host, EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
            }, timeout.Token);
            stream = ssl;
        }
        foreach (var f in frames) await stream.WriteAsync(f, timeout.Token);
        await stream.FlushAsync(timeout.Token);
        await stream.DisposeAsync();
    }

    /// <summary>With a CA in the settings the chain must end at that CA (private PKI); otherwise the system trust store decides.</summary>
    private static bool Validate(X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors, string? caPem)
    {
        if (string.IsNullOrWhiteSpace(caPem)) return errors == SslPolicyErrors.None;
        if (cert is null || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
        using var ca = X509Certificate2.CreateFromPem(caPem);
        using var c = new X509Chain();
        c.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        c.ChainPolicy.CustomTrustStore.Add(ca);
        c.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return c.Build(X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
    }
}

/// <summary>
/// SIEM streaming (INT-11, AUD-06), every minute: new audit events after the cursor, in seq order, as RFC 5424 over TLS or as signed JSON
/// batches to a webhook. On failure the cursor stays (in-order redelivery next run) and a failed feed_run records the gap. A local Vector
/// in front of the SIEM buffers to disk while it is down.
/// </summary>
internal sealed class SiemShipJob(IntDbContext db, IConnectorSettingsReader connectors, IFeatureFlags flags, IAuditExportCursor audit, ISyslogTransport syslog,
    IOutboundHttp outbound, IDnsResolver dns, IUnitOfWork uow, IClock clock, ITenantContext tenant, ILogger<SiemShipJob> logger) : ITenantJob
{
    public const string Feed = "siem";
    private const int Batch = 500, MaxBatches = 20;

    public async Task RunAsync(TenantJobContext context, CancellationToken ct) => await ShipAsync(ct);

    internal async Task<int> ShipAsync(CancellationToken ct)
    {
        if (!await flags.IsEnabledAsync(IntFlags.SiemStreaming, ct)) return 0;
        var syslogCfg = await connectors.GetAsync(ConnectorKinds.SiemSyslog, ct);
        var hookCfg = await connectors.GetAsync(ConnectorKinds.SiemWebhook, ct);
        if (syslogCfg is null && hookCfg is null) return 0;
        var cursor = await db.FeedCursors.AsNoTracking().FirstOrDefaultAsync(c => c.Feed == Feed, ct);
        var from = cursor?.Position ?? 0;
        var position = from;
        var shipped = 0;
        string? error = null;
        var target = syslogCfg is not null ? $"syslog://{syslogCfg.Str("host")}:{syslogCfg.Int("port")}" : hookCfg!.Str("url") ?? "";
        try
        {
            for (var i = 0; i < MaxBatches; i++)
            {
                var events = await audit.ReadAfterAsync(position, Batch, ct);
                if (events.Count == 0) break;
                var rows = events.Select(e => new SiemEvent(e.Seq, e.Id, e.At, e.ActorId, e.ActorType, e.Action, e.ObjectType, e.ObjectId, e.Hash, e.Ip, e.TraceId)).ToList();
                if (syslogCfg is not null) await SyslogAsync(syslogCfg, rows, ct);
                if (hookCfg is not null) await WebhookAsync(hookCfg, rows, ct);
                position = rows[^1].Seq;
                shipped += rows.Count;
                await SaveCursorAsync(position, ct);
                if (events.Count < Batch) break;
            }
        }
        catch (Exception e) when (e is SocketException or IOException or HttpRequestException or OutboundBlockedException or SiemException
                                      or System.Security.Authentication.AuthenticationException or OperationCanceledException)
        {
            error = e switch { OutboundBlockedException o => o.Code, SiemException s => s.Code, SocketException => "connection_failed",
                System.Security.Authentication.AuthenticationException => "tls_failed", OperationCanceledException => "timeout", _ => "send_failed" };
            logger.LogWarning("SIEM shipping stopped at seq {Seq}: {Error}", position, error);
        }
        if (shipped == 0 && error is null) return 0;
        await uow.ExecuteAsync(_ =>
        {
            db.FeedRuns.Add(new FeedRun
            {
                Id = Guid.CreateVersion7(), Feed = Feed, StartedAt = clock.UtcNow, FinishedAt = clock.UtcNow, Rows = shipped, Status = error is null ? "success" : "failed",
                Target = target.Length > 200 ? target[..200] : target, CursorFrom = from, CursorTo = position, Error = error,
            });
            return Task.CompletedTask;
        }, ct);
        foreach (var kind in new[] { syslogCfg?.Kind, hookCfg?.Kind }.OfType<string>()) await connectors.ReportAsync(kind, error is null, error, ct);
        return shipped;
    }

    private async Task SaveCursorAsync(long position, CancellationToken ct) => await uow.ExecuteAsync(async c =>
    {
        var row = await db.FeedCursors.FirstOrDefaultAsync(x => x.Feed == Feed, c);
        if (row is null) db.FeedCursors.Add(row = new FeedCursor { Feed = Feed });
        (row.Position, row.UpdatedAt) = (position, clock.UtcNow);
    }, ct);

    private async Task SyslogAsync(ConnectorSettings s, IReadOnlyList<SiemEvent> rows, CancellationToken ct)
    {
        var host = s.Str("host") ?? throw new SiemException("not_configured");
        var port = s.Int("port") ?? 6514;
        // The SIEM host follows the same outbound rules as HTTP connectors (private addresses only when on-prem allow-listed).
        var policy = await outbound.PolicyAsync(ct);
        var addresses = IPAddress.TryParse(host, out var lit) ? [lit] : await dns.ResolveAsync(host, ct);
        if (addresses.Length == 0 || addresses.Any(a => !SsrfRules.CheckAddress(a, host, policy).Allowed)) throw new OutboundBlockedException("url_not_allowed");
        var slug = tenant.Tenant!.Slug;
        var app = s.Str("appName") is { Length: > 0 } a ? a : "epms";
        var frames = rows.Select(r => SyslogFormatter.Frame(SyslogFormatter.Message(r, slug, "epms-api", app))).ToList();
        await syslog.SendAsync(host, port, s.Config["tls"] is null || s.Bool("tls"), s.Str("caPem"), frames, ct);
    }

    private async Task WebhookAsync(ConnectorSettings s, IReadOnlyList<SiemEvent> rows, CancellationToken ct)
    {
        var slug = tenant.Tenant!.Slug;
        var body = new JsonObject { ["tenant"] = slug, ["events"] = new JsonArray(rows.Select(r => (JsonNode?)SyslogFormatter.Json(r, slug)).ToArray()) }.ToJsonString();
        using var http = await outbound.ClientAsync(ct);
        using var req = new HttpRequestMessage(HttpMethod.Post, s.Str("url")) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation(WebhookSignature.Header, WebhookSignature.Sign(s.Secret("hmacSecret") ?? "", clock.UtcNow.ToUnixTimeSeconds(), body));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new SiemException($"http_{(int)res.StatusCode}");
    }
}

public sealed class SiemException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed record FeedRunDto(Guid Id, string Feed, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int Rows, string Status, string Target, long? CursorFrom,
    long? CursorTo, string? Error);
