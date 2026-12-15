using System.Globalization;
using System.Text.Json;
using System.Net.Mail;

namespace Epms.Kernel.Imports;

public enum ImportFieldType { Text, Integer, Decimal, Date, Boolean, Email }

public sealed record ImportField(
    string Key, string LabelEn, string LabelAr, bool Required, ImportFieldType Type = ImportFieldType.Text,
    string? Example = null, int MaxLength = 500);

public sealed record ImportSchema(IReadOnlyList<ImportField> Fields);

/// <summary>One data row after column mapping: field key → raw cell text.</summary>
public sealed class ImportRow(int rowNo, IReadOnlyDictionary<string, string?> values)
{
    public int RowNo { get; } = rowNo;
    public IReadOnlyDictionary<string, string?> Values { get; } = values;
    public string? Get(string key) => Values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

/// <summary>A problem with a row. Errors skip the row; warnings (<see cref="Warning"/>) are reported and the row is still imported.</summary>
public sealed record RowError(string? Column, string Code, string MessageEn, string MessageAr, bool Warning = false);

public enum RowOutcome { Create, Update, Unchanged }

public sealed record ImportApplyResult(int Created, int Updated, int Unchanged);

/// <summary>
/// Per-job options an importer defines (e.g. assignment rules), set with PUT /imports/{id}/options. Scoped: the pipeline fills it
/// before any importer hook runs, in the request and in the background commit alike.
/// </summary>
public sealed class ImportContext
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public JsonElement? Options { get; internal set; }
    /// <summary>The user who started the import job (also in the background commit, where the scope has no user).</summary>
    public string? StartedBy { get; internal set; }
    public T? OptionsAs<T>() where T : class =>
        Options is { ValueKind: JsonValueKind.Object } o ? o.Deserialize<T>(Json) : null;
}

/// <summary>
/// Optional importer hook for checks that depend on who runs the import (e.g. may this user grant these roles?).
/// Called in the user's request at dry run and again at commit; the background commit job runs as the system and skips it.
/// </summary>
public interface IImportAuthorizer
{
    Task AuthorizeAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct);
}

/// <summary>
/// Optional importer hook for rules that need the whole file: references between rows (a parent code defined further down),
/// cycles, and the order rows are applied in (parents first). The order must be deterministic: a resumed commit relies on it.
/// </summary>
public interface IImportBatchRules
{
    /// <summary>Errors for rows that are valid on their own but not together with the rest of the file. Must not write.</summary>
    Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct);
    /// <summary>The order rows are applied in.</summary>
    IReadOnlyList<ImportRow> Order(IReadOnlyList<ImportRow> rows) => rows;
    /// <summary>Extra facts shown in the dry-run report (e.g. the resulting tree depth), keyed by a stable name.</summary>
    IReadOnlyDictionary<string, string>? Summarize(IReadOnlyList<ImportRow> rows) => null;
}

/// <summary>
/// Extension point every data-owning module implements (SDC-24). The kernel handles files, mapping,
/// type checks, dry run, chunking, resume, error files and history.
/// </summary>
public interface IImporter
{
    string Key { get; }
    string LabelEn { get; }
    string LabelAr { get; }
    /// <summary>Permission key needed to run this importer (never a role).</summary>
    string Permission { get; }
    ImportSchema Schema { get; }

    /// <summary>Business validation beyond required/type checks. Must not write.</summary>
    IReadOnlyList<RowError> Validate(ImportRow row);

    /// <summary>Stable natural key used for idempotent re-runs (e.g. a code or an email).</summary>
    string NaturalKey(ImportRow row);

    /// <summary>Classifies valid rows against current data, keyed by natural key. Must not write.</summary>
    Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct);

    /// <summary>Upserts one chunk inside the caller's transaction. Must be idempotent by natural key.</summary>
    Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct);
}

/// <summary>Parsers for cell values that passed the field type check, shared by importers.</summary>
public static class ImportValues
{
    /// <summary>A Boolean cell (true/false, yes/no, 1/0, نعم/لا); null when empty.</summary>
    public static bool? Bool(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "1" or "نعم" => true,
        "false" or "no" or "0" or "لا" => false,
        _ => null,
    };

    /// <summary>A list cell separated by ; , or the Arabic semicolon, trimmed, without empty items.</summary>
    public static IReadOnlyList<string> List(string? raw) =>
        (raw ?? "").Split([';', ',', '؛', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static DateOnly? Date(string? raw) =>
        DateOnly.TryParse(raw, CultureInfo.InvariantCulture, out var d) ? d : null;

    public static int? Int(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
}

internal static class FieldChecks
{
    public static RowError? Check(ImportField f, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return f.Required ? new RowError(f.Key, "required", $"{f.LabelEn} is required.", $"{f.LabelAr} مطلوب.") : null;
        var v = raw.Trim();
        if (v.Length > f.MaxLength)
            return new RowError(f.Key, "too_long", $"{f.LabelEn} is longer than {f.MaxLength} characters.", $"{f.LabelAr} أطول من {f.MaxLength} حرفًا.");
        var ok = f.Type switch
        {
            ImportFieldType.Integer => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            ImportFieldType.Decimal => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
            ImportFieldType.Date => DateOnly.TryParse(v, CultureInfo.InvariantCulture, out _),
            ImportFieldType.Boolean => v.ToLowerInvariant() is "true" or "false" or "yes" or "no" or "1" or "0" or "نعم" or "لا",
            ImportFieldType.Email => MailAddress.TryCreate(v, out var m) && m.Address == v,
            _ => true,
        };
        return ok ? null : new RowError(f.Key, "invalid_" + f.Type.ToString().ToLowerInvariant(),
            $"{f.LabelEn} has an invalid value.", $"قيمة {f.LabelAr} غير صحيحة.");
    }
}
