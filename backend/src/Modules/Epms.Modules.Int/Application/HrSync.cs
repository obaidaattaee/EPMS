using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Renci.SshNet;

namespace Epms.Modules.Int.Application;

// ── DTOs ────────────────────────────────────────────────────────────────────────────────────────────────────────────

public sealed record HrSourceDto(Guid Id, string Kind, string Vendor, string ScheduleCron, IReadOnlyDictionary<string, string> Mapping, JsonObject Config,
    IReadOnlyList<string> SecretsSet, bool Enabled, decimal SafetyThresholdPct);

public sealed record HrSourceRequest(string? Kind, string? Vendor, string? ScheduleCron, Dictionary<string, string>? Mapping, JsonObject? Config,
    Dictionary<string, string>? Secrets, bool? Enabled, decimal? SafetyThresholdPct);

public sealed record HrPreview(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

public sealed record HrSourceTestResult(bool Ok, string? Code, string? Message, HrPreview? Preview);

public sealed record HrRunDto(Guid Id, string Trigger, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status, int Records, int Joiners, int Movers,
    int Leavers, int Warnings, int Errors, string SourceLabel, string? ErrorCode);

public sealed record HrDiffValue(string? From, string? To);

public sealed record HrItemDto(Guid Id, Guid RunId, DateTimeOffset At, string EmployeeNo, string? Name, PersonRef? User, string Event,
    IReadOnlyDictionary<string, HrDiffValue> Diff, string EffectKey, JsonObject EffectParams, string Status, string? ErrorCode, PersonRef? OverrideBy,
    DateTimeOffset? OverrideAt);

public sealed record HrRunRequest(Guid? FileId);

public sealed record HrOverrideRequest(string? ManagerEmail, string? OrgUnitCode, string? JobTitleEn, string? Location);

public sealed record HrWeek(string WeekStart, int Joiners, int Movers, int Leavers);

/// <summary>HR source settings (one per tenant) and its connection test with a preview of the first five rows.</summary>
internal sealed class HrSourceService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, SecretBox secrets,
    HrFileReader reader)
{
    internal static readonly string[] SecretNames = ["password", "privateKey", "apiToken"];
    private static readonly string[] ConfigFields = ["host", "port", "path", "username", "hostKeyFingerprint", "url", "itemsPath"];

    public async Task<HrSourceDto?> GetAsync(CancellationToken ct)
    {
        access.RequireProvisioning();
        var s = await db.HrSources.AsNoTracking().FirstOrDefaultAsync(ct);
        return s is null ? null : ToDto(s);
    }

    public async Task<HrSourceDto> PutAsync(HrSourceRequest body, CancellationToken ct)
    {
        access.RequireProvisioning();
        var errors = new Dictionary<string, string[]>();
        var kind = body.Kind ?? HrSourceKinds.SftpCsv;
        if (!HrSourceKinds.All.Contains(kind)) errors["kind"] = ["invalid"];
        var cron = string.IsNullOrWhiteSpace(body.ScheduleCron) ? "0 6 * * *" : body.ScheduleCron.Trim();
        if (!CronSchedule.IsValid(cron)) errors["scheduleCron"] = ["invalid"];
        var mapping = body.Mapping is { Count: > 0 } m ? m : new Dictionary<string, string>(HrFields.DefaultMapping);
        foreach (var (k, v) in HrMapping.Validate(mapping, null)) errors[k] = v;
        var pct = body.SafetyThresholdPct ?? 10;
        if (pct is <= 0 or > 100) errors["safetyThresholdPct"] = ["out_of_range"];
        var config = new JsonObject();
        foreach (var (k, v) in body.Config ?? [])
        {
            if (!ConfigFields.Contains(k)) { errors[$"config.{k}"] = ["unknown_field"]; continue; }
            var text = v?.ToString().Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (k == "port") { if (int.TryParse(text, out var port) && port is > 0 and < 65536) config[k] = port; else errors["config.port"] = ["invalid"]; }
            else if (text.Length > 1000) errors[$"config.{k}"] = ["too_long"];
            else config[k] = text;
        }
        if (kind == HrSourceKinds.SftpCsv)
            foreach (var r in new[] { "host", "path", "username" }.Where(r => config[r] is null)) errors[$"config.{r}"] = ["required"];
        if (kind == HrSourceKinds.Api && config["url"] is null) errors["config.url"] = ["required"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        await reader.CheckTargetAsync(kind, config, ct);

        var row = await uow.ExecuteAsync(async c =>
        {
            var s = await db.HrSources.FirstOrDefaultAsync(c);
            var now = clock.UtcNow;
            var created = s is null;
            s ??= new HrSource { Id = Guid.CreateVersion7(), CreatedAt = now };
            var before = created ? null : new { s.Kind, s.Vendor, s.ScheduleCron, mapping = JsonCfg.Parse(s.Mapping), config = JsonCfg.Parse(s.Config), s.SecretsSet, s.Enabled };
            var (blob, set) = await secrets.MergeAsync(s.SecretEnc, body.Secrets, SecretNames, c);
            (s.Kind, s.Vendor, s.ScheduleCron, s.Mapping, s.Config, s.SecretEnc, s.SecretsSet, s.Enabled, s.SafetyThresholdPct, s.UpdatedAt, s.UpdatedBy) =
                (kind, body.Vendor?.Trim() ?? "", cron, JsonSerializer.Serialize(mapping), config.ToJsonString(), blob, set, body.Enabled ?? true, pct, now, access.MeOrNull);
            if (created) db.HrSources.Add(s);
            audit.Record("int.hr_source.saved", "int.hr_source", s.Id.ToString(), before,
                new { s.Kind, s.Vendor, s.ScheduleCron, mapping, config, s.SecretsSet, s.Enabled, s.SafetyThresholdPct });
            return s;
        }, ct);
        return ToDto(row);
    }

    public async Task<HrSourceTestResult> TestAsync(CancellationToken ct)
    {
        access.RequireProvisioning();
        var s = await db.HrSources.AsNoTracking().FirstOrDefaultAsync(ct) ?? throw new NotFoundException("hr_source_not_configured");
        if (s.Kind == HrSourceKinds.Scim) return new HrSourceTestResult(true, "scim_push", null, null);
        try
        {
            var (text, note) = await reader.ReadAsync(s, null, ct);
            var table = Csv.Parse(text);
            var mappingErrors = HrMapping.Validate(JsonSerializer.Deserialize<Dictionary<string, string>>(s.Mapping) ?? [], table.Header);
            var preview = new HrPreview(table.Header, table.Rows.Take(5).Select(r => (IReadOnlyList<string>)r).ToList());
            return mappingErrors.Count > 0
                ? new HrSourceTestResult(false, "mapping_invalid", string.Join(", ", mappingErrors.Keys), preview)
                : new HrSourceTestResult(true, null, note, preview);
        }
        catch (HrSourceException e) { return new HrSourceTestResult(false, e.Code, null, null); }
        catch (FormatException e) { return new HrSourceTestResult(false, "csv_invalid", e.Message, null); }
    }

    internal static HrSourceDto ToDto(HrSource s) => new(s.Id, s.Kind, s.Vendor, s.ScheduleCron,
        JsonSerializer.Deserialize<Dictionary<string, string>>(s.Mapping) ?? [], JsonCfg.Parse(s.Config), s.SecretsSet, s.Enabled, s.SafetyThresholdPct);

    internal static string Label(HrSource? s) => s is null ? "CSV upload" : s.Kind switch
    {
        HrSourceKinds.SftpCsv => $"SFTP CSV{(s.Vendor.Length > 0 ? $" ({s.Vendor})" : "")}",
        HrSourceKinds.Api => $"API{(s.Vendor.Length > 0 ? $" ({s.Vendor})" : "")}",
        _ => "SCIM",
    };
}

/// <summary>A source read failure with a safe code (no secrets, no server banners).</summary>
public sealed class HrSourceException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>
/// Reads the HR file: an uploaded CSV (kernel files), SFTP (SSH.NET; the host key must match the pinned SHA-256 fingerprint when one is set) or
/// a REST endpoint returning a JSON array of flat objects. SFTP targets pass the same SSRF/allow-list rules as HTTP connectors.
/// </summary>
internal sealed class HrFileReader(IFileService files, SecretBox secrets, IOutboundHttp outbound)
{
    public async Task CheckTargetAsync(string kind, JsonObject config, CancellationToken ct)
    {
        var target = kind switch
        {
            HrSourceKinds.SftpCsv => $"https://{JsonCfg.Str(config, "host")}/",
            HrSourceKinds.Api => JsonCfg.Str(config, "url"),
            _ => null,
        };
        if (target is not null && await outbound.CheckUrlAsync(target, ct) is { } code)
            throw new ValidationFailedException(new Dictionary<string, string[]> { [kind == HrSourceKinds.Api ? "config.url" : "config.host"] = [code] });
    }

    /// <summary>The CSV text and an optional note (e.g. the server's key fingerprint when none is pinned).</summary>
    public async Task<(string Text, string? Note)> ReadAsync(HrSource? source, Guid? fileId, CancellationToken ct)
    {
        if (fileId is { } id)
        {
            try
            {
                var (content, _, _) = await files.OpenReadAsync(id, ct);
                await using (content)
                using (var sr = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    return (await sr.ReadToEndAsync(ct), null);
            }
            catch (Exception e) when (e is not OperationCanceledException) { throw new HrSourceException("file_not_available"); }
        }
        if (source is null) throw new HrSourceException("hr_source_not_configured");
        var config = JsonCfg.Parse(source.Config);
        var secret = await secrets.OpenAsync(source.SecretEnc, ct);
        return source.Kind switch
        {
            HrSourceKinds.SftpCsv => await SftpAsync(config, secret, ct),
            HrSourceKinds.Api => (await ApiAsync(config, secret, ct), null),
            _ => throw new HrSourceException("scim_push"),
        };
    }

    private async Task<(string, string?)> SftpAsync(JsonObject config, IReadOnlyDictionary<string, string> secret, CancellationToken ct)
    {
        var host = JsonCfg.Str(config, "host")!;
        // Resolved once and checked; the client connects to that vetted address (no second lookup). The host key pin still identifies the server.
        System.Net.IPAddress address;
        try { address = await outbound.ResolveVettedAsync(host, ct); }
        catch (OutboundBlockedException e) { throw new HrSourceException(e.Code); }
        var port = int.TryParse(JsonCfg.Str(config, "port"), out var p) ? p : 22;
        var user = JsonCfg.Str(config, "username") ?? "";
        var pin = JsonCfg.Str(config, "hostKeyFingerprint");
        AuthenticationMethod auth = secret.TryGetValue("privateKey", out var pk)
            ? new PrivateKeyAuthenticationMethod(user, new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(pk))))
            : new PasswordAuthenticationMethod(user, secret.GetValueOrDefault("password") ?? "");
        string? seen = null;
        using var client = new SftpClient(new ConnectionInfo(address.ToString(), port, user, auth) { Timeout = TimeSpan.FromSeconds(15) });
        client.HostKeyReceived += (_, e) =>
        {
            seen = e.FingerPrintSHA256;
            e.CanTrust = pin is null || string.Equals(pin.Replace("SHA256:", ""), seen, StringComparison.Ordinal);
        };
        try
        {
            await client.ConnectAsync(ct);
            using var ms = new MemoryStream();
            await Task.Run(() => client.DownloadFile(JsonCfg.Str(config, "path") ?? "", ms), ct);
            client.Disconnect();
            return (Encoding.UTF8.GetString(ms.ToArray()), pin is null ? $"host_key_not_pinned:SHA256:{seen}" : null);
        }
        catch (Renci.SshNet.Common.SshConnectionException) { throw new HrSourceException(pin is not null && seen is not null ? "host_key_mismatch" : "connection_failed"); }
        catch (Renci.SshNet.Common.SshAuthenticationException) { throw new HrSourceException("authentication_failed"); }
        catch (Renci.SshNet.Common.SftpPathNotFoundException) { throw new HrSourceException("file_not_found"); }
        catch (System.Net.Sockets.SocketException) { throw new HrSourceException("connection_failed"); }
    }

    private async Task<string> ApiAsync(JsonObject config, IReadOnlyDictionary<string, string> secret, CancellationToken ct)
    {
        using var http = await outbound.ClientAsync(ct, TimeSpan.FromSeconds(60));
        using var req = new HttpRequestMessage(HttpMethod.Get, JsonCfg.Str(config, "url"));
        if (secret.TryGetValue("apiToken", out var token)) req.Headers.Authorization = new("Bearer", token);
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (OutboundBlockedException e) { throw new HrSourceException(e.Code); }
        catch (HttpRequestException) { throw new HrSourceException("connection_failed"); }
        using (res)
        {
            if (!res.IsSuccessStatusCode) throw new HrSourceException($"http_{(int)res.StatusCode}");
            var node = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
            var itemsPath = JsonCfg.Str(config, "itemsPath");
            var array = node as JsonArray ?? (itemsPath is not null ? node?[itemsPath] : node?["items"] ?? node?["data"] ?? node?["value"]) as JsonArray
                        ?? throw new HrSourceException("api_response_invalid");
            return JsonToCsv(array);
        }
    }

    /// <summary>A JSON array of flat objects as CSV (columns = union of keys, in first-seen order).</summary>
    internal static string JsonToCsv(JsonArray array)
    {
        var cols = new List<string>();
        foreach (var o in array.OfType<JsonObject>()) foreach (var (k, _) in o) if (!cols.Contains(k)) cols.Add(k);
        static string Q(string? v) => v is null ? "" : v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        var sb = new StringBuilder(string.Join(',', cols.Select(Q))).Append('\n');
        foreach (var o in array.OfType<JsonObject>())
            sb.Append(string.Join(',', cols.Select(c => Q(o[c] is JsonValue v && v.TryGetValue<string>(out var s) ? s : o[c]?.ToJsonString())))).Append('\n');
        return sb.ToString();
    }
}

/// <summary>
/// Runs, items, confirmation, overrides and the chart (ADM-02, §7.2). A run is a background job; at most one runs (or waits for confirmation)
/// per tenant.
/// </summary>
internal sealed class HrSyncService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, IJobScheduler jobs,
    ITenantContext tenant, IUserDirectory users, IFileService files, HrEffects effects) : IHrSyncStatus
{
    public async Task<HrRunDto> StartAsync(HrRunRequest body, CancellationToken ct)
    {
        access.RequireProvisioning();
        if (body.FileId is { } fid && await files.GetOwnUploadAsync(fid, ct) is null) throw new NotFoundException("file_not_found");
        return ToDto(await StartRunAsync(body.FileId is null ? "manual" : "upload", body.FileId, access.MeOrNull, ct));
    }

    internal async Task<HrSyncRun> StartRunAsync(string trigger, Guid? fileId, Guid? by, CancellationToken ct)
    {
        var source = await db.HrSources.AsNoTracking().FirstOrDefaultAsync(ct);
        if (fileId is null && source is null) throw new ConflictException("hr_source_not_configured");
        if (await db.HrRuns.AnyAsync(r => r.Status == HrRunStatus.Running || r.Status == HrRunStatus.AwaitingConfirmation, ct))
            throw new ConflictException("sync_running");
        var run = new HrSyncRun
        {
            Id = Guid.CreateVersion7(), SourceId = source?.Id, Trigger = trigger, FileId = fileId, StartedAt = clock.UtcNow, Status = HrRunStatus.Running,
            SourceLabel = fileId is null ? HrSourceService.Label(source) : "CSV upload", StartedBy = by,
        };
        try
        {
            await uow.ExecuteAsync(_ =>
            {
                db.HrRuns.Add(run);
                audit.Record("int.hr_sync.started", "int.hr_sync_run", run.Id.ToString(), after: new { run.Trigger, run.FileId });
                uow.AfterCommit(() => jobs.EnqueueForTenant<HrSyncJob>(tenant.TenantId, $"hr:{run.Id}:read", new HrSyncJob.Args(run.Id, false)));
                return Task.CompletedTask;
            }, ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("sync_running");
        }
        return run;
    }

    public async Task<HrRunDto> ConfirmAsync(Guid id, CancellationToken ct)
    {
        access.RequireProvisioning();
        var run = await uow.ExecuteAsync(async c =>
        {
            var r = await db.HrRuns.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("hr_run_not_found");
            if (r.Status != HrRunStatus.AwaitingConfirmation) throw new ConflictException("hr_run_not_awaiting_confirmation");
            (r.Status, r.ConfirmedBy, r.ConfirmedAt, r.ErrorCode) = (HrRunStatus.Running, access.MeOrNull, clock.UtcNow, null);
            audit.Record("int.hr_sync.confirmed", "int.hr_sync_run", r.Id.ToString(), after: new { r.Leavers });
            uow.AfterCommit(() => jobs.EnqueueForTenant<HrSyncJob>(tenant.TenantId, $"hr:{r.Id}:apply", new HrSyncJob.Args(r.Id, true)));
            return r;
        }, ct);
        return ToDto(run);
    }

    public async Task<Page<HrRunDto>> RunsAsync(string? cursor, int? limit, CancellationToken ct)
    {
        access.RequireProvisioning();
        var take = Cursor.Limit(limit);
        var after = Cursor.Decode<RunCursor>(cursor);
        var q = db.HrRuns.AsNoTracking();
        if (after is not null) q = q.Where(r => r.StartedAt < after.At || (r.StartedAt == after.At && r.Id.CompareTo(after.Id) < 0));
        var rows = await q.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(take + 1).ToListAsync(ct);
        var next = rows.Count > take ? Cursor.Encode(new RunCursor(rows[take - 1].StartedAt, rows[take - 1].Id)) : null;
        return new Page<HrRunDto>(rows.Take(take).Select(ToDto).ToList(), next);
    }

    private sealed record RunCursor(DateTimeOffset At, Guid Id);
    private sealed record ItemCursor(DateTimeOffset At, int Seq, Guid Id);

    public async Task<Page<HrItemDto>> ItemsAsync(Guid? runId, string? evt, string? status, DateOnly? from, DateOnly? to, string? cursor, int? limit,
        CancellationToken ct)
    {
        access.RequireProvisioning();
        var take = Cursor.Limit(limit);
        var q = db.HrItems.AsNoTracking();
        if (runId is { } r) q = q.Where(i => i.RunId == r);
        q = string.IsNullOrEmpty(evt) ? q.Where(i => i.Event != JmlEvents.Noop) : q.Where(i => i.Event == evt);
        if (!string.IsNullOrEmpty(status)) q = q.Where(i => i.Status == status);
        if (from is { } f) { var t = new DateTimeOffset(f.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero); q = q.Where(i => i.CreatedAt >= t); }
        if (to is { } u) { var t = new DateTimeOffset(u.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero); q = q.Where(i => i.CreatedAt < t); }
        if (Cursor.Decode<ItemCursor>(cursor) is { } c)
            q = q.Where(i => i.CreatedAt < c.At || (i.CreatedAt == c.At && (i.Seq > c.Seq || (i.Seq == c.Seq && i.Id.CompareTo(c.Id) > 0))));
        var rows = await q.OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Seq).ThenBy(i => i.Id).Take(take + 1).ToListAsync(ct);
        var next = rows.Count > take ? Cursor.Encode(new ItemCursor(rows[take - 1].CreatedAt, rows[take - 1].Seq, rows[take - 1].Id)) : null;
        return new Page<HrItemDto>(await ToDtosAsync(rows.Take(take).ToList(), ct), next);
    }

    public async Task<HrItemDto> OverrideAsync(Guid id, HrOverrideRequest body, CancellationToken ct)
    {
        access.RequireProvisioning();
        var item = await db.HrItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("hr_item_not_found");
        if (item.Status != HrItemStatus.Failed) throw new ConflictException("hr_item_not_failed");
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Put(string field, string? v) { if (!string.IsNullOrWhiteSpace(v)) values[field] = field == HrFields.ManagerEmail ? v.Trim().ToLowerInvariant() : v.Trim(); }
        Put(HrFields.ManagerEmail, body.ManagerEmail);
        Put(HrFields.OrgUnit, body.OrgUnitCode);
        Put(HrFields.JobTitle, body.JobTitleEn);
        Put(HrFields.Location, body.Location);
        if (values.Count == 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["values"] = ["required"] });

        var record = JsonSerializer.Deserialize<Dictionary<string, string>>(item.Record) ?? [];
        foreach (var (k, v) in values) record[k] = v;
        if (values.ContainsKey(HrFields.ManagerEmail)) record.Remove(HrFields.ManagerEmployeeNo);
        var outcome = await effects.ApplyAsync(item, record, ct);
        if (outcome.ErrorCode is { } err)
            throw new EpmsProblemException(422, err, new Dictionary<string, string[]> { [err] = [err] });
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.HrItems.FirstAsync(i => i.Id == id, c);
            (row.Status, row.ErrorCode, row.OverrideBy, row.OverrideAt, row.OverrideValues, row.Record, row.UserId, row.EffectKey, row.EffectParams) =
                (HrItemStatus.Overridden, null, access.MeOrNull, clock.UtcNow, JsonSerializer.Serialize(values), JsonSerializer.Serialize(record), outcome.UserId,
                    outcome.EffectKey, outcome.EffectParams.ToJsonString());
            audit.Record("int.hr_sync.item_overridden", "int.hr_sync_item", row.Id.ToString(), new { item.ErrorCode, item.EmployeeNo }, new { values, row.EffectKey });
        }, ct);
        return (await ToDtosAsync([await db.HrItems.AsNoTracking().FirstAsync(i => i.Id == id, ct)], ct))[0];
    }

    public async Task<IReadOnlyList<HrWeek>> WeeklyAsync(int? weeks, CancellationToken ct)
    {
        access.RequireProvisioning();
        var n = Math.Clamp(weeks ?? 10, 1, 52);
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(tenant.Tenant?.TimeZone ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, tz).DateTime);
        var thisWeek = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // Monday
        var first = thisWeek.AddDays(-7 * (n - 1));
        var since = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
        var runs = await db.HrRuns.AsNoTracking().Where(r => r.StartedAt >= since && (r.Status == HrRunStatus.Success || r.Status == HrRunStatus.Partial))
            .Select(r => new { r.StartedAt, r.Joiners, r.Movers, r.Leavers }).ToListAsync(ct);
        return Enumerable.Range(0, n).Select(i => first.AddDays(7 * i)).Select(w =>
        {
            var inWeek = runs.Where(r =>
            {
                var d = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.StartedAt, tz).DateTime);
                return d >= w && d < w.AddDays(7);
            }).ToList();
            return new HrWeek(w.ToString("yyyy-MM-dd"), inWeek.Sum(r => r.Joiners), inWeek.Sum(r => r.Movers), inWeek.Sum(r => r.Leavers));
        }).ToList();
    }

    public async Task<HrSyncStatusInfo> GetAsync(CancellationToken ct)
    {
        var configured = await db.HrSources.AnyAsync(ct);
        var last = await db.HrRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
        return new HrSyncStatusInfo(configured, last?.StartedAt, last?.Status, last?.Joiners ?? 0, last?.Movers ?? 0, last?.Leavers ?? 0, last?.Errors ?? 0);
    }

    internal static HrRunDto ToDto(HrSyncRun r) => new(r.Id, r.Trigger, r.StartedAt, r.FinishedAt, r.Status, r.Records, r.Joiners, r.Movers, r.Leavers,
        r.Warnings, r.Errors, r.SourceLabel, r.ErrorCode);

    private async Task<IReadOnlyList<HrItemDto>> ToDtosAsync(IReadOnlyList<HrSyncItem> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.UserId).Concat(rows.Select(r => r.OverrideBy)).OfType<Guid>().Distinct().ToList();
        var people = (await users.GetManyAsync(ids, ct)).ToDictionary(u => u.Id);
        PersonRef? P(Guid? id) => id is { } g && people.TryGetValue(g, out var u) ? new PersonRef(u.Id, u.NameEn) : null;
        return rows.Select(r =>
        {
            var diff = (JsonNode.Parse(r.Diff) as JsonObject ?? []).ToDictionary(kv => kv.Key,
                kv => new HrDiffValue(JsonCfg.Str(kv.Value as JsonObject ?? [], "from"), JsonCfg.Str(kv.Value as JsonObject ?? [], "to")));
            return new HrItemDto(r.Id, r.RunId, r.CreatedAt, r.EmployeeNo, r.Name, P(r.UserId), r.Event, diff, r.EffectKey, JsonCfg.Parse(r.EffectParams),
                r.Status == HrItemStatus.Pending ? HrItemStatus.Skipped : r.Status, r.ErrorCode, P(r.OverrideBy), r.OverrideAt);
        }).ToList();
    }
}

public sealed record HrOutcome(string? ErrorCode, Guid? UserId, string EffectKey, JsonObject EffectParams);

/// <summary>
/// Applies one HR change through M01/M02 (joiner: provision; mover/update: provision with the new placement; leaver: deactivate). Each change
/// is its own transaction, so one bad row never blocks the rest; the snapshot moves on only for applied rows (a failed row is retried next run).
/// </summary>
internal sealed class HrEffects(IntDbContext db, IUnitOfWork uow, IUserProvisioning provisioning, IUserDirectory users, IOrgDirectory org, IClock clock,
    ProtectedAccounts protectedAccounts)
{
    public async Task<HrOutcome> ApplyAsync(HrSyncItem item, IReadOnlyDictionary<string, string> record, CancellationToken ct)
    {
        var snap = await db.HrSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.EmployeeNo == item.EmployeeNo, ct);
        try
        {
            if (item.Event == JmlEvents.Leave)
            {
                var userId = snap?.UserId ?? (record.TryGetValue(HrFields.Email, out var em) ? await FindByEmailAsync(em, ct) : null);
                if (userId is null) return Fail("user_not_found");
                if (await protectedAccounts.IsProtectedAsync(userId.Value, ct)) return Fail("protected_account");
                await uow.ExecuteAsync(async c =>
                {
                    await provisioning.DeactivateAsync(userId.Value, "hr_leaver", c);
                    await SaveSnapshotAsync(item.EmployeeNo, record, userId, false, c);
                }, ct);
                return new HrOutcome(null, userId, "access_removed", []);
            }

            if (!record.ContainsKey(HrFields.Email) || !record.ContainsKey(HrFields.NameEn)) return Fail("invalid_row");
            // HR never changes a local or administrative account (it may only create people and update ordinary ones).
            if (await FindByEmailAsync(record[HrFields.Email], ct) is { } existing && await protectedAccounts.IsProtectedAsync(existing, ct)) return Fail("protected_account");
            OrgUnitInfo? unit = null;
            if (record.TryGetValue(HrFields.OrgUnit, out var code) && (unit = await org.GetUnitAsync(code, ct)) is null) return Fail("org_unit_not_found", new() { ["code"] = code });
            string? managerEmail = record.GetValueOrDefault(HrFields.ManagerEmail);
            if (managerEmail is null && record.TryGetValue(HrFields.ManagerEmployeeNo, out var mgrNo))
            {
                var mgr = await db.HrSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.EmployeeNo == mgrNo, ct);
                managerEmail = mgr?.UserId is { } mid ? (await users.GetAsync(mid, ct))?.Email : null;
                if (managerEmail is null) return Fail("manager_not_found");
            }
            if (managerEmail is not null && await FindByEmailAsync(managerEmail, ct) is null) return Fail("manager_not_found");
            var type = record.GetValueOrDefault(HrFields.EmploymentType)?.Trim().ToLowerInvariant();
            var employment = type is not null && UserEmploymentTypes.All.Contains(type) ? type : UserEmploymentTypes.Of(UserEmployment.Employee);
            var p = new ProvisionedUser(record[HrFields.Email], record[HrFields.NameEn], record.GetValueOrDefault(HrFields.NameAr), item.EmployeeNo, unit?.Code,
                unit?.NameEn, unit?.NameAr, managerEmail, record.GetValueOrDefault(HrFields.JobTitle), null, employment, "hr");
            var result = await uow.ExecuteAsync(async c =>
            {
                var r = await provisioning.UpsertAsync(p, c);
                // A joiner whose account was deactivated comes back.
                if (item.Event == JmlEvents.Join && (await users.GetAsync(r.UserId, c))?.Status == "deactivated") await provisioning.ReactivateAsync(r.UserId, c);
                await SaveSnapshotAsync(item.EmployeeNo, record, r.UserId, true, c);
                return r;
            }, ct);
            var diff = JsonNode.Parse(item.Diff) as JsonObject ?? [];
            return item.Event switch
            {
                JmlEvents.Join => new HrOutcome(null, result.UserId, result.Created ? "account_created" : "account_linked", []),
                JmlEvents.Move when diff[HrFields.OrgUnit] is JsonObject u => new HrOutcome(null, result.UserId, "org_unit_changed",
                    new JsonObject { ["from"] = JsonCfg.Str(u, "from"), ["to"] = JsonCfg.Str(u, "to") }),
                JmlEvents.Move => new HrOutcome(null, result.UserId, "placement_changed", new JsonObject { ["fields"] = string.Join(", ", diff.Select(kv => kv.Key)) }),
                _ => new HrOutcome(null, result.UserId, "profile_updated", new JsonObject { ["fields"] = string.Join(", ", diff.Select(kv => kv.Key)) }),
            };
        }
        catch (EpmsProblemException e) { return Fail(e.Code); }
    }

    private static HrOutcome Fail(string code, JsonObject? p = null) => new(code, null, code, p ?? []);

    private async Task<Guid?> FindByEmailAsync(string email, CancellationToken ct) =>
        (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase))?.Id;

    private async Task SaveSnapshotAsync(string empNo, IReadOnlyDictionary<string, string> record, Guid? userId, bool active, CancellationToken ct)
    {
        var s = await db.HrSnapshots.FirstOrDefaultAsync(x => x.EmployeeNo == empNo, ct);
        if (s is null) db.HrSnapshots.Add(s = new HrSnapshot { EmployeeNo = empNo });
        (s.Record, s.Hash, s.UserId, s.Active, s.UpdatedAt) = (JsonSerializer.Serialize(record), JmlEngine.Hash(record), userId ?? s.UserId, active, clock.UtcNow);
    }
}

/// <summary>
/// One HR run: read and parse the file, diff it against the snapshot, store the items, stop for confirmation above the safety threshold,
/// otherwise apply the changes row by row, then close the run and publish Int.HrSyncCompleted once.
/// </summary>
internal sealed class HrSyncJob(IntDbContext db, IUnitOfWork uow, IClock clock, HrFileReader reader, HrEffects effects, IOutbox outbox,
    ILogger<HrSyncJob> logger) : ITenantJob
{
    public sealed record Args(Guid RunId, bool ApplyOnly);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<Args>() ?? throw new InvalidOperationException("Missing args.");
        var run = await db.HrRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == args.RunId, ct);
        if (run is null || run.Status != HrRunStatus.Running) return;
        if (!args.ApplyOnly && !await db.HrItems.AnyAsync(i => i.RunId == run.Id, ct))
        {
            if (!await DiffAsync(run, ct)) return;
        }
        await ApplyAsync(run.Id, ct);
    }

    private async Task<bool> DiffAsync(HrSyncRun run, CancellationToken ct)
    {
        var source = run.SourceId is { } sid ? await db.HrSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid, ct) : null;
        Csv.Table table;
        string? note;
        try
        {
            (var text, note) = await reader.ReadAsync(source, run.FileId, ct);
            table = Csv.Parse(text);
        }
        catch (Exception e) when (e is HrSourceException or FormatException)
        {
            await FailAsync(run.Id, e is HrSourceException h ? h.Code : "csv_invalid", ct);
            return false;
        }
        var mapping = source is null ? HrFields.DefaultMapping : JsonSerializer.Deserialize<Dictionary<string, string>>(source.Mapping) ?? [];
        if (HrMapping.Validate(mapping, table.Header).Count > 0) { await FailAsync(run.Id, "mapping_invalid", ct); return false; }

        var snapshot = (await db.HrSnapshots.AsNoTracking().ToListAsync(ct)).ToDictionary(s => s.EmployeeNo,
            s => new SnapshotEntry(JsonSerializer.Deserialize<Dictionary<string, string>>(s.Record) ?? [], s.Active, s.UserId), StringComparer.OrdinalIgnoreCase);
        var result = JmlEngine.Diff(snapshot, table, mapping);
        var hold = JmlEngine.ExceedsSafety(result.Count(JmlEvents.Leave), snapshot.Values.Count(s => s.Active), source?.SafetyThresholdPct ?? 10);

        await uow.ExecuteAsync(async c =>
        {
            var r = await db.HrRuns.FirstAsync(x => x.Id == run.Id, c);
            foreach (var ch in result.Changes)
                db.HrItems.Add(new HrSyncItem
                {
                    Id = Guid.CreateVersion7(), RunId = run.Id, Seq = ch.Seq, EmployeeNo = ch.EmployeeNo, Name = ch.Name, Event = ch.Event,
                    UserId = snapshot.GetValueOrDefault(ch.EmployeeNo)?.UserId,
                    Record = JsonSerializer.Serialize(ch.Record),
                    Diff = JsonSerializer.Serialize(ch.Diff.ToDictionary(kv => kv.Key, kv => new { from = kv.Value.From, to = kv.Value.To })),
                    EffectKey = ch.ErrorCode ?? (ch.Event == JmlEvents.Noop ? "noop" : "pending"),
                    Status = ch.ErrorCode is not null ? HrItemStatus.Failed : ch.Event == JmlEvents.Noop ? HrItemStatus.Success : HrItemStatus.Pending,
                    ErrorCode = ch.ErrorCode, CreatedAt = run.StartedAt,
                });
            r.Records = result.Records;
            r.Joiners = result.Count(JmlEvents.Join);
            r.Movers = result.Count(JmlEvents.Move);
            r.Leavers = result.Count(JmlEvents.Leave);
            r.Errors = result.Errors;
            r.Warnings = note is not null ? 1 : 0;
            if (hold) (r.Status, r.ErrorCode) = (HrRunStatus.AwaitingConfirmation, "safety_threshold");
        }, ct);
        if (hold) logger.LogWarning("HR run {Run} stopped for confirmation: {Leavers} leavers above the safety threshold", run.Id, result.Count(JmlEvents.Leave));
        return !hold;
    }

    private async Task ApplyAsync(Guid runId, CancellationToken ct)
    {
        var pending = await db.HrItems.AsNoTracking().Where(i => i.RunId == runId && i.Status == HrItemStatus.Pending)
            .OrderBy(i => i.Event == JmlEvents.Leave).ThenBy(i => i.Seq).ToListAsync(ct);
        foreach (var item in pending)
        {
            var record = JsonSerializer.Deserialize<Dictionary<string, string>>(item.Record) ?? [];
            var outcome = await effects.ApplyAsync(item, record, ct);
            await db.HrItems.Where(i => i.Id == item.Id).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, outcome.ErrorCode is null ? HrItemStatus.Success : HrItemStatus.Failed)
                .SetProperty(i => i.ErrorCode, outcome.ErrorCode)
                .SetProperty(i => i.UserId, outcome.UserId ?? item.UserId)
                .SetProperty(i => i.EffectKey, outcome.EffectKey)
                .SetProperty(i => i.EffectParams, outcome.EffectParams.ToJsonString()), ct);
        }
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.HrRuns.FirstAsync(x => x.Id == runId, c);
            var items = await db.HrItems.AsNoTracking().Where(i => i.RunId == runId).Select(i => new { i.Event, i.Status }).ToListAsync(c);
            bool Done(string s) => s is HrItemStatus.Success or HrItemStatus.Overridden;
            r.Joiners = items.Count(i => i.Event == JmlEvents.Join && Done(i.Status));
            r.Movers = items.Count(i => i.Event == JmlEvents.Move && Done(i.Status));
            r.Leavers = items.Count(i => i.Event == JmlEvents.Leave && Done(i.Status));
            r.Errors = items.Count(i => i.Status == HrItemStatus.Failed);
            var applied = items.Count(i => i.Event != JmlEvents.Noop && Done(i.Status));
            r.Status = r.Errors == 0 ? HrRunStatus.Success : applied > 0 || items.Any(i => i.Event == JmlEvents.Noop) ? HrRunStatus.Partial : HrRunStatus.Failed;
            r.FinishedAt = clock.UtcNow;
            outbox.Publish(new HrSyncCompleted(r.Id, r.Status, r.Joiners, r.Movers, r.Leavers, r.Errors));
        }, ct);
    }

    private async Task FailAsync(Guid runId, string code, CancellationToken ct) => await uow.ExecuteAsync(async c =>
    {
        var r = await db.HrRuns.FirstAsync(x => x.Id == runId, c);
        (r.Status, r.ErrorCode, r.FinishedAt, r.Errors) = (HrRunStatus.Failed, code, clock.UtcNow, Math.Max(1, r.Errors));
        outbox.Publish(new HrSyncCompleted(r.Id, r.Status, 0, 0, 0, r.Errors));
    }, ct);
}

/// <summary>Every 15 minutes: starts the scheduled HR run when the source's cron (tenant time) has a slot since the last scheduled run.</summary>
internal sealed class HrScheduleJob(IntDbContext db, IClock clock, ITenantContext tenant, HrSyncService sync, ILogger<HrScheduleJob> logger) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var source = await db.HrSources.AsNoTracking().FirstOrDefaultAsync(ct);
        if (source is null || !source.Enabled || source.Kind == HrSourceKinds.Scim) return;
        var tz = TimeZoneInfo.TryFindSystemTimeZoneById(tenant.Tenant?.TimeZone ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;
        var now = TimeZoneInfo.ConvertTime(clock.UtcNow, tz).DateTime;
        var last = await db.HrRuns.AsNoTracking().Where(r => r.Trigger == "schedule").MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct);
        var after = last is { } l ? TimeZoneInfo.ConvertTime(l, tz).DateTime : now.AddMinutes(-20);
        if (CronSchedule.LastOccurrence(source.ScheduleCron, after, now) is null) return;
        try { await sync.StartRunAsync("schedule", null, null, ct); }
        catch (ConflictException e) { logger.LogInformation("Scheduled HR run skipped: {Code}", e.Code); }
    }
}
