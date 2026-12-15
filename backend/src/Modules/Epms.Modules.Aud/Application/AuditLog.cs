using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Imports;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Rpt.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Aud.Application;

/// <summary>
/// Reads kernel.audit_event (append-only; epms_app has SELECT/INSERT only and RLS applies) with the caller's visibility rule built into the SQL,
/// so a Tenant Admin can never receive a document read or a case event whatever the filters say (SDC-05).
/// </summary>
internal sealed class AuditSql(DbSession session)
{
    public const string Label = "coalesce(after->>'code', after->>'title', after->>'name', after->>'ref', before->>'code', before->>'title', before->>'name')";

    /// <summary>WHERE clause (without the keyword) and parameters for a filter under a visibility rule.</summary>
    public static (string Where, List<NpgsqlParameter> Params) Build(AuditFilter f, AuditVisibility v, (DateTimeOffset At, long Seq)? cursor)
    {
        var w = new List<string> { "tenant_id = kernel.current_tenant()" };
        var p = new List<NpgsqlParameter>();
        string P(object? value, NpgsqlDbType type)
        {
            p.Add(new NpgsqlParameter { Value = value ?? DBNull.Value, NpgsqlDbType = type });
            return "$" + p.Count.ToString(CultureInfo.InvariantCulture);
        }

        if (!v.All)
        {
            var prefixes = v.Prefixes.Select(x => EscapeLike(x) + "%").ToArray();
            w.Add($"(action LIKE ANY({P(prefixes, NpgsqlDbType.Array | NpgsqlDbType.Text)})" + (v.IncludeOperatorActor ? " OR actor_type = 'operator')" : ")"));
        }
        if (!v.ShowCases) w.Add("NOT " + CaseEvents.Sql);
        if (!f.IncludeAuditReads) w.Add("action NOT IN ('audit.viewed', 'audit.event_viewed', 'auditor.read')");
        if (!string.IsNullOrWhiteSpace(f.Action)) w.Add($"action = {P(f.Action, NpgsqlDbType.Text)}");
        if (!string.IsNullOrWhiteSpace(f.Family))
        {
            var fam = ActionFamily.PrefixesOf([f.Family]).Select(x => EscapeLike(x) + "%").ToArray();
            w.Add(f.Family == "operator"
                ? $"(action LIKE ANY({P(fam, NpgsqlDbType.Array | NpgsqlDbType.Text)}) OR actor_type = 'operator')"
                : $"action LIKE ANY({P(fam, NpgsqlDbType.Array | NpgsqlDbType.Text)})");
        }
        if (f.OperatorOnly) w.Add("actor_type = 'operator'");
        if (!string.IsNullOrWhiteSpace(f.Actor)) w.Add($"actor_id = {P(f.Actor, NpgsqlDbType.Text)}");
        if (!string.IsNullOrWhiteSpace(f.ObjectType)) w.Add($"object_type = {P(f.ObjectType, NpgsqlDbType.Text)}");
        if (!string.IsNullOrWhiteSpace(f.ObjectId)) w.Add($"object_id = {P(f.ObjectId, NpgsqlDbType.Text)}");
        if (f.From is { } from) w.Add($"at >= {P(from, NpgsqlDbType.TimestampTz)}");
        if (f.To is { } to) w.Add($"at < {P(to, NpgsqlDbType.TimestampTz)}");
        if (!string.IsNullOrWhiteSpace(f.Ip))
        {
            if (!IPAddress.TryParse(f.Ip.Split('/')[0], out _)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["ip"] = ["invalid"] });
            w.Add($"ip <<= {P(f.Ip.Trim(), NpgsqlDbType.Text)}::inet");
        }
        if (!string.IsNullOrWhiteSpace(f.Query))
        {
            var q = "%" + EscapeLike(f.Query.Trim()[..Math.Min(f.Query.Trim().Length, 100)]) + "%";
            var qp = P(q, NpgsqlDbType.Text);
            w.Add($"(action ILIKE {qp} OR object_id ILIKE {qp} OR object_type ILIKE {qp} OR {Label} ILIKE {qp})");
        }
        if (cursor is { } c) w.Add($"(at, seq) < ({P(c.At, NpgsqlDbType.TimestampTz)}, {P(c.Seq, NpgsqlDbType.Bigint)})");
        return (string.Join(" AND ", w), p);
    }

    public static string EscapeLike(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    public async Task<NpgsqlCommand> CommandAsync(string sql, IEnumerable<NpgsqlParameter> ps, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var cmd = new NpgsqlCommand(sql, conn, session.Transaction);
        foreach (var x in ps) cmd.Parameters.Add(x);
        return cmd;
    }
}

public sealed record AuditStatusDto(bool Ok, long EventCount, DateTimeOffset? LastVerifiedAt, long? FirstBrokenSeq, AnchorRefDto? LastAnchor, bool SiemStreaming,
    long VerifiedThroughSeq, bool ConfigEventsOnly, int RetentionYears);
public sealed record AnchorRefDto(DateOnly Date, string Hash);
public sealed record VolumeDto(int Days, IReadOnlyList<VolumePoint> Points);
public sealed record VolumePoint(DateOnly Date, long Count);
public sealed record AuditEventViewDto(AuditEventRow Event, ActorDto? Actor, string? ObjectLabel, string Family, bool Cold);
public sealed record ActorDto(string Id, string Name, string Initials, string Color, string Type);
public sealed record AuditPageDto(IReadOnlyList<AuditRowDto> Items, string? NextCursor, long ApproxTotal, bool Capped);
public sealed record AuditRowDto(Guid Id, long Seq, DateTimeOffset At, ActorDto? Actor, string ActorType, string Action, string Family, string ObjectType, string ObjectId,
    string? ObjectLabel, string? Ip, string Hash, bool Cold);
public sealed record AuditDetailDto(Guid Id, long Seq, DateTimeOffset At, ActorDto? Actor, string ActorType, string Action, string Family, string ObjectType,
    string ObjectId, string? ObjectLabel, JsonElement? Before, JsonElement? After, string? Ip, string? UserAgent, string? Device, string? TraceId,
    string? PrevHash, string Hash, bool HashValid, string? OpenLink);

/// <summary>Explorer reads (AUD-03): list, detail, actions, status, volume, anchors. Opening the explorer and each event is itself audited.</summary>
internal sealed class AuditQueries(AuditSql sql, AudAccess access, AudDbContext db, IAuditChainVerifier verifier, IUserDirectory users, IUnitOfWork uow,
    IAuditWriter audit, AudSettingsReader settings, IClock clock, Microsoft.AspNetCore.Http.IHttpContextAccessor http) : IAuditQuery
{
    public const int MaxLimit = 200;

    private void MarkRecorded()
    {
        if (http.HttpContext is { } ctx) ctx.Items[Epms.Kernel.Security.ReadAuditMetadata.RecordedItem] = true;
    }
    public const long CountCap = 100_000;

    public async Task<AuditPage> SearchAsync(AuditFilter filter, string? cursor, int limit, CancellationToken ct)
    {
        var v = access.RequireView();
        limit = Math.Clamp(limit, 1, MaxLimit);
        var decoded = AuditCursor.Decode(cursor);
        var (where, ps) = AuditSql.Build(filter, v, decoded);
        var rows = new List<AuditEventRow>();
        await using (var cmd = await sql.CommandAsync($"""
            SELECT id, seq, at, actor_id, actor_type, action, object_type, object_id, {AuditSql.Label}, host(ip), hash
            FROM kernel.audit_event WHERE {where} ORDER BY at DESC, seq DESC LIMIT {limit + 1}
            """, ps, ct))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                rows.Add(new AuditEventRow(r.GetGuid(0), r.GetInt64(1), r.GetFieldValue<DateTimeOffset>(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4),
                    r.GetString(5), r.GetString(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9), Hex.Of((byte[])r[10])));
        var next = rows.Count > limit ? AuditCursor.Encode(rows[limit - 1].At, rows[limit - 1].Seq) : null;
        if (rows.Count > limit) rows.RemoveAt(limit);
        long total = 0;
        if (decoded is null)
        {
            var (cw, cp) = AuditSql.Build(filter, v, null);
            await using var cc = await sql.CommandAsync($"SELECT count(*) FROM (SELECT 1 FROM kernel.audit_event WHERE {cw} LIMIT {CountCap}) x", cp, ct);
            total = (long)(await cc.ExecuteScalarAsync(ct))!;
        }
        return new AuditPage(rows, next, total);
    }

    public async Task<AuditPageDto> ExplorerAsync(AuditFilter filter, string? cursor, int limit, CancellationToken ct)
    {
        var page = await SearchAsync(filter, cursor, limit, ct);
        // Page 1 is "no cursor that decodes" — the same rule SearchAsync uses. Its read is recorded here, and the request is flagged so the
        // AUD-04 middleware doesn't add a second event; later pages are left to the middleware.
        if (AuditCursor.Decode(cursor) is null)
            await uow.ExecuteAsync(_ =>
            {
                MarkRecorded();
                audit.Record("audit.viewed", "audit_log", "explorer", after: new { filter.Action, filter.Actor, filter.ObjectType, filter.ObjectId, filter.From, filter.To, filter.Ip, filter.Query });
                return Task.CompletedTask;
            }, ct);
        var actors = await ActorsAsync(page.Items.Select(i => i.ActorId), ct);
        var now = clock.UtcNow;
        return new AuditPageDto(page.Items.Select(i => new AuditRowDto(i.Id, i.Seq, i.At, Actor(actors, i.ActorId, i.ActorType), i.ActorType, i.Action, ActionFamily.Of(i.Action),
            i.ObjectType, i.ObjectId, i.ObjectLabel, i.Ip, i.Hash, RetentionPlan.IsCold(RetentionPlan.MonthOf(i.At), now))).ToList(), page.NextCursor, page.ApproxTotal,
            page.ApproxTotal >= CountCap);
    }

    public async Task<AuditDetailDto> DetailAsync(Guid id, CancellationToken ct)
    {
        var v = access.RequireView();
        object?[] f;
        await using (var cmd = await sql.CommandAsync($"""
            SELECT id, seq, at, actor_id, actor_type, action, object_type, object_id, {AuditSql.Label}, before::text, after::text, host(ip), user_agent, trace_id, prev_hash, hash
            FROM kernel.audit_event WHERE id = $1
            """, [new NpgsqlParameter { Value = id }], ct))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw new NotFoundException();
            f = new object?[r.FieldCount];
            for (var i = 0; i < f.Length; i++) f[i] = r.IsDBNull(i) ? null : r.GetValue(i);
        }
        string? S(int i) => f[i] as string;
        var (seq, actorType, action, objectType, objectId) = ((long)f[1]!, (string)f[4]!, (string)f[5]!, (string)f[6]!, (string)f[7]!);
        // Out of the caller's scope reads exactly like a missing event (no existence leak).
        if (!v.Permits(action, actorType, objectType)) throw new NotFoundException();
        var actorId = S(3);
        var actors = await ActorsAsync([actorId], ct);
        var check = await verifier.VerifyFromSeqAsync(seq - 1, null, 1, ct);
        await uow.ExecuteAsync(_ => { MarkRecorded(); audit.Record("audit.event_viewed", "audit_event", id.ToString(), after: new { seq }); return Task.CompletedTask; }, ct);
        return new AuditDetailDto(id, seq, (DateTimeOffset)(f[2] is DateTime dt ? new DateTimeOffset(dt, TimeSpan.Zero) : f[2]!), Actor(actors, actorId, actorType), actorType,
            action, ActionFamily.Of(action), objectType, objectId, S(8), Json(S(9)), Json(S(10)), S(11), S(12), UserAgentSummary.Of(S(12)), S(13),
            f[14] is byte[] prev ? Hex.Of(prev) : null, Hex.Of((byte[])f[15]!), check.Ok && check.HeadSeq == seq, OpenLink(objectType, objectId, S(8)));
    }

    /// <summary>Deep links for objects the UI can open; the target page applies its own permission check.</summary>
    private static string? OpenLink(string objectType, string objectId, string? label) => objectType switch
    {
        "lib.document" or "document" => $"/documents/{Uri.EscapeDataString(label ?? objectId)}",
        "exception" or "exc.exception" => $"/exceptions/{Uri.EscapeDataString(objectId)}",
        "campaign" or "att.campaign" => $"/campaigns/{Uri.EscapeDataString(objectId)}",
        _ => null,
    };

    private static JsonElement? Json(string? s)
    {
        if (s is null) return null;
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.Clone();
    }

    public async Task<IReadOnlyList<string>> ActionsAsync(CancellationToken ct)
    {
        var v = access.RequireView();
        var (where, ps) = AuditSql.Build(new AuditFilter(IncludeAuditReads: true), v, null);
        var list = new List<string>();
        await using var cmd = await sql.CommandAsync($"SELECT action FROM kernel.audit_event WHERE {where} GROUP BY action ORDER BY action LIMIT 500", ps, ct);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    public async Task<AuditStatusDto> StatusAsync(CancellationToken ct)
    {
        var v = access.RequireView();
        var st = await db.Chain.AsNoTracking().FirstOrDefaultAsync(ct);
        var head = await verifier.HeadAsync(ct);
        AnchorRefDto? anchor = null;
        if (access.CanVerify && await db.Anchors.AsNoTracking().OrderByDescending(a => a.Date).FirstOrDefaultAsync(ct) is { } a)
            anchor = new AnchorRefDto(a.Date, Hex.Of(a.HeadHash));
        var s = await settings.GetAsync(ct);
        return new AuditStatusDto(st?.Ok ?? true, head.Seq, st?.LastVerifiedAt, st?.FirstBrokenSeq, anchor, false, st?.VerifiedThroughSeq ?? 0, !v.All, s.RetentionYears);
    }

    public async Task<VolumeDto> VolumeAsync(int days, string timeZone, CancellationToken ct)
    {
        var v = access.RequireView();
        days = Math.Clamp(days, 1, 90);
        var from = clock.UtcNow.AddDays(-days);
        var (where, ps) = AuditSql.Build(new AuditFilter(From: from), v, null);
        ps.Add(new NpgsqlParameter { Value = timeZone, NpgsqlDbType = NpgsqlDbType.Text });
        var tz = "$" + ps.Count.ToString(CultureInfo.InvariantCulture);
        var counts = new Dictionary<DateOnly, long>();
        await using (var cmd = await sql.CommandAsync($"SELECT (at AT TIME ZONE {tz})::date, count(*) FROM kernel.audit_event WHERE {where} GROUP BY 1", ps, ct))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) counts[DateOnly.FromDateTime(r.GetDateTime(0))] = r.GetInt64(1);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).DateTime);
        var points = Enumerable.Range(0, days).Select(i => today.AddDays(i - days + 1)).Select(d => new VolumePoint(d, counts.GetValueOrDefault(d))).ToList();
        return new VolumeDto(days, points);
    }

    public async Task<IReadOnlyDictionary<string, UserSummary>> ActorsAsync(IEnumerable<string?> ids, CancellationToken ct)
    {
        var guids = ids.Select(i => Guid.TryParse(i, out var g) ? g : (Guid?)null).Where(g => g is not null).Select(g => g!.Value).Distinct().ToList();
        if (guids.Count == 0) return new Dictionary<string, UserSummary>();
        return (await users.GetManyAsync(guids, ct)).ToDictionary(u => u.Id.ToString(), u => u);
    }

    public ActorDto? Actor(IReadOnlyDictionary<string, UserSummary> actors, string? id, string type)
    {
        if (type == "anonymous") return null; // M16 reporters: no identity ever
        if (id is null) return null;
        if (actors.TryGetValue(id, out var u)) return new ActorDto(id, u.DisplayName(access.Language), u.Initials, u.AvatarColor, type);
        return new ActorDto(id, id.StartsWith("system:", StringComparison.Ordinal) ? id["system:".Length..] : id, "··", "#5C6C7A", type);
    }
}

/// <summary>IAuditExportCursor (M20 SIEM): the raw chain in seq order after a cursor. Not scope-filtered; system callers only.</summary>
internal sealed class AuditExportCursor(AuditSql sql) : IAuditExportCursor
{
    public async Task<IReadOnlyList<ExportedAuditEvent>> ReadAfterAsync(long seq, int limit, CancellationToken ct)
    {
        var list = new List<ExportedAuditEvent>();
        await using var cmd = await sql.CommandAsync("""
            SELECT seq, id, at, actor_id, actor_type, action, object_type, object_id, before::text, after::text, host(ip), user_agent, trace_id, prev_hash, hash
            FROM kernel.audit_event WHERE tenant_id = kernel.current_tenant() AND seq > $1 ORDER BY seq LIMIT $2
            """, [new NpgsqlParameter { Value = seq }, new NpgsqlParameter { Value = Math.Clamp(limit, 1, 10_000) }], ct);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        string? S(NpgsqlDataReader x, int i) => x.IsDBNull(i) ? null : x.GetString(i);
        while (await r.ReadAsync(ct))
            list.Add(new ExportedAuditEvent(r.GetInt64(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2), S(r, 3), r.GetString(4), r.GetString(5), r.GetString(6),
                r.GetString(7), S(r, 8), S(r, 9), S(r, 10), S(r, 11), S(r, 12), r.IsDBNull(13) ? null : Hex.Of((byte[])r[13]), Hex.Of((byte[])r[14])));
        return list;
    }
}

public sealed record AuditExportRequest(string Format, AuditFilterBody? Filters);
public sealed record AuditFilterBody(string? Action, string? Actor, string? ObjectType, string? ObjectId, DateTimeOffset? From, DateTimeOffset? To, string? Ip, string? Q,
    bool IncludeAuditReads = false, string? Family = null)
{
    public AuditFilter ToFilter() => new(Action, Actor, ObjectType, ObjectId, From, To, Ip, Q, IncludeAuditReads, false, Family);
}
public sealed record ExportFileDto(string Name, string? Url, long Size);
public sealed record ExportLogDto(Guid Id, string Kind, string Status, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt, long? RowCount, long SizeBytes, string? Sha256,
    string? Error, IReadOnlyList<ExportFileDto> Files);
internal sealed record AuditExportArgs(Guid ExportId);

/// <summary>Audit exports (AUD-03): async, CSV split at 1M rows per file (UTF-8 BOM, formulas neutralised), PDF up to 5,000 rows; audited export.audit_*.</summary>
internal sealed class AuditExports(AudDbContext db, AudAccess access, AuditSql sql, IJobScheduler jobs, ITenantContext tenant, IAuditWriter audit, IUnitOfWork uow,
    IFileService files, IClock clock)
{
    public const int PdfMaxRows = 5_000;
    public const int CsvRowsPerFile = 1_000_000;
    public static readonly TimeSpan Keep = TimeSpan.FromDays(90);

    public async Task<ExportLogDto> RequestAsync(AuditExportRequest body, CancellationToken ct)
    {
        access.RequireExport();
        if (body.Format is not ("csv" or "pdf")) throw new EpmsProblemException(400, "format_invalid");
        var filter = (body.Filters ?? new AuditFilterBody(null, null, null, null, null, null, null, null)).ToFilter();
        var v = access.Visibility;
        if (body.Format == "pdf")
        {
            var (w, ps) = AuditSql.Build(filter, v, null);
            await using var cmd = await sql.CommandAsync($"SELECT count(*) FROM (SELECT 1 FROM kernel.audit_event WHERE {w} LIMIT {PdfMaxRows + 1}) x", ps, ct);
            if ((long)(await cmd.ExecuteScalarAsync(ct))! > PdfMaxRows) throw new EpmsProblemException(422, "too_many_rows_for_pdf");
        }
        var log = new ExportLog
        {
            Id = Guid.CreateVersion7(), Kind = body.Format == "csv" ? "audit_csv" : "audit_pdf", RequestedBy = access.Me, RequestedAt = clock.UtcNow, Status = "queued",
            ExpiresAt = clock.UtcNow + Keep, Params = JsonSerializer.Serialize(new { filters = body.Filters, language = access.Language }, JsonSerializerOptions.Web),
        };
        await uow.ExecuteAsync(_ =>
        {
            db.Exports.Add(log);
            audit.Record($"export.{log.Kind}", "audit_export", log.Id.ToString(), after: new { format = body.Format, filters = body.Filters });
            return Task.CompletedTask;
        }, ct);
        var tenantId = tenant.TenantId;
        uow.AfterCommit(() => jobs.EnqueueForTenant<AuditExportJob>(tenantId, $"aud.export:{log.Id}", new AuditExportArgs(log.Id)));
        return await DtoAsync(log, ct);
    }

    public async Task<ExportLogDto> GetAsync(Guid id, CancellationToken ct)
    {
        var log = await db.Exports.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id && e.RequestedBy == access.Me, ct) ?? throw new NotFoundException("export_not_found");
        return await DtoAsync(log, ct);
    }

    /// <summary>Signed, short-lived download URLs (SDC-12) only while the export is done and not expired.</summary>
    public async Task<ExportLogDto> DtoAsync(ExportLog e, CancellationToken ct)
    {
        var list = new List<ExportFileDto>();
        var live = e.Status == "done" && e.ExpiresAt > clock.UtcNow;
        for (var i = 0; i < e.FileIds.Length; i++)
        {
            var info = live ? await files.GetAsync(e.FileIds[i], ct) : null;
            list.Add(new ExportFileDto(i < e.FileNames.Length ? e.FileNames[i] : "export", info?.DownloadUrl, info?.Size ?? 0));
        }
        return new ExportLogDto(e.Id, e.Kind, e.ExpiresAt <= clock.UtcNow && e.Status == "done" ? "expired" : e.Status, e.RequestedAt, e.ExpiresAt, e.RowCount, e.SizeBytes,
            e.Sha256, e.Error, list);
    }
}

/// <summary>Renders one audit export as its requester (their visibility applies), stores the files, records hashes.</summary>
internal sealed class AuditExportJob(AudDbContext db, AudRunAs runAs, IUnitOfWork uow, IClock clock, ILogger<AuditExportJob> logger) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<AuditExportArgs>() ?? throw new InvalidOperationException("Audit export without arguments.");
        var log = await db.Exports.AsNoTracking().FirstOrDefaultAsync(e => e.Id == args.ExportId, ct);
        if (log is null || log.Status is "done") return;
        await SetAsync(log.Id, e => e.Status = "running", ct);
        try
        {
            var result = await runAs.ExecuteAsync(log.RequestedBy, "aud.export", sp => RenderAsync(sp, log, ct), ct);
            if (result is null) { await SetAsync(log.Id, e => { e.Status = "failed"; e.Error = "requester_inactive"; }, ct); return; }
            await SetAsync(log.Id, e =>
            {
                e.Status = "done"; e.FileIds = [.. result.Select(r => r.Id)]; e.FileNames = [.. result.Select(r => r.Name)]; e.SizeBytes = result.Sum(r => r.Size);
                e.RowCount = result.Sum(r => r.Rows); e.Sha256 = string.Join(",", result.Select(r => r.Sha)); e.FinishedAt = clock.UtcNow;
            }, ct);
        }
        catch (EpmsProblemException e)
        {
            await SetAsync(log.Id, x => { x.Status = "failed"; x.Error = e.Code; }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Audit export {Export} failed", log.Id);
            await SetAsync(log.Id, x => { x.Status = "failed"; x.Error = "export_failed"; }, ct);
        }
    }

    internal sealed record Stored(Guid Id, string Name, long Size, long Rows, string Sha);

    private static async Task<List<Stored>> RenderAsync(IServiceProvider sp, ExportLog log, CancellationToken ct)
    {
        var access = sp.GetRequiredService<AudAccess>();
        var v = access.RequireView();
        var p = JsonSerializer.Deserialize<JsonElement>(log.Params);
        var body = p.TryGetProperty("filters", out var f) && f.ValueKind == JsonValueKind.Object ? f.Deserialize<AuditFilterBody>(JsonSerializerOptions.Web) : null;
        var filter = (body ?? new AuditFilterBody(null, null, null, null, null, null, null, null)).ToFilter();
        var lang = access.Language;
        var sql = sp.GetRequiredService<AuditSql>();
        var time = sp.GetRequiredService<TenantTime>();
        var filesSvc = sp.GetRequiredService<IFileService>();
        var stamp = time.Now.UtcDateTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        var (where, ps) = AuditSql.Build(filter, v, null);
        string T(string k) => AudText.Get(k, lang);
        string[] cols = ["col.time", "col.time_utc", "col.actor", "col.action", "col.object_type", "col.object_id", "col.object_label", "col.ip", "col.user_agent", "col.seq", "col.hash"];
        var pdf = log.Kind == "audit_pdf";
        // Read first, then store: the file store writes on the same connection, which can't run while a reader is open.
        var zone = time.Zone; // resolved before the reader opens (it may read tenant settings on the same connection)
        var all = new List<object?[]>();
        await using (var cmd = await sql.CommandAsync($"""
            SELECT at, actor_id, action, object_type, object_id, {AuditSql.Label}, host(ip), user_agent, seq, hash
            FROM kernel.audit_event WHERE {where} ORDER BY at DESC, seq DESC
            """, ps, ct))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                if (pdf && all.Count > AuditExports.PdfMaxRows) break;
                var at = r.GetFieldValue<DateTimeOffset>(0);
                all.Add([TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? "" : r.GetString(5), r.IsDBNull(6) ? "" : r.GetString(6),
                    r.IsDBNull(7) ? "" : r.GetString(7), r.GetInt64(8), Hex.Of((byte[])r[9])]);
            }

        var stored = new List<Stored>();
        if (pdf)
        {
            if (all.Count > AuditExports.PdfMaxRows) throw new EpmsProblemException(422, "too_many_rows_for_pdf");
            var doc = new ExportDocument(T("audit.title"), lang, Describe(filter, lang), [new ExportTable(T("audit.title"), [.. cols.Select(T)], [.. all])]);
            var (bytes, type, ext) = await sp.GetRequiredService<IExportRenderer>().RenderAsync(doc, "pdf", ct);
            var name = $"audit-log-{stamp}.{ext}";
            stored.Add(new Stored(await filesSvc.StoreGeneratedAsync("aud", log.Id.ToString(), name, type, bytes, ct), name, bytes.Length, all.Count, Hex.Sha256(bytes)));
            return stored;
        }

        // CSV: files of at most 1M rows; UTF-8 with BOM, every text cell neutralised (CellSafety), numbers as numbers.
        var header = string.Join(',', cols.Select(c => CellSafety.Csv(T(c)))) + "\r\n";
        List<List<object?[]>> chunks = all.Count == 0 ? [[]] : all.Chunk(AuditExports.CsvRowsPerFile).Select(c => c.ToList()).ToList();
        for (var part = 0; part < chunks.Count; part++)
        {
            var sb = new StringBuilder(header);
            foreach (var row in chunks[part])
                sb.Append(string.Join(',', row.Select(c => c is long l ? l.ToString(CultureInfo.InvariantCulture) : CellSafety.Csv((string?)c)))).Append("\r\n");
            var bytes = (byte[])[.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
            var name = $"audit-log-{stamp}-part{part + 1}.csv";
            stored.Add(new Stored(await filesSvc.StoreGeneratedAsync("aud", log.Id.ToString(), name, "text/csv; charset=utf-8", bytes, ct), name, bytes.Length, chunks[part].Count,
                Hex.Sha256(bytes)));
        }
        return stored;
    }

    private static List<(string, string)> Describe(AuditFilter f, string lang)
    {
        var list = new List<(string, string)>();
        void Add(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) list.Add((AudText.Get("col." + k, lang), v)); }
        Add("action", f.Action); Add("actor", f.Actor); Add("object_type", f.ObjectType); Add("object_id", f.ObjectId); Add("ip", f.Ip);
        if (f.From is { } from) list.Add((AudText.Get("f.from", lang), from.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)));
        if (f.To is { } to) list.Add((AudText.Get("f.to", lang), to.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(f.Query)) list.Add((AudText.Get("f.q", lang), f.Query));
        if (list.Count == 0) list.Add((AudText.Get("filters", lang), AudText.Get("none", lang)));
        return list;
    }

    private Task SetAsync(Guid id, Action<ExportLog> change, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var e = await db.Exports.FirstAsync(x => x.Id == id, c);
        change(e);
    }, ct);
}
