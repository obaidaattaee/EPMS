using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Epms.Kernel.Time;
using Epms.Modules.Int.Domain;

namespace Epms.Modules.Int.Application;

/// <summary>"Test connection" per kind: one cheap authenticated call through the outbound guard. Results carry safe codes only, never secrets
/// or remote error bodies.</summary>
internal abstract class HttpProbe(IOutboundHttp outbound) : IConnectorProbe
{
    public abstract string Kind { get; }
    protected IOutboundHttp Outbound => outbound;

    public async Task<ProbeResult> TestAsync(ConnectorSettings s, CancellationToken ct)
    {
        using var http = await outbound.ClientAsync(ct, TimeSpan.FromSeconds(10));
        return await ProbeAsync(http, s, ct);
    }

    protected abstract Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct);

    protected static ProbeResult FromStatus(HttpStatusCode code) => (int)code switch
    {
        >= 200 and < 300 => new ProbeResult(true, null, null),
        401 or 403 => new ProbeResult(false, "auth_failed", null),
        404 => new ProbeResult(false, "not_found", null),
        _ => new ProbeResult(false, $"http_{(int)code}", null),
    };

    protected static async Task<ProbeResult> TokenProbeAsync(HttpClient http, string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var res = await http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        return FromStatus(res.StatusCode);
    }
}

internal sealed class TeamsProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.Teams;
    protected override Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct) => TokenProbeAsync(http, TeamsApi.LoginUrl, new()
    {
        ["grant_type"] = "client_credentials", ["client_id"] = s.Str("appId") ?? "", ["client_secret"] = s.Secret("appPassword") ?? "",
        ["scope"] = "https://api.botframework.com/.default",
    }, ct);
}

internal sealed class SharePointProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.SharePoint;
    protected override Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct) =>
        TokenProbeAsync(http, $"https://login.microsoftonline.com/{Uri.EscapeDataString(s.Str("azureTenantId") ?? "")}/oauth2/v2.0/token", new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = s.Str("clientId") ?? "", ["client_secret"] = s.Secret("clientSecret") ?? "",
            ["scope"] = "https://graph.microsoft.com/.default",
        }, ct);
}

internal sealed class SlackProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.Slack;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, SlackApi.Base + "auth.test");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Secret("botToken") ?? "");
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) return FromStatus(res.StatusCode);
        var o = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) as JsonObject ?? [];
        return o["ok"]?.GetValue<bool>() == true ? new ProbeResult(true, null, null) : new ProbeResult(false, "auth_failed", null);
    }
}

internal sealed class GDriveProbe(IOutboundHttp o, IClock clock) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.GDrive;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        try
        {
            await DocImportService.GoogleTokenAsync(http, s, "https://www.googleapis.com/auth/drive.readonly", s.Str("delegatedUser"), clock.UtcNow, ct);
            return new ProbeResult(true, null, null);
        }
        catch (Epms.Kernel.Api.EpmsProblemException e) { return new ProbeResult(false, e.Code, null); }
        catch (Exception e) when (e is FormatException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return new ProbeResult(false, "service_account_key_invalid", null);
        }
    }
}

internal sealed class ServiceNowProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.ServiceNow;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{s.Str("instanceUrl")!.TrimEnd('/')}/api/now/table/sys_user?sysparm_limit=1&sysparm_fields=sys_id");
        req.Headers.Authorization = ItsmService.Basic(s.Str("username") ?? "", s.Secret("password") ?? "");
        using var res = await http.SendAsync(req, ct);
        return FromStatus(res.StatusCode);
    }
}

internal sealed class JiraProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.Jira;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{s.Str("baseUrl")!.TrimEnd('/')}/rest/api/3/myself");
        req.Headers.Authorization = ItsmService.Basic(s.Str("email") ?? "", s.Secret("apiToken") ?? "");
        using var res = await http.SendAsync(req, ct);
        return FromStatus(res.StatusCode);
    }
}

internal sealed class LtiProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.LmsLti;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        // The tool's JWKS when given, else its login URL must answer.
        using var res = await http.GetAsync(s.Str("jwksUrl") ?? s.Str("loginUrl"), ct);
        return (int)res.StatusCode is >= 200 and < 500 and not 404 ? new ProbeResult(true, null, null) : FromStatus(res.StatusCode);
    }
}

internal sealed class DocuSignProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.DocuSign;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        // INT-06 (Could): connectivity only; signing flows stay behind the flag until M08 uses them.
        using var res = await http.GetAsync(s.Str("baseUrl"), ct);
        return (int)res.StatusCode < 500 ? new ProbeResult(true, null, null) : FromStatus(res.StatusCode);
    }
}

internal sealed class GrcProbe(IOutboundHttp o) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.Grc;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, s.Str("baseUrl"));
        if (s.Secret("apiKey") is { } k) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", k);
        using var res = await http.SendAsync(req, ct);
        return FromStatus(res.StatusCode);
    }
}

internal sealed class SiemWebhookProbe(IOutboundHttp o, IClock clock) : HttpProbe(o)
{
    public override string Kind => ConnectorKinds.SiemWebhook;
    protected override async Task<ProbeResult> ProbeAsync(HttpClient http, ConnectorSettings s, CancellationToken ct)
    {
        const string body = """{"events":[],"test":true}""";
        using var req = new HttpRequestMessage(HttpMethod.Post, s.Str("url")) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation(WebhookSignature.Header, WebhookSignature.Sign(s.Secret("hmacSecret") ?? "", clock.UtcNow.ToUnixTimeSeconds(), body));
        using var res = await http.SendAsync(req, ct);
        return FromStatus(res.StatusCode);
    }
}

/// <summary>Syslog: a TLS handshake (no message) to the configured host, after the outbound address checks.</summary>
internal sealed class SyslogProbe(ISyslogTransport transport, IOutboundHttp outbound, IDnsResolver dns) : IConnectorProbe
{
    public string Kind => ConnectorKinds.SiemSyslog;

    public async Task<ProbeResult> TestAsync(ConnectorSettings s, CancellationToken ct)
    {
        var host = s.Str("host") ?? "";
        var policy = await outbound.PolicyAsync(ct);
        var addresses = IPAddress.TryParse(host, out var lit) ? [lit] : await dns.ResolveAsync(host, ct);
        if (addresses.Length == 0) return new ProbeResult(false, "dns_failed", null);
        if (addresses.Any(a => !SsrfRules.CheckAddress(a, host, policy).Allowed)) return new ProbeResult(false, "url_not_allowed", null);
        try
        {
            await transport.SendAsync(host, s.Int("port") ?? 6514, s.Config["tls"] is null || s.Bool("tls"), s.Str("caPem"), [], ct);
            return new ProbeResult(true, null, null);
        }
        catch (System.Security.Authentication.AuthenticationException) { return new ProbeResult(false, "tls_failed", null); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or OperationCanceledException) { return new ProbeResult(false, "connection_failed", null); }
    }
}

internal sealed class BiFeedProbe(IBiFeedTarget target) : IConnectorProbe
{
    public string Kind => ConnectorKinds.BiFeed;

    public async Task<ProbeResult> TestAsync(ConnectorSettings s, CancellationToken ct)
    {
        try { return await target.TestAsync(s, ct); }
        catch (Exception e) when (e is BiFeedException or System.Net.Sockets.SocketException or Renci.SshNet.Common.SshException or IOException)
        {
            return new ProbeResult(false, e is BiFeedException b ? b.Code : e is Renci.SshNet.Common.SshAuthenticationException ? "auth_failed" : "connection_failed", null);
        }
    }
}
