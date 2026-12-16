using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Int.Application;

/// <summary>Config fields and secret names of each connector kind; values are validated per type before they are stored.</summary>
public static partial class ConnectorSpec
{
    public sealed record Field(string Name, string Type, bool Required = false);

    public sealed record Kind(string Key, IReadOnlyList<Field> Config, IReadOnlyList<string> Secrets, IReadOnlyList<string> RequiredSecrets);

    private static Kind K(string key, Field[] config, string[] secrets, string[]? requiredSecrets = null) => new(key, config, secrets, requiredSecrets ?? secrets);

    public static readonly IReadOnlyDictionary<string, Kind> All = new[]
    {
        K(ConnectorKinds.Teams, [new("appId", "string", true), new("azureTenantId", "string", true)], ["appPassword"]),
        K(ConnectorKinds.Slack, [new("teamId", "string", true), new("appId", "string")], ["botToken", "signingSecret"]),
        K(ConnectorKinds.SharePoint, [new("azureTenantId", "string", true), new("clientId", "string", true), new("siteUrl", "url", true)], ["clientSecret"]),
        K(ConnectorKinds.GDrive, [new("serviceAccountEmail", "string", true), new("delegatedUser", "string"), new("folderId", "string")], ["serviceAccountKey"]),
        K(ConnectorKinds.ServiceNow, [new("instanceUrl", "url", true), new("username", "string", true), new("table", "string")], ["password", "callbackSecret"],
            ["password"]),
        K(ConnectorKinds.Jira, [new("baseUrl", "url", true), new("email", "string", true), new("projectKey", "string", true), new("issueType", "string")],
            ["apiToken", "callbackSecret"], ["apiToken"]),
        K(ConnectorKinds.LmsLti, [new("issuer", "string", true), new("clientId", "string", true), new("deploymentId", "string", true), new("loginUrl", "url", true),
            new("launchUrl", "url", true), new("jwksUrl", "url")], ["callbackSecret"], []),
        K(ConnectorKinds.DocuSign, [new("accountId", "string", true), new("baseUrl", "url", true), new("integrationKey", "string", true), new("userId", "string", true)],
            ["privateKey"]),
        K(ConnectorKinds.SiemSyslog, [new("host", "host", true), new("port", "int", true), new("tls", "bool"), new("caPem", "text"), new("appName", "string")], [], []),
        K(ConnectorKinds.SiemWebhook, [new("url", "url", true)], ["hmacSecret"]),
        K(ConnectorKinds.BiFeed, [new("target", "string", true), new("host", "host"), new("port", "int"), new("path", "string"), new("username", "string"),
            new("bucket", "string"), new("datasets", "list", true), new("hour", "int"), new("runAsUserId", "string")], ["password"], []),
        K(ConnectorKinds.Grc, [new("baseUrl", "url", true)], ["apiKey"]),
    }.ToDictionary(k => k.Key);

    [GeneratedRegex(@"^(?=.{1,253}$)([a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$")]
    public static partial Regex HostName();
}

public sealed record ConnectorDto(string Kind, string Status, JsonObject Config, IReadOnlyList<string> SecretsSet, IReadOnlyList<string> SecretFields,
    DateTimeOffset? LastOkAt, string? LastError, bool InPlan, bool AvailableInDeployment, DateTimeOffset? UpdatedAt);

public sealed record ConnectorRequest(JsonObject? Config, Dictionary<string, string>? Secrets);

public sealed record ConnectorTestResult(bool Ok, string? Code, string? Message, ConnectorDto Connector);

/// <summary>Decrypted settings of a connected connector (used by the adapters; never returned by the API, never logged).</summary>
public sealed record ConnectorSettings(string Kind, JsonObject Config, IReadOnlyDictionary<string, string> Secrets)
{
    public string? Str(string key) => JsonCfg.Str(Config, key);
    public int? Int(string key) => Config[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : int.TryParse(Str(key), out var j) ? j : null;
    public bool Bool(string key) => Config[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : bool.TryParse(Str(key), out var c) && c;
    public string? Secret(string key) => Secrets.GetValueOrDefault(key);
}

public sealed record ProbeResult(bool Ok, string? Code, string? Message);

/// <summary>Connection test per connector kind (each adapter registers one). Must not log or echo secrets.</summary>
public interface IConnectorProbe
{
    string Kind { get; }
    Task<ProbeResult> TestAsync(ConnectorSettings settings, CancellationToken ct);
}

/// <summary>Reads a connector's settings for adapters and records their health (last OK / last error).</summary>
public interface IConnectorSettingsReader
{
    /// <summary>The settings when the connector is connected (or in error) and usable in this deployment; null otherwise.</summary>
    Task<ConnectorSettings?> GetAsync(string kind, CancellationToken ct);
    Task ReportAsync(string kind, bool ok, string? error, CancellationToken ct);
}

/// <summary>Connected apps (ADM-09, §7.1a): per-kind settings with secrets in the vault substitute, test connection, disconnect.</summary>
internal sealed class ConnectorService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, SecretBox secrets,
    IOutboundHttp outbound, IFeatureFlags flags, IOptions<IntOptions> options, IEnumerable<IConnectorProbe> probes, IPrincipalResolver principals)
    : IConnectorSettingsReader
{
    public async Task<IReadOnlyList<ConnectorDto>> ListAsync(CancellationToken ct)
    {
        access.RequireManage();
        var rows = (await db.Connectors.AsNoTracking().ToListAsync(ct)).ToDictionary(r => r.Kind);
        var list = new List<ConnectorDto>();
        foreach (var kind in ConnectorKinds.All) list.Add(await ToDtoAsync(kind, rows.GetValueOrDefault(kind), ct));
        return list;
    }

    public async Task<ConnectorDto> PutAsync(string kind, ConnectorRequest body, CancellationToken ct)
    {
        access.RequireManage();
        var spec = Spec(kind);
        if (!Available(kind)) throw new ConflictException("unavailable_in_deployment");
        if (!await InPlanAsync(kind, ct)) throw new EpmsProblemException(403, "not_in_plan");
        var config = await ValidateAsync(spec, body.Config ?? [], ct);
        if (kind == ConnectorKinds.BiFeed) await CheckRunAsAsync(config, ct);
        var row = await uow.ExecuteAsync(async c =>
        {
            var r = await db.Connectors.FirstOrDefaultAsync(x => x.Kind == kind, c);
            var now = clock.UtcNow;
            var created = r is null;
            r ??= new Connector { Id = Guid.CreateVersion7(), Kind = kind, CreatedAt = now, CreatedBy = access.MeOrNull };
            var before = created ? null : new { config = JsonCfg.Parse(r.Config), r.SecretsSet, r.Status };
            var (blob, set) = await secrets.MergeAsync(r.SecretEnc, body.Secrets, spec.Secrets, c);
            var missing = spec.RequiredSecrets.Where(s => !set.Contains(s)).ToList();
            if (missing.Count > 0) throw new ValidationFailedException(missing.ToDictionary(m => $"secrets.{m}", _ => new[] { "required" }));
            (r.Config, r.SecretEnc, r.SecretsSet, r.UpdatedAt) = (config.ToJsonString(), blob, set, now);
            if (r.Status is ConnectorStatus.NotConnected or ConnectorStatus.Disabled) r.Status = ConnectorStatus.Connected;
            if (created) db.Connectors.Add(r); else r.Version++;
            // Secrets: names only, never values (SDC-17).
            audit.Record(created ? "int.connector.connected" : "int.connector.updated", "int.connector", kind, before,
                new { config = JsonCfg.Parse(r.Config), r.SecretsSet, r.Status });
            return r;
        }, ct);
        return await ToDtoAsync(kind, row, ct);
    }

    public async Task<ConnectorTestResult> TestAsync(string kind, CancellationToken ct)
    {
        access.RequireManage();
        Spec(kind);
        var settings = await GetAsync(kind, ct) ?? throw new NotFoundException("connector_not_connected");
        ProbeResult result;
        var probe = probes.FirstOrDefault(p => p.Kind == kind);
        try
        {
            result = probe is null ? new ProbeResult(true, null, null) : await probe.TestAsync(settings, ct);
        }
        catch (OutboundBlockedException e) { result = new ProbeResult(false, e.Code, null); }
        catch (HttpRequestException) { result = new ProbeResult(false, "connection_failed", null); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { result = new ProbeResult(false, "timeout", null); }
        await ReportAsync(kind, result.Ok, result.Ok ? null : result.Code ?? "connection_failed", ct);
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("int.connector.tested", "int.connector", kind, after: new { result.Ok, result.Code });
            return Task.CompletedTask;
        }, ct);
        var row = await db.Connectors.AsNoTracking().FirstOrDefaultAsync(x => x.Kind == kind, ct);
        return new ConnectorTestResult(result.Ok, result.Code, result.Message, await ToDtoAsync(kind, row, ct));
    }

    public async Task DeleteAsync(string kind, CancellationToken ct)
    {
        access.RequireManage();
        Spec(kind);
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Connectors.FirstOrDefaultAsync(x => x.Kind == kind, c) ?? throw new NotFoundException("connector_not_connected");
            db.Connectors.Remove(r);
            audit.Record("int.connector.disconnected", "int.connector", kind, before: new { config = JsonCfg.Parse(r.Config), r.SecretsSet });
        }, ct);
    }

    public async Task<ConnectorSettings?> GetAsync(string kind, CancellationToken ct)
    {
        if (!Available(kind)) return null;
        var r = await db.Connectors.AsNoTracking().FirstOrDefaultAsync(x => x.Kind == kind, ct);
        if (r is null || r.Status is ConnectorStatus.NotConnected or ConnectorStatus.Disabled) return null;
        return new ConnectorSettings(kind, JsonCfg.Parse(r.Config), await secrets.OpenAsync(r.SecretEnc, ct));
    }

    public async Task ReportAsync(string kind, bool ok, string? error, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var msg = error is null ? null : error.Length > 500 ? error[..500] : error;
        if (ok)
            await db.Connectors.Where(x => x.Kind == kind && x.Status != ConnectorStatus.Disabled)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ConnectorStatus.Connected).SetProperty(x => x.LastOkAt, now).SetProperty(x => x.LastError, (string?)null), ct);
        else
            await db.Connectors.Where(x => x.Kind == kind && x.Status != ConnectorStatus.Disabled)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ConnectorStatus.Error).SetProperty(x => x.LastError, msg), ct);
    }

    /// <summary>BI feed run-as (security review): the caller must hold the run-as account's reporting scope; the setter is recorded server-side.</summary>
    private async Task CheckRunAsAsync(JsonObject config, CancellationToken ct)
    {
        config.Remove(BiRunAs.SetByField);
        if (!Guid.TryParse(JsonCfg.Str(config, "runAsUserId"), out var runAsId)) return;
        var me = access.Me;
        if (runAsId != me)
        {
            var runAs = await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, runAsId.ToString()), ct);
            var caller = await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, me.ToString()), ct);
            if (runAs is null || caller is null || !BiRunAs.Covers(caller, runAs))
                throw new EpmsProblemException(422, "run_as_not_grantable", new Dictionary<string, string[]> { ["config.runAsUserId"] = ["run_as_not_grantable"] });
        }
        config[BiRunAs.SetByField] = me.ToString();
    }

    private bool Available(string kind) => !(options.Value.AirGapped && ConnectorKinds.Cloud.Contains(kind));

    private async Task<bool> InPlanAsync(string kind, CancellationToken ct) =>
        ConnectorKinds.FlagOf(kind) is not { } flag || await flags.IsEnabledAsync(flag, ct);

    private static ConnectorSpec.Kind Spec(string kind) => ConnectorSpec.All.GetValueOrDefault(kind) ?? throw new NotFoundException("connector_kind_unknown");

    private async Task<ConnectorDto> ToDtoAsync(string kind, Connector? r, CancellationToken ct)
    {
        var spec = Spec(kind);
        var available = Available(kind);
        return new ConnectorDto(kind, r?.Status ?? ConnectorStatus.NotConnected, r is null ? [] : JsonCfg.Parse(r.Config), r?.SecretsSet ?? [], spec.Secrets,
            r?.LastOkAt, r?.LastError, await InPlanAsync(kind, ct), available, r?.UpdatedAt);
    }

    /// <summary>Keeps known fields only, checks types, and runs URL fields through the SSRF guard (private targets refused in SaaS).</summary>
    private async Task<JsonObject> ValidateAsync(ConnectorSpec.Kind spec, JsonObject input, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var output = new JsonObject();
        foreach (var f in spec.Config)
        {
            var node = input.FirstOrDefault(kv => kv.Key == f.Name).Value;
            var text = node is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : node is JsonValue ? node.ToJsonString() : null;
            var empty = node is null || (text is not null && text.Length == 0) || node is JsonArray { Count: 0 };
            if (empty)
            {
                if (f.Required) errors[$"config.{f.Name}"] = ["required"];
                continue;
            }
            switch (f.Type)
            {
                case "url":
                    if (await outbound.CheckUrlAsync(text, ct) is { } code) errors[$"config.{f.Name}"] = [code];
                    else output[f.Name] = text;
                    break;
                case "host":
                    if (text is null || !ConnectorSpec.HostName().IsMatch(text) && !System.Net.IPAddress.TryParse(text, out _)) errors[$"config.{f.Name}"] = ["host_invalid"];
                    else if (await outbound.CheckUrlAsync($"https://{text}/", ct) is { } hc) errors[$"config.{f.Name}"] = [hc];
                    else output[f.Name] = text;
                    break;
                case "int":
                    if (int.TryParse(text, out var i) && i is >= 0 and <= 65535) output[f.Name] = i; else errors[$"config.{f.Name}"] = ["invalid"];
                    break;
                case "bool":
                    if (bool.TryParse(text, out var b)) output[f.Name] = b; else errors[$"config.{f.Name}"] = ["invalid"];
                    break;
                case "list":
                    var items = (node as JsonArray)?.Select(x => x?.GetValue<string>()?.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToArray()
                                ?? text?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
                    output[f.Name] = new JsonArray(items.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                    break;
                case "text":
                    if (text!.Length > 20_000) errors[$"config.{f.Name}"] = ["too_long"]; else output[f.Name] = text;
                    break;
                default:
                    if (text!.Length > 500) errors[$"config.{f.Name}"] = ["too_long"]; else output[f.Name] = text;
                    break;
            }
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        return output;
    }
}

public sealed record ProxyDto(string? ProxyUrl, IReadOnlyList<string> AllowList, IReadOnlyList<string> NoProxy, bool AirGapped, bool OnPrem);

public sealed record ProxyRequest(string? ProxyUrl, IReadOnlyList<string>? AllowList, IReadOnlyList<string>? NoProxy);

/// <summary>COM-03: outbound proxy and allow-list. On-prem only lets allow-listed hosts reach private addresses; SaaS keeps the SSRF guard.</summary>
internal sealed class ProxyService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, IOptions<IntOptions> options,
    IDnsResolver dns)
{
    private async Task<string?> ProxyAddressErrorAsync(string host, CancellationToken ct)
    {
        System.Net.IPAddress[] addresses;
        try { addresses = System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var lit) ? [lit] : await dns.ResolveAsync(host, ct); }
        catch (System.Net.Sockets.SocketException) { return "dns_failed"; }
        if (addresses.Length == 0) return "dns_failed";
        return addresses.Any(a => !SsrfRules.ProxyAddressAllowed(a)) ? "url_not_allowed" : null;
    }

    public async Task<ProxyDto> GetAsync(CancellationToken ct)
    {
        access.RequireManage();
        var p = await db.Proxy.AsNoTracking().FirstOrDefaultAsync(ct);
        return new ProxyDto(p?.ProxyUrl, p?.AllowList ?? [], p?.NoProxy ?? [], options.Value.AirGapped, options.Value.OnPrem);
    }

    public async Task<ProxyDto> PutAsync(ProxyRequest body, CancellationToken ct)
    {
        access.RequireManage();
        var errors = new Dictionary<string, string[]>();
        var url = string.IsNullOrWhiteSpace(body.ProxyUrl) ? null : body.ProxyUrl.Trim();
        if (url is not null && (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(u.UserInfo)))
            errors["proxyUrl"] = ["url_invalid"];
        // A proxy sees every outbound call, so it is an on-prem setting only (SaaS egress is fixed by the platform), and its address is checked
        // like any target: private addresses are fine on-prem, link-local / metadata ranges never.
        else if (url is not null && !options.Value.OnPrem) errors["proxyUrl"] = ["proxy_not_allowed"];
        else if (url is not null && await ProxyAddressErrorAsync(new Uri(url).IdnHost, ct) is { } bad) errors["proxyUrl"] = [bad];
        static string[] Clean(IReadOnlyList<string>? l) => (l ?? []).Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().Take(200).ToArray();
        var allow = Clean(body.AllowList);
        var noProxy = Clean(body.NoProxy);
        if (allow.Any(a => a.Length > 253 || a.Contains(' ') || a.Contains("://"))) errors["allowList"] = ["invalid"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        await uow.ExecuteAsync(async c =>
        {
            var p = await db.Proxy.FirstOrDefaultAsync(c);
            var before = p is null ? null : new { p.ProxyUrl, p.AllowList, p.NoProxy };
            if (p is null) db.Proxy.Add(p = new ProxySetting());
            (p.ProxyUrl, p.AllowList, p.NoProxy, p.UpdatedAt, p.UpdatedBy) = (url, allow, noProxy, clock.UtcNow, access.MeOrNull);
            audit.Record("int.proxy.updated", "int.proxy", "proxy", before, new { p.ProxyUrl, p.AllowList, p.NoProxy });
        }, ct);
        return await GetAsync(ct);
    }
}
