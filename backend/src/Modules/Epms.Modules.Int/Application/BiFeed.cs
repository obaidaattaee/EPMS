using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Amazon.S3;
using Amazon.S3.Model;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Epms.Modules.Rpt.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Renci.SshNet;

namespace Epms.Modules.Int.Application;

/// <summary>CSV and manifest of the BI feed (pure): formula-safe cells (kernel CellSafety), one file per dataset, SHA-256 per file.</summary>
public static class BiFeedFiles
{
    public static string Csv(DatasetResult r)
    {
        var columns = new[] { r.GroupBy }.Concat(r.Fields.Where(f => f != r.GroupBy)).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', columns.Select(CellSafety.Csv)));
        foreach (var row in r.Rows)
            sb.AppendLine(string.Join(',', columns.Select(c => row.TryGetValue(c, out var v) ? Cell(v) : "")));
        return sb.ToString();
    }

    private static string Cell(object? v) => v switch
    {
        null => "",
        string s => CellSafety.Csv(s),
        IFormattable f => CellSafety.Csv(f.ToString(null, CultureInfo.InvariantCulture)),
        _ => CellSafety.Csv(v.ToString()),
    };

    public static JsonObject Manifest(string tenant, DateTimeOffset generatedAt, IEnumerable<(string Dataset, string File, int Rows, byte[] Content)> files) => new()
    {
        ["tenant"] = tenant,
        ["generatedAt"] = generatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        ["format"] = "csv",
        ["files"] = new JsonArray(files.Select(f => (JsonNode?)new JsonObject
        {
            ["dataset"] = f.Dataset, ["file"] = f.File, ["rows"] = f.Rows, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(f.Content)),
        }).ToArray()),
    };
}

/// <summary>Where feed files go (SFTP or S3). Replaceable in tests.</summary>
public interface IBiFeedTarget
{
    Task UploadAsync(ConnectorSettings settings, IReadOnlyList<(string Name, byte[] Content)> files, CancellationToken ct);
    Task<ProbeResult> TestAsync(ConnectorSettings settings, CancellationToken ct);
}

internal sealed class BiFeedTarget(IOutboundHttp outbound) : IBiFeedTarget
{
    public async Task UploadAsync(ConnectorSettings s, IReadOnlyList<(string Name, byte[] Content)> files, CancellationToken ct)
    {
        if (s.Str("target") == "s3")
        {
            if (s.Str("host") is { Length: > 0 } endpoint && await outbound.CheckUrlAsync($"https://{endpoint}/", ct) is { } blocked) throw new BiFeedException(blocked);
            // Every S3 connection goes through the tenant's guarded handler, which re-checks the connected address (no DNS rebinding).
            var guarded = await outbound.ClientAsync(ct);
            using var s3 = new AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(s.Str("username") ?? "", s.Secret("password") ?? ""),
                new AmazonS3Config
                {
                    ServiceURL = s.Str("host") is { Length: > 0 } h ? $"https://{h}" : null, ForcePathStyle = true,
                    HttpClientFactory = new GuardedS3HttpClientFactory(guarded),
                });
            foreach (var (name, content) in files)
                await s3.PutObjectAsync(new PutObjectRequest
                {
                    BucketName = s.Str("bucket"), Key = Combine(s.Str("path"), name), InputStream = new MemoryStream(content),
                }, ct);
            return;
        }
        using var sftp = Sftp(s, await outbound.ResolveVettedAsync(s.Str("host"), ct));
        await sftp.ConnectAsync(ct);
        foreach (var (name, content) in files)
        {
            using var ms = new MemoryStream(content);
            await sftp.UploadFileAsync(ms, Combine(s.Str("path"), name), ct);
        }
        sftp.Disconnect();
    }

    public async Task<ProbeResult> TestAsync(ConnectorSettings s, CancellationToken ct)
    {
        if (s.Str("target") == "s3") return new ProbeResult(!string.IsNullOrEmpty(s.Str("bucket")), s.Str("bucket") is null ? "not_configured" : null, null);
        using var sftp = Sftp(s, await outbound.ResolveVettedAsync(s.Str("host"), ct));
        await sftp.ConnectAsync(ct);
        var ok = sftp.IsConnected;
        sftp.Disconnect();
        return new ProbeResult(ok, ok ? null : "connection_failed", null);
    }

    /// <summary>Connects to the vetted address (resolved and SSRF-checked once by the caller), never to the name.</summary>
    internal static SftpClient Sftp(ConnectorSettings s, System.Net.IPAddress address) =>
        new(address.ToString(), s.Int("port") ?? 22, s.Str("username") ?? "", s.Secret("password") ?? "");

    private static string Combine(string? dir, string name) => string.IsNullOrWhiteSpace(dir) ? name : $"{dir.TrimEnd('/')}/{name}";
}

/// <summary>
/// Who may point the BI feed at a run-as account (security review): the feed exports what that account's reporting scope shows, so the admin
/// who sets it must hold that scope too (the same `rpt.view` scopes, or `all`). The setter is stored and re-checked before every run.
/// </summary>
internal static class BiRunAs
{
    public const string Permission = "rpt.view", SetByField = "runAsSetBy";

    public static bool Covers(ResolvedPrincipal setter, ResolvedPrincipal runAs)
    {
        if (setter.Status != "active") return false;
        var need = runAs.Permissions.TryGetValue(Permission, out var r) ? r : new HashSet<string>();
        var have = setter.Permissions.TryGetValue(Permission, out var h) ? h : new HashSet<string>();
        return need.Count == 0 || have.Contains(Epms.Kernel.Security.Scope.All) || need.All(have.Contains);
    }
}

public sealed class BiFeedException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>
/// BI data feed (INT-10, RPT-05): hourly check, runs once a day at the connector's hour (tenant time). Each dataset is computed as the feed's
/// service account (its reporting scope applies), written as CSV with a manifest, uploaded to SFTP/S3; a feed_run records the result.
/// </summary>
internal sealed class BiFeedJob(IntDbContext db, IConnectorSettingsReader connectors, IntRunAs runAs, IBiFeedTarget target, IUnitOfWork uow, IClock clock,
    ITenantContext tenant, ILogger<BiFeedJob> logger, IPrincipalResolver principals) : ITenantJob
{
    public const string Feed = "bi";

    public async Task RunAsync(TenantJobContext context, CancellationToken ct) => await RunAsync(force: false, ct);

    internal async Task<FeedRun?> RunAsync(bool force, CancellationToken ct)
    {
        var s = await connectors.GetAsync(ConnectorKinds.BiFeed, ct);
        if (s is null) return null;
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(tenant.Tenant?.TimeZone ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(clock.UtcNow, tz);
        if (!force)
        {
            if (local.Hour != (s.Int("hour") ?? 6)) return null;
            var dayStart = clock.UtcNow.AddHours(-local.Hour - 1);
            if (await db.FeedRuns.AnyAsync(r => r.Feed == Feed && r.Status == "success" && r.StartedAt >= dayStart, ct)) return null;
        }
        var run = new FeedRun { Id = Guid.CreateVersion7(), Feed = Feed, StartedAt = clock.UtcNow, Status = "running", Target = $"{s.Str("target")}://{s.Str("host") ?? s.Str("bucket")}/{s.Str("path")}" };
        try
        {
            if (!Guid.TryParse(s.Str("runAsUserId"), out var runAs1)) throw new BiFeedException("run_as_missing");
            // Re-checked every run: the admin who set the run-as account must still be active and still hold its reporting scope.
            if (!Guid.TryParse(s.Str(BiRunAs.SetByField), out var setBy)
                || await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, setBy.ToString()), ct) is not { } setter
                || await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, runAs1.ToString()), ct) is not { } runAsPrincipal
                || !BiRunAs.Covers(setter, runAsPrincipal))
                throw new BiFeedException("run_as_not_authorized");
            var datasets = (s.Config["datasets"] as JsonArray)?.Select(x => x?.GetValue<string>()).OfType<string>().ToList() ?? [];
            var stamp = local.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var (ok, files) = await runAs.ExecuteAsync(runAs1, "bi-feed", async (sp, _) =>
            {
                var reg = sp.GetRequiredService<IReportDataset>();
                var list = new List<(string Dataset, string File, int Rows, byte[] Content)>();
                foreach (var key in datasets)
                {
                    var def = reg.Definitions.FirstOrDefault(d => d.Key == key) ?? throw new BiFeedException("unknown_dataset");
                    var group = def.Fields.FirstOrDefault(f => f.Groupable)?.Key ?? throw new BiFeedException("unknown_dataset");
                    var result = await reg.QueryAsync(new DatasetQuery(key, group, def.Fields.Where(f => f.Measure).Select(f => f.Key).ToList(), null, 10_000), ct);
                    var content = Encoding.UTF8.GetBytes(BiFeedFiles.Csv(result));
                    list.Add((key, $"{key}-{stamp}.csv", result.Rows.Count, content));
                }
                return list;
            }, ct);
            if (!ok) throw new BiFeedException("run_as_inactive");
            var manifest = Encoding.UTF8.GetBytes(BiFeedFiles.Manifest(tenant.Tenant!.Slug, clock.UtcNow, files!).ToJsonString());
            await target.UploadAsync(s, [.. files!.Select(f => (f.File, f.Content)), ($"manifest-{stamp}.json", manifest)], ct);
            (run.Status, run.Rows) = ("success", files!.Sum(f => f.Rows));
            await connectors.ReportAsync(ConnectorKinds.BiFeed, true, null, ct);
        }
        catch (Exception e) when (e is BiFeedException or IOException or System.Net.Sockets.SocketException or Renci.SshNet.Common.SshException or AmazonS3Exception
                                      or Epms.Kernel.Api.EpmsProblemException)
        {
            var code = e is BiFeedException b ? b.Code : e is Epms.Kernel.Api.EpmsProblemException p ? p.Code : "upload_failed";
            (run.Status, run.Error) = ("failed", code);
            await connectors.ReportAsync(ConnectorKinds.BiFeed, false, code, ct);
            logger.LogWarning("BI feed failed: {Code}", code);
        }
        run.FinishedAt = clock.UtcNow;
        await uow.ExecuteAsync(_ => { db.FeedRuns.Add(run); return Task.CompletedTask; }, ct);
        return run;
    }
}

/// <summary>Hands the AWS SDK the tenant's SSRF-guarded HttpClient instead of letting it build its own unguarded one.</summary>
internal sealed class GuardedS3HttpClientFactory(HttpClient client) : Amazon.Runtime.HttpClientFactory
{
    public override HttpClient CreateHttpClient(Amazon.Runtime.IClientConfig clientConfig) => client;
    public override bool UseSDKHttpClientCaching(Amazon.Runtime.IClientConfig clientConfig) => false;
    public override bool DisposeHttpClientsAfterUse(Amazon.Runtime.IClientConfig clientConfig) => false;
}
