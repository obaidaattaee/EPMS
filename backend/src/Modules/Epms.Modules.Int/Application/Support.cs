using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Int.Application;

/// <summary>Deployment settings (section <c>Integrations</c>).</summary>
public sealed class IntOptions
{
    /// <summary>On-prem deployment: allow-listed hosts may resolve to private addresses and the allow-list is enforced (COM-03).</summary>
    public bool OnPrem { get; set; }
    /// <summary>No internet: cloud connectors (Teams, Slack, Graph, Drive, DocuSign, Entra, Okta, Google) show "Unavailable in this deployment".</summary>
    public bool AirGapped { get; set; }
    /// <summary>Access token lifetime (client credentials and delegated).</summary>
    public int TokenMinutes { get; set; } = 60;
    /// <summary>Public web URL per tenant, e.g. https://{tenant}.epms.app (SCIM base URL, LTI issuer, chat link pages).</summary>
    public string WebUrl { get; set; } = "https://{tenant}.epms.app";
    /// <summary>Public API URL per tenant (SCIM base, token endpoint); defaults to <see cref="WebUrl"/>.</summary>
    public string? ApiUrl { get; set; }

    public string WebFor(string slug) => WebUrl.Replace("{tenant}", slug, StringComparison.Ordinal).TrimEnd('/');
    public string ApiFor(string slug) => (ApiUrl ?? WebUrl).Replace("{tenant}", slug, StringComparison.Ordinal).TrimEnd('/');
}

/// <summary>
/// The caller and their integration permissions (SDC-23: keys only). Managing integrations needs `integrations.manage` (config.org alone is not
/// enough, D-M20-2). SCIM tokens and directory connectors provision people, so they also need `users.manage` or `users.import`; an API client
/// may only carry scopes whose grants the creating admin holds (no privilege escalation through a client).
/// </summary>
internal sealed class IntAccess(ICurrentUser me, IPermissionService permissions)
{
    public Guid? MeOrNull => Guid.TryParse(me.UserId, out var id) ? id : null;
    public Guid Me => MeOrNull ?? throw new EpmsProblemException(401, "unauthenticated");
    public bool CanManage => permissions.Has(IntPermissions.Manage);
    public bool CanProvision => CanManage && (permissions.Has(IntPermissions.UsersManage) || permissions.Has(IntPermissions.UsersImport));
    public bool CanManageDirectories => CanManage && permissions.Has(IntPermissions.UsersImport);

    public void RequireManage()
    {
        if (!me.IsAuthenticated) throw new EpmsProblemException(401, "unauthenticated");
        if (!CanManage) throw new ForbiddenException();
    }

    public void RequireProvisioning()
    {
        RequireManage();
        if (!CanProvision) throw new ForbiddenException();
    }

    public void RequireDirectories()
    {
        RequireManage();
        if (!CanManageDirectories) throw new ForbiddenException();
    }

    /// <summary>True when the caller holds the grant itself (the same scope or `all`).</summary>
    public bool Holds(string permission, string scope) => permissions.HasAnyScope(permission, scope, Scope.All);

    /// <summary>Scopes a person can't delegate: they don't hold one of the scope's permissions at all (a delegated token keeps their own scopes).</summary>
    public IReadOnlyList<string> NotDelegable(IEnumerable<string> scopes) =>
        scopes.Where(s => ApiScopeCatalogue.Find(s) is not { } d || d.Grants.Keys.Any(k => !permissions.Has(k))).ToList();

    /// <summary>Scopes whose grants the caller doesn't hold (they can't be put on a client).</summary>
    public IReadOnlyList<string> NotGrantable(IEnumerable<string> scopes) =>
        scopes.Where(s => ApiScopeCatalogue.Find(s) is { } d && d.Grants.Any(g => !Holds(g.Key, g.Value))).ToList();
}

/// <summary>
/// Secrets at rest (SDC-17, D-M20-3): a name → value map encrypted with the tenant DEK (AES-GCM, key id in front so DEK rotation never strands
/// it). The API never returns values, only which names are set. Values must never be logged.
/// </summary>
internal sealed class SecretBox(ITenantKeyring keyring)
{
    public async Task<byte[]> SealAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var (id, key) = await keyring.CurrentAsync(ct);
        return [.. id.ToByteArray(), .. Crypto.Encrypt(key, JsonSerializer.SerializeToUtf8Bytes(values))];
    }

    public async Task<IReadOnlyDictionary<string, string>> OpenAsync(byte[]? blob, CancellationToken ct)
    {
        if (blob is not { Length: > 16 }) return new Dictionary<string, string>();
        var key = await keyring.GetAsync(new Guid(blob.AsSpan(0, 16)), ct);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(Crypto.Decrypt(key, blob[16..])) ?? [];
    }

    public async Task<byte[]> SealOneAsync(string value, CancellationToken ct) => await SealAsync(new Dictionary<string, string> { ["value"] = value }, ct);

    public async Task<string> OpenOneAsync(byte[] blob, CancellationToken ct) => (await OpenAsync(blob, ct)).GetValueOrDefault("value") ?? "";

    /// <summary>Merges new values into the stored ones: a blank value keeps the stored one; names outside <paramref name="allowed"/> are refused.</summary>
    public async Task<(byte[]? Blob, string[] Set)> MergeAsync(byte[]? current, IReadOnlyDictionary<string, string>? incoming, IReadOnlyCollection<string> allowed,
        CancellationToken ct)
    {
        var values = new Dictionary<string, string>(await OpenAsync(current, ct));
        foreach (var (k, v) in incoming ?? new Dictionary<string, string>())
        {
            if (!allowed.Contains(k)) throw new ValidationFailedException(new Dictionary<string, string[]> { [$"secrets.{k}"] = ["unknown_field"] });
            if (!string.IsNullOrWhiteSpace(v)) values[k] = v.Trim();
        }
        foreach (var k in values.Keys.Where(k => !allowed.Contains(k)).ToList()) values.Remove(k);
        return values.Count == 0 ? (null, []) : (await SealAsync(values, ct), values.Keys.Order(StringComparer.Ordinal).ToArray());
    }
}

/// <summary>Resolves host names (replaceable in tests so the SSRF guard can be exercised without real DNS).</summary>
public interface IDnsResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

internal sealed class SystemDnsResolver : IDnsResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>A call refused by the outbound policy (SSRF guard, allow-list, air-gapped). Shown as the connector's error code.</summary>
public sealed class OutboundBlockedException(string code) : Exception($"Outbound call refused: {code}")
{
    public string Code { get; } = code;
}

/// <summary>Creates the innermost HTTP handler for a policy. Tests replace it with an in-memory receiver.</summary>
public interface IOutboundHandlerFactory
{
    HttpMessageHandler Create(OutboundPolicy policy);
}

/// <summary>
/// Default handler: no redirects, no cookies, short timeouts, the tenant's proxy (COM-03), and a connect-time check of the address actually
/// dialled, so a DNS answer that changes between the check and the connection (rebinding) is still refused. Handlers are cached per policy.
/// </summary>
internal sealed class SocketsOutboundHandlerFactory : IOutboundHandlerFactory
{
    private readonly ConcurrentDictionary<string, SocketsHttpHandler> _handlers = new();

    public HttpMessageHandler Create(OutboundPolicy policy)
    {
        var key = $"{policy.OnPrem}|{policy.ProxyUrl}|{string.Join(',', policy.AllowList)}|{string.Join(',', policy.NoProxy)}";
        return _handlers.GetOrAdd(key, _ =>
        {
            var proxyHost = policy.ProxyUrl is { Length: > 0 } p && Uri.TryCreate(p, UriKind.Absolute, out var pu) ? pu.IdnHost : null;
            var h = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                SslOptions = { EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13 },
                ConnectCallback = async (ctx, ct) =>
                {
                    var host = ctx.DnsEndPoint.Host;
                    var addresses = IPAddress.TryParse(host, out var lit) ? [lit] : await Dns.GetHostAddressesAsync(host, ct);
                    // Every dialled address is checked here, the proxy's too: a proxy is on-prem only and may not sit on a link-local or metadata address.
                    var allowed = host == proxyHost
                        ? (policy.OnPrem ? addresses.Where(SsrfRules.ProxyAddressAllowed).ToArray() : [])
                        : addresses.Where(a => SsrfRules.CheckAddress(a, host, policy).Allowed).ToArray();
                    if (allowed.Length == 0) throw new OutboundBlockedException("url_not_allowed");
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(allowed, ctx.DnsEndPoint.Port, ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };
            if (proxyHost is not null)
            {
                h.Proxy = new WebProxy(policy.ProxyUrl, true, policy.NoProxy.ToArray());
                h.UseProxy = true;
            }
            else h.UseProxy = false;
            return h;
        });
    }
}

/// <summary>Checks every request URL against the policy (scheme, credentials, allow-list, resolved addresses) before it leaves.</summary>
internal sealed class OutboundGuardHandler(OutboundPolicy policy, IDnsResolver dns) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri?.ToString();
        var verdict = SsrfRules.CheckUrl(url, policy);
        if (!verdict.Allowed) throw new OutboundBlockedException(verdict.Code!);
        var host = request.RequestUri!.IdnHost.Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var lit) ? [lit] : await dns.ResolveAsync(host, ct);
        if (addresses.Length == 0) throw new OutboundBlockedException("dns_failed");
        foreach (var a in addresses)
        {
            var v = SsrfRules.CheckAddress(a, host, policy);
            if (!v.Allowed) throw new OutboundBlockedException(v.Code!);
        }
        return await base.SendAsync(request, ct);
    }
}

/// <summary>Every outbound connector call goes through here: the tenant's proxy and allow-list, the SSRF guard and the air-gapped switch.</summary>
public interface IOutboundHttp
{
    Task<OutboundPolicy> PolicyAsync(CancellationToken ct);
    /// <summary>An HTTP client for this tenant's policy (dispose it after use; the handler is shared).</summary>
    Task<HttpClient> ClientAsync(CancellationToken ct, TimeSpan? timeout = null);
    /// <summary>Static URL check (save time): null when allowed, else the error code.</summary>
    Task<string?> CheckUrlAsync(string? url, CancellationToken ct);

    /// <summary>
    /// For non-HTTP protocols (SFTP, syslog): validates the host name (or IP literal), resolves it once and returns an address that passed the
    /// SSRF / allow-list rules. Connect to that address, never to the name, so a second DNS answer can't redirect the connection.
    /// </summary>
    Task<System.Net.IPAddress> ResolveVettedAsync(string? host, CancellationToken ct);
}

internal sealed class OutboundHttp(IntDbContext db, IOptions<IntOptions> options, IOutboundHandlerFactory handlers, IDnsResolver dns) : IOutboundHttp
{
    private OutboundPolicy? _policy;

    public async Task<OutboundPolicy> PolicyAsync(CancellationToken ct)
    {
        if (_policy is not null) return _policy;
        var p = await db.Proxy.AsNoTracking().FirstOrDefaultAsync(ct);
        // A custom proxy applies on-prem only; in SaaS a stored value is ignored.
        return _policy = new OutboundPolicy(options.Value.OnPrem, options.Value.AirGapped, p?.AllowList ?? [], options.Value.OnPrem ? p?.ProxyUrl : null, p?.NoProxy ?? []);
    }

    public async Task<HttpClient> ClientAsync(CancellationToken ct, TimeSpan? timeout = null)
    {
        var policy = await PolicyAsync(ct);
        var guard = new OutboundGuardHandler(policy, dns) { InnerHandler = handlers.Create(policy) };
        // disposeHandler: false keeps the shared pooled handler alive; the guard itself holds nothing to release.
        var client = new HttpClient(guard, disposeHandler: false) { Timeout = timeout ?? TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EPMS-Integrations/1.0");
        return client;
    }

    public async Task<System.Net.IPAddress> ResolveVettedAsync(string? host, CancellationToken ct)
    {
        host = host?.Trim().TrimEnd('.');
        var literal = IPAddress.TryParse(host?.Trim('[', ']'), out var lit);
        if (string.IsNullOrEmpty(host) || (!literal && !ConnectorSpec.HostName().IsMatch(host))) throw new OutboundBlockedException("host_invalid");
        var policy = await PolicyAsync(ct);
        if (policy.AirGapped && !policy.OnPrem) throw new OutboundBlockedException("unavailable_in_deployment");
        if (policy.EnforceAllowList && !SsrfRules.HostAllowed(host, policy.AllowList)) throw new OutboundBlockedException("host_not_allowed");
        IPAddress[] addresses;
        try { addresses = literal ? [lit!] : await dns.ResolveAsync(host, ct); }
        catch (SocketException) { throw new OutboundBlockedException("dns_failed"); }
        if (addresses.Length == 0) throw new OutboundBlockedException("dns_failed");
        foreach (var a in addresses)
            if (SsrfRules.CheckAddress(a, host, policy) is { Allowed: false } v) throw new OutboundBlockedException(v.Code!);
        return addresses[0];
    }

    public async Task<string?> CheckUrlAsync(string? url, CancellationToken ct)
    {
        var policy = await PolicyAsync(ct);
        var v = SsrfRules.CheckUrl(url, policy);
        if (!v.Allowed) return v.Code;
        var host = new Uri(url!.Trim()).IdnHost.Trim('[', ']');
        if (IPAddress.TryParse(host, out _)) return null;
        try
        {
            var addresses = await dns.ResolveAsync(host, ct);
            // An unresolvable name is not refused at save time (the receiver may not exist yet); a private answer is.
            return addresses.Select(a => SsrfRules.CheckAddress(a, host, policy)).FirstOrDefault(x => !x.Allowed)?.Code;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}

/// <summary>Small JSON helpers for config columns.</summary>
internal static class JsonCfg
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static JsonObject Parse(string? json) => (string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject) ?? [];

    public static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : o[key]?.ToString();

    public static IReadOnlyDictionary<string, string?> Flat(JsonObject o) =>
        o.ToDictionary(kv => kv.Key, kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : kv.Value?.ToJsonString());

    public static string Write(object value) => JsonSerializer.Serialize(value, Web);

    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
}
