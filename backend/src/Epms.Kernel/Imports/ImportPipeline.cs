using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Kernel.Imports;

public sealed record ImporterInfo(string Key, string LabelEn, string LabelAr, IReadOnlyList<ImportField> Fields);
/// <summary>Row counts of a dry run or commit. <see cref="Warning"/> rows are imported (and counted in Create/Update) but were flagged.</summary>
public sealed record ImportCounts(int Create, int Update, int Unchanged, int Error, IReadOnlyDictionary<string, string>? Facts = null, int Warning = 0);
public sealed record ImportJobDto(Guid Id, string ImporterKey, string Status, Guid? FileId, Dictionary<string, string?>? Mapping,
    ImportCounts? Counts, int CommittedRows, Guid? ErrorFileId, string? StartedBy, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
    IReadOnlyList<string> Columns, JsonElement? Options = null);
public sealed record ImportRowErrorDto(int RowNo, string? Column, string Code, string Message, string Level = "error");

[IntegrationEvent("Kernel.ImportCompleted")]
public sealed record ImportCompleted(Guid ImportId, string ImporterKey, int Created, int Updated, int Failed) : IntegrationEvent;

/// <summary>The generic import lifecycle (SDC-24): template → upload → mapping → dry run → chunked commit → error file.</summary>
public interface IImportPipeline
{
    IReadOnlyList<ImporterInfo> ListImporters();
    (byte[] Content, string FileName, string ContentType) DownloadTemplate(string importerKey, string format);
    Task<ImportJobDto> UploadAsync(string importerKey, Guid fileId, string language, CancellationToken ct);
    Task<ImportJobDto> SetMappingAsync(Guid importId, Dictionary<string, string?> mapping, CancellationToken ct);
    /// <summary>Stores importer-specific options (assignment rules and the like); a new dry run is needed afterwards.</summary>
    Task<ImportJobDto> SetOptionsAsync(Guid importId, JsonElement options, CancellationToken ct);
    Task<ImportJobDto> DryRunAsync(Guid importId, CancellationToken ct);
    Task<ImportJobDto> CommitAsync(Guid importId, CancellationToken ct);
    Task<ImportJobDto> CancelAsync(Guid importId, CancellationToken ct);
    Task<ImportJobDto> GetAsync(Guid importId, CancellationToken ct);
    Task<IReadOnlyList<ImportRowErrorDto>> ErrorsAsync(Guid importId, string language, CancellationToken ct);
    Task<(byte[] Content, string FileName)> ErrorFileAsync(Guid importId, CancellationToken ct);
    Task<IReadOnlyList<ImportJobDto>> HistoryAsync(string? importerKey, CancellationToken ct);
}

internal sealed class ImportPipeline(
    IEnumerable<IImporter> importers, IPermissionService permissions, DbSession session, IUnitOfWork uow,
    ITenantContext tenant, ICurrentUser user, IFileService files, IJobScheduler jobs, ImportContext context) : IImportPipeline
{
    internal const int ChunkSize = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal IImporter Importer(string key, bool check = true)
    {
        var imp = importers.FirstOrDefault(i => i.Key == key) ?? throw new NotFoundException("unknown_importer");
        if (check) permissions.Require(imp.Permission);
        return imp;
    }

    public IReadOnlyList<ImporterInfo> ListImporters() =>
        importers.Where(i => permissions.Has(i.Permission))
            .Select(i => new ImporterInfo(i.Key, i.LabelEn, i.LabelAr, i.Schema.Fields)).ToList();

    public (byte[] Content, string FileName, string ContentType) DownloadTemplate(string importerKey, string format)
    {
        var imp = Importer(importerKey);
        var f = imp.Schema.Fields;
        var rows = new List<IReadOnlyList<string?>>
        {
            f.Select(x => (string?)(x.LabelEn + (x.Required ? " *" : ""))).ToList(),
            f.Select(x => (string?)(x.LabelAr + (x.Required ? " *" : ""))).ToList(),
            f.Select(x => x.Example).ToList(),
        };
        return format == "csv"
            ? (Tabular.WriteCsv(rows), $"{imp.Key}-template.csv", "text/csv")
            : (Tabular.WriteXlsx(imp.Key, rows, 2), $"{imp.Key}-template.xlsx",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    public async Task<ImportJobDto> UploadAsync(string importerKey, Guid fileId, string language, CancellationToken ct)
    {
        var imp = Importer(importerKey);
        var file = await files.GetAsync(fileId, ct) ?? throw new NotFoundException();
        if (file.Status == FileStatus.Rejected) throw new EpmsProblemException(410, "file_rejected");
        if (file.Status != FileStatus.Clean) throw new EpmsProblemException(409, "file_not_clean");
        var (header, _) = await ParseAsync(imp, fileId, null, ct);
        var mapping = SuggestMapping(imp, header);

        var id = Guid.CreateVersion7();
        await uow.ExecuteAsync(async c =>
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO kernel.import_job (id, tenant_id, importer_key, source, file_id, mapping, status, language, started_by, columns)
                VALUES ($1,$2,$3,'file',$4,$5::jsonb,'uploaded',$6,$7,$8)
                """, session.Connection, session.Transaction);
            cmd.Parameters.Add(new NpgsqlParameter { Value = id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = tenant.TenantId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = importerKey });
            cmd.Parameters.Add(new NpgsqlParameter { Value = fileId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(mapping, Json), NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = language == "ar" ? "ar" : "en" });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)user.UserId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = header.Where(h => !string.IsNullOrWhiteSpace(h)).ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
            await cmd.ExecuteNonQueryAsync(c);
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Maps each field to a column header by key, English label or Arabic label (case-insensitive).</summary>
    internal static Dictionary<string, string?> SuggestMapping(IImporter imp, IReadOnlyList<string> header)
    {
        static string Norm(string s) => s.Replace("*", "").Trim().ToLowerInvariant();
        var map = new Dictionary<string, string?>();
        foreach (var f in imp.Schema.Fields)
        {
            var match = header.FirstOrDefault(h => Norm(h) == Norm(f.Key) || Norm(h) == Norm(f.LabelEn) || Norm(h) == Norm(f.LabelAr));
            map[f.Key] = match;
        }
        return map;
    }

    public async Task<ImportJobDto> SetMappingAsync(Guid importId, Dictionary<string, string?> mapping, CancellationToken ct)
    {
        var job = await GetAsync(importId, ct);
        var imp = Importer(job.ImporterKey);
        if (job.Status is not ("uploaded" or "validated" or "dry_run_done")) throw new ConflictException("import_invalid_state");
        var clean = imp.Schema.Fields.ToDictionary(f => f.Key, f => mapping.GetValueOrDefault(f.Key));
        await UpdateAsync(importId, "UPDATE kernel.import_job SET mapping = $2::jsonb, status = 'uploaded', counts = NULL WHERE id = $1",
            ct, JsonSerializer.Serialize(clean, Json));
        return await GetAsync(importId, ct);
    }

    public async Task<ImportJobDto> SetOptionsAsync(Guid importId, JsonElement options, CancellationToken ct)
    {
        var job = await GetAsync(importId, ct);
        Importer(job.ImporterKey);
        if (job.Status is not ("uploaded" or "validated" or "dry_run_done")) throw new ConflictException("import_invalid_state");
        if (options.ValueKind != JsonValueKind.Object) throw new ValidationFailedException(new Dictionary<string, string[]> { ["options"] = ["object"] });
        await UpdateAsync(importId, "UPDATE kernel.import_job SET options = $2::jsonb, status = 'uploaded', counts = NULL WHERE id = $1",
            ct, options.GetRawText());
        return await GetAsync(importId, ct);
    }

    public async Task<ImportJobDto> DryRunAsync(Guid importId, CancellationToken ct)
    {
        var job = await GetAsync(importId, ct);
        var imp = Importer(job.ImporterKey);
        if (job.Status is not ("uploaded" or "validated" or "dry_run_done")) throw new ConflictException("import_invalid_state");

        var (valid, errors) = await ValidateAllAsync(imp, job, ct);
        if (imp is IImportAuthorizer authorizer) await authorizer.AuthorizeAsync(valid, ct);
        var outcomes = await imp.ClassifyAsync(valid, ct);
        var counts = new ImportCounts(
            outcomes.Values.Count(o => o == RowOutcome.Create), outcomes.Values.Count(o => o == RowOutcome.Update),
            outcomes.Values.Count(o => o == RowOutcome.Unchanged), ErrorRows(errors),
            (imp as IImportBatchRules)?.Summarize(valid), WarningRows(errors));

        await uow.ExecuteAsync(async c =>
        {
            await Exec("DELETE FROM kernel.import_row_error WHERE import_id = $1", c, importId);
            foreach (var (rowNo, e) in errors)
                await Exec("""
                    INSERT INTO kernel.import_row_error (import_id, tenant_id, row_no, "column", code, message_en, message_ar, level)
                    VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
                    """, c, importId, tenant.TenantId, rowNo, (object?)e.Column ?? DBNull.Value, e.Code, e.MessageEn, e.MessageAr,
                    e.Warning ? "warning" : "error");
            await Exec("UPDATE kernel.import_job SET status = 'dry_run_done', counts = $2::jsonb WHERE id = $1",
                c, importId, JsonSerializer.Serialize(counts, Json));
        }, ct);
        return await GetAsync(importId, ct);
    }

    public async Task<ImportJobDto> CommitAsync(Guid importId, CancellationToken ct)
    {
        var job = await GetAsync(importId, ct);
        Importer(job.ImporterKey);
        if (job.Status == "committing" || job.Status == "done") return job; // idempotent
        if (job.Status != "dry_run_done") throw new ConflictException("import_invalid_state");
        if (Importer(job.ImporterKey) is IImportAuthorizer authorizer) await authorizer.AuthorizeAsync((await ValidateAllAsync(Importer(job.ImporterKey), job, ct)).Valid, ct);
        await UpdateAsync(importId, "UPDATE kernel.import_job SET status = 'committing' WHERE id = $1 AND status = 'dry_run_done'", ct);
        jobs.EnqueueForTenant<ImportCommitJob>(tenant.TenantId, $"import-commit:{importId}", new ImportCommitJob.Args(importId));
        return await GetAsync(importId, ct);
    }

    public async Task<ImportJobDto> CancelAsync(Guid importId, CancellationToken ct)
    {
        var job = await GetAsync(importId, ct);
        Importer(job.ImporterKey);
        if (job.Status is "committing" or "done" or "failed") throw new ConflictException("import_invalid_state");
        await UpdateAsync(importId, "UPDATE kernel.import_job SET status = 'cancelled', finished_at = now() WHERE id = $1", ct);
        return await GetAsync(importId, ct);
    }

    public async Task<ImportJobDto> GetAsync(Guid importId, CancellationToken ct)
    {
        var job = await GetForSystemAsync(importId, ct);
        Importer(job.ImporterKey); // permission check on read too
        return job;
    }

    /// <summary>Loads a job without a permission check (system jobs; the user was checked when they started it).</summary>
    internal async Task<ImportJobDto> GetForSystemAsync(Guid importId, CancellationToken ct) =>
        (await QueryJobsAsync("WHERE id = $1", ct, importId)).FirstOrDefault() ?? throw new NotFoundException();

    public async Task<IReadOnlyList<ImportJobDto>> HistoryAsync(string? importerKey, CancellationToken ct)
    {
        var allowed = importers.Where(i => permissions.Has(i.Permission)).Select(i => i.Key).ToArray();
        if (importerKey is not null) { Importer(importerKey); allowed = [importerKey]; }
        if (allowed.Length == 0) return [];
        // One array parameter, not one parameter per key (a string[] would bind to params object[] itself).
        return await QueryJobsAsync("WHERE importer_key = ANY($1) ORDER BY started_at DESC LIMIT 100", ct, (object)allowed);
    }

    public async Task<IReadOnlyList<ImportRowErrorDto>> ErrorsAsync(Guid importId, string language, CancellationToken ct)
    {
        await GetAsync(importId, ct);
        return await ErrorsCoreAsync(importId, language, ct);
    }

    private async Task<IReadOnlyList<ImportRowErrorDto>> ErrorsCoreAsync(Guid importId, string language, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT row_no, "column", code, message_en, message_ar, level FROM kernel.import_row_error
            WHERE import_id = $1 ORDER BY row_no, level LIMIT 100000
            """, conn, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = importId });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ImportRowErrorDto>();
        while (await r.ReadAsync(ct))
            list.Add(new ImportRowErrorDto(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2),
                language == "ar" ? r.GetString(4) : r.GetString(3), r.GetString(5)));
        return list;
    }

    public async Task<(byte[] Content, string FileName)> ErrorFileAsync(Guid importId, CancellationToken ct)
    {
        var job = await GetAsync(importId, ct);
        if (job.ErrorFileId is { } fid)
        {
            var (stream, name, _) = await files.OpenReadAsync(fid, ct);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            return (ms.ToArray(), name);
        }
        return (await BuildErrorFileAsync(job, ct), $"{job.ImporterKey}-errors.xlsx");
    }

    internal async Task<byte[]> BuildErrorFileAsync(ImportJobDto job, CancellationToken ct)
    {
        var imp = Importer(job.ImporterKey, check: false);
        var (header, rows) = await ParseAsync(imp, job.FileId!.Value, job.Mapping, ct);
        var lang = await LanguageOfAsync(job.Id, ct);
        // Skipped rows (errors) and imported-with-warnings rows, each with its level and messages.
        var issues = (await ErrorsCoreAsync(job.Id, lang, ct)).GroupBy(e => e.RowNo).ToDictionary(g => g.Key, g => (
            Level: g.Any(e => e.Level == "error") ? (lang == "ar" ? "خطأ" : "Error") : (lang == "ar" ? "تحذير" : "Warning"),
            Message: string.Join("; ", g.Select(e => e.Message))));
        List<IReadOnlyList<string?>> output = [[.. header, lang == "ar" ? "المستوى" : "Level", lang == "ar" ? "الخطأ" : "Error"]];
        foreach (var (rowNo, cells) in rows)
            if (issues.TryGetValue(rowNo, out var issue)) output.Add([.. cells, issue.Level, issue.Message]);
        return Tabular.WriteXlsx("errors", output, 1, lang == "ar");
    }

    private async Task<string> LanguageOfAsync(Guid importId, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT language FROM kernel.import_job WHERE id = $1", conn, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter { Value = importId });
        return (string?)await cmd.ExecuteScalarAsync(ct) ?? "en";
    }

    /// <summary>Parses the uploaded file: returns the header and data rows (1-based sheet row numbers).</summary>
    internal async Task<(List<string> Header, List<(int RowNo, string?[] Cells)> Rows)> ParseAsync(
        IImporter imp, Guid fileId, Dictionary<string, string?>? _, CancellationToken ct)
    {
        var (stream, name, _) = await files.OpenReadAsync(fileId, ct);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        var all = Tabular.Read(ms.ToArray(), name);
        if (all.Count == 0) return ([], []);
        var header = all[0].Select(h => h?.Trim() ?? "").ToList();
        var start = 1;
        var arLabels = imp.Schema.Fields.Select(f => f.LabelAr).ToHashSet();
        if (all.Count > 1 && all[1].Count(c => c is not null && arLabels.Contains(c.Replace("*", "").Trim())) >= Math.Max(1, arLabels.Count / 2))
            start = 2; // the Arabic header row of our template
        var example = imp.Schema.Fields.Select(f => f.Example).ToArray();
        var rows = new List<(int, string?[])>();
        for (var i = start; i < all.Count; i++)
        {
            var cells = all[i];
            if (i == start && IsExampleRow(cells, header, imp, example)) continue;
            rows.Add((i + 1, cells));
        }
        return (header, rows);
    }

    private static bool IsExampleRow(string?[] cells, List<string> header, IImporter imp, string?[] example)
    {
        var map = SuggestMapping(imp, header);
        var fields = imp.Schema.Fields;
        var compared = 0;
        for (var f = 0; f < fields.Count; f++)
        {
            if (map[fields[f].Key] is not { } col) continue;
            var idx = header.IndexOf(col);
            var v = idx >= 0 && idx < cells.Length ? cells[idx] : null;
            if ((v ?? "") != (example[f] ?? "")) return false;
            compared++;
        }
        return compared > 0;
    }

    /// <summary>Rows skipped because of at least one error.</summary>
    internal static int ErrorRows(IEnumerable<(int RowNo, RowError Error)> issues) =>
        issues.Where(i => !i.Error.Warning).Select(i => i.RowNo).Distinct().Count();

    /// <summary>Rows imported despite warnings (no error on the same row).</summary>
    internal static int WarningRows(IEnumerable<(int RowNo, RowError Error)> issues)
    {
        var list = issues.ToList();
        var bad = list.Where(i => !i.Error.Warning).Select(i => i.RowNo).ToHashSet();
        return list.Where(i => i.Error.Warning && !bad.Contains(i.RowNo)).Select(i => i.RowNo).Distinct().Count();
    }

    internal async Task<(List<ImportRow> Valid, List<(int RowNo, RowError Error)> Errors)> ValidateAllAsync(
        IImporter imp, ImportJobDto job, CancellationToken ct)
    {
        context.Options = job.Options;
        context.StartedBy = job.StartedBy;
        var (header, rows) = await ParseAsync(imp, job.FileId!.Value, job.Mapping, ct);
        var mapping = job.Mapping ?? SuggestMapping(imp, header);
        var valid = new List<ImportRow>();
        var errors = new List<(int, RowError)>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rowNo, cells) in rows)
        {
            var values = new Dictionary<string, string?>();
            foreach (var f in imp.Schema.Fields)
            {
                var col = mapping.GetValueOrDefault(f.Key);
                var idx = col is null ? -1 : header.IndexOf(col);
                values[f.Key] = idx >= 0 && idx < cells.Length ? cells[idx] : null;
            }
            var row = new ImportRow(rowNo, values);
            var rowErrors = imp.Schema.Fields.Select(f => FieldChecks.Check(f, values[f.Key])).OfType<RowError>().ToList();
            if (rowErrors.Count == 0) rowErrors.AddRange(imp.Validate(row));
            if (rowErrors.All(e => e.Warning) && !seenKeys.Add(imp.NaturalKey(row)))
                rowErrors.Add(new RowError(null, "duplicate_in_file", "This row repeats an earlier row in the file.", "هذا الصف مكرر في الملف."));
            // Warnings alone don't stop a row; any error does.
            if (rowErrors.All(e => e.Warning)) valid.Add(row);
            errors.AddRange(rowErrors.Select(e => (rowNo, e)));
        }
        if (imp is IImportBatchRules rules)
        {
            var batch = await rules.ValidateBatchAsync(valid, ct);
            var bad = batch.Where(b => !b.Error.Warning).Select(b => b.RowNo).ToHashSet();
            errors.AddRange(batch);
            valid = rules.Order(valid.Where(r => !bad.Contains(r.RowNo)).ToList()).ToList();
        }
        return (valid, errors);
    }

    private async Task<List<ImportJobDto>> QueryJobsAsync(string where, CancellationToken ct, params object[] args)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"""
            SELECT id, importer_key, status, file_id, mapping::text, counts::text, committed_rows, error_file_id,
                   started_by, started_at, finished_at, columns, options::text
            FROM kernel.import_job {where}
            """, conn, session.Transaction);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ImportJobDto>();
        while (await r.ReadAsync(ct))
            list.Add(new ImportJobDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                r.IsDBNull(4) ? null : JsonSerializer.Deserialize<Dictionary<string, string?>>(r.GetString(4), Json),
                r.IsDBNull(5) ? null : JsonSerializer.Deserialize<ImportCounts>(r.GetString(5), Json),
                r.GetInt32(6), r.IsDBNull(7) ? null : r.GetGuid(7), r.IsDBNull(8) ? null : r.GetString(8),
                r.GetFieldValue<DateTimeOffset>(9), r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10), r.GetFieldValue<string[]>(11),
                r.IsDBNull(12) ? null : JsonDocument.Parse(r.GetString(12)).RootElement.Clone()));
        return list;
    }

    private Task UpdateAsync(Guid importId, string sql, CancellationToken ct, params object[] extra) =>
        uow.ExecuteAsync(c => Exec(sql, c, [importId, .. extra]), ct);

    private async Task Exec(string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        foreach (var a in args)
            cmd.Parameters.Add(a is string s && sql.Contains("::jsonb")
                ? new NpgsqlParameter { Value = s, NpgsqlDbType = NpgsqlDbType.Text }
                : new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// Commits valid rows in chunks of 500, each chunk in its own transaction that also advances committed_rows.
/// After a crash, Hangfire retries the job, which resumes after the last committed chunk.
/// </summary>
public sealed class ImportCommitJob(IServiceProvider sp, IUnitOfWork uow, DbSession session, IOutbox outbox, IAuditWriter audit, IFileService files)
    : ITenantJob
{
    public sealed record Args(Guid ImportId);

    /// <summary>Test hook: throw after N chunks to simulate a crash.</summary>
    internal static Func<int, bool>? CrashAfterChunk;

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var importId = context.ArgsAs<Args>()!.ImportId;
        var pipeline = (ImportPipeline)sp.GetRequiredService<IImportPipeline>();
        var job = await LoadAsync(pipeline, importId, ct);
        if (job.Status != "committing") return;
        var imp = pipeline.Importer(job.ImporterKey, check: false);

        var (valid, errors) = await pipeline.ValidateAllAsync(imp, job, ct);
        var totals = new int[3];
        var chunkNo = 0;
        for (var offset = job.CommittedRows; offset < valid.Count; offset += ImportPipeline.ChunkSize)
        {
            var chunk = valid.Skip(offset).Take(ImportPipeline.ChunkSize).ToList();
            await uow.ExecuteAsync(async c =>
            {
                var res = await imp.ApplyAsync(chunk, c);
                (totals[0], totals[1], totals[2]) = (totals[0] + res.Created, totals[1] + res.Updated, totals[2] + res.Unchanged);
                await using var cmd = new NpgsqlCommand("UPDATE kernel.import_job SET committed_rows = $2 WHERE id = $1",
                    session.Connection, session.Transaction);
                cmd.Parameters.Add(new NpgsqlParameter { Value = importId });
                cmd.Parameters.Add(new NpgsqlParameter { Value = offset + chunk.Count });
                await cmd.ExecuteNonQueryAsync(c);
            }, ct);
            chunkNo++;
            if (CrashAfterChunk?.Invoke(chunkNo) == true) throw new InvalidOperationException("simulated crash");
        }

        var errorRows = ImportPipeline.ErrorRows(errors);
        var warningRows = ImportPipeline.WarningRows(errors);
        Guid? errorFileId = null;
        if (errorRows > 0)
        {
            var bytes = await pipeline.BuildErrorFileAsync(job, ct);
            errorFileId = await files.StoreGeneratedAsync("kernel.import", importId.ToString(), $"{job.ImporterKey}-errors.xlsx",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", bytes, ct);
        }

        await uow.ExecuteAsync(async c =>
        {
            // Totals are re-derived from the dry-run counts when resuming (earlier chunks were applied by a previous attempt).
            var counts = job.CommittedRows == 0
                ? new ImportCounts(totals[0], totals[1], totals[2], errorRows, null, warningRows)
                : job.Counts! with { Error = errorRows, Warning = warningRows };
            await using var cmd = new NpgsqlCommand("""
                UPDATE kernel.import_job SET status = 'done', finished_at = now(), counts = $2::jsonb, error_file_id = $3
                WHERE id = $1 AND status = 'committing'
                """, session.Connection, session.Transaction);
            cmd.Parameters.Add(new NpgsqlParameter { Value = importId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(counts, new JsonSerializerOptions(JsonSerializerDefaults.Web)), NpgsqlDbType = NpgsqlDbType.Text });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)errorFileId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            if (await cmd.ExecuteNonQueryAsync(c) == 0) return; // another attempt already finished it
            audit.Record(AuditAction.ImportCommitted, "import", importId.ToString(), after: counts);
            outbox.Publish(new ImportCompleted(importId, job.ImporterKey, counts.Create, counts.Update, counts.Error));
        }, ct);
    }

    private static Task<ImportJobDto> LoadAsync(ImportPipeline pipeline, Guid importId, CancellationToken ct) =>
        pipeline.GetForSystemAsync(importId, ct);
}
