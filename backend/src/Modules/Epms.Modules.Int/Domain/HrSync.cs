using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Epms.Modules.Int.Domain;

/// <summary>RFC 4180 CSV: quoted fields with doubled quotes and line breaks, a UTF-8 BOM, and the delimiter detected from the header line.</summary>
public static class Csv
{
    public sealed record Table(IReadOnlyList<string> Header, IReadOnlyList<string[]> Rows, char Delimiter);

    public static char DetectDelimiter(string headerLine)
    {
        var counts = new Dictionary<char, int> { [','] = 0, [';'] = 0, ['\t'] = 0, ['|'] = 0 };
        var quoted = false;
        foreach (var c in headerLine)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && counts.ContainsKey(c)) counts[c]++;
        }
        return counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key == ',' ? 0 : 1).First().Key;
    }

    public static Table Parse(string text, int maxRows = 200_000)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var firstBreak = text.IndexOfAny(['\r', '\n']);
        var delimiter = DetectDelimiter(firstBreak < 0 ? text : text[..firstBreak]);
        var records = new List<string[]>();
        var field = new StringBuilder();
        var row = new List<string>();
        var quoted = false;
        var i = 0;
        void EndField() { row.Add(field.ToString()); field.Clear(); }
        void EndRow()
        {
            EndField();
            if (!(row.Count == 1 && row[0].Length == 0)) records.Add([.. row]);
            row.Clear();
            if (records.Count > maxRows + 1) throw new FormatException("too_many_rows");
        }
        while (i < text.Length)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                    quoted = false;
                }
                else field.Append(c);
                i++;
                continue;
            }
            if (c == '"' && field.Length == 0) quoted = true;
            else if (c == delimiter) EndField();
            else if (c == '\r') { EndRow(); if (i + 1 < text.Length && text[i + 1] == '\n') i++; }
            else if (c == '\n') EndRow();
            else field.Append(c);
            i++;
        }
        if (quoted) throw new FormatException("unterminated_quote");
        if (field.Length > 0 || row.Count > 0) EndRow();
        if (records.Count == 0) return new Table([], [], delimiter);
        var header = records[0].Select(h => h.Trim()).ToList();
        return new Table(header, records.Skip(1).ToList(), delimiter);
    }
}

/// <summary>EPMS attributes an HR record maps onto (the mapping editor's field list).</summary>
public static class HrFields
{
    // Same field keys as the directory mapping and the screens (camelCase).
    public const string EmployeeNo = "employeeNo", Email = "email", NameEn = "nameEn", NameAr = "nameAr", OrgUnit = "orgUnitCode",
        JobTitle = "jobTitleEn", ManagerEmail = "managerEmail", ManagerEmployeeNo = "managerEmployeeNo", Location = "location",
        EmploymentType = "employmentType", Status = "status";

    public static readonly string[] All = [EmployeeNo, Email, NameEn, NameAr, OrgUnit, JobTitle, ManagerEmail, ManagerEmployeeNo, Location, EmploymentType, Status];
    public static readonly string[] Required = [EmployeeNo, Email, NameEn];

    /// <summary>Fields whose change makes a mover (the org placement); other changes are plain updates.</summary>
    public static readonly string[] Placement = [OrgUnit, ManagerEmail, ManagerEmployeeNo, Location];

    /// <summary>Default mapping: EPMS field → CSV column (a Workday-style export).</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultMapping = new Dictionary<string, string>
    {
        [EmployeeNo] = "Employee_ID", [Email] = "Work_Email", [NameEn] = "First_Name + ' ' + Last_Name", [NameAr] = "Name_Arabic",
        [OrgUnit] = "Department_Code", [JobTitle] = "Job_Title", [ManagerEmail] = "Manager_Email", [Location] = "Location",
        [EmploymentType] = "Worker_Type", [Status] = "Status",
    };

    /// <summary>Status values that mean the person has left (leaver even when the row is still in the file).</summary>
    public static readonly string[] LeftStatuses = ["terminated", "inactive", "leaver", "left", "separated", "withdrawn"];

    public static bool IsLeft(string? status) => status is not null && LeftStatuses.Contains(status.Trim().ToLowerInvariant());
}

/// <summary>
/// The mapping language: an expression per EPMS field built from column names, quoted literals and functions joined with <c>+</c>,
/// e.g. <c>First_Name + ' ' + Last_Name</c>, <c>lower(Work_Email)</c>, <c>trim(Dept)</c>, <c>upper(Code)</c>. Column names are case-insensitive.
/// </summary>
public static partial class HrMapping
{
    [GeneratedRegex(@"^(lower|upper|trim)\((.+)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex Function();

    public static string? Evaluate(string expression, IReadOnlyDictionary<string, string> row)
    {
        var parts = Split(expression);
        if (parts.Count == 0) return null;
        var sb = new StringBuilder();
        var any = false;
        foreach (var p in parts)
        {
            var v = Term(p.Trim(), row);
            if (v is null) continue;
            sb.Append(v);
            any |= !IsLiteral(p.Trim());
        }
        var s = sb.ToString().Trim();
        return any && s.Length > 0 ? s : null;
    }

    /// <summary>Columns an expression reads (validation against the file header).</summary>
    public static IReadOnlyList<string> Columns(string expression) =>
        Split(expression).Select(p => p.Trim()).Where(p => !IsLiteral(p)).Select(p => Function().Match(p) is { Success: true } m ? m.Groups[2].Value.Trim() : p).ToList();

    private static bool IsLiteral(string p) => p.Length >= 2 && (p[0] == '\'' && p[^1] == '\'' || p[0] == '"' && p[^1] == '"');

    private static string? Term(string p, IReadOnlyDictionary<string, string> row)
    {
        if (IsLiteral(p)) return p[1..^1];
        if (Function().Match(p) is { Success: true } m)
        {
            var inner = Term(m.Groups[2].Value.Trim(), row);
            return inner is null ? null : m.Groups[1].Value.ToLowerInvariant() switch
            {
                "lower" => inner.ToLowerInvariant(),
                "upper" => inner.ToUpperInvariant(),
                _ => inner.Trim(),
            };
        }
        return row.TryGetValue(p, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
    }

    private static List<string> Split(string expression)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        char? quote = null;
        var depth = 0;
        foreach (var c in expression)
        {
            if (quote is not null) { sb.Append(c); if (c == quote) quote = null; continue; }
            if (c is '\'' or '"') { quote = c; sb.Append(c); continue; }
            if (c == '(') depth++;
            if (c == ')') depth--;
            if (c == '+' && depth == 0) { parts.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        if (sb.ToString().Trim().Length > 0) parts.Add(sb.ToString());
        return parts.Where(p => p.Trim().Length > 0).ToList();
    }

    /// <summary>Maps one CSV row (column → value) to an EPMS record (field → value; missing fields left out).</summary>
    public static SortedDictionary<string, string> Map(IReadOnlyDictionary<string, string> mapping, IReadOnlyDictionary<string, string> row)
    {
        var record = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, expr) in mapping)
        {
            if (!HrFields.All.Contains(field) || string.IsNullOrWhiteSpace(expr)) continue;
            if (Evaluate(expr, row) is { } v) record[field] = field is HrFields.Email or HrFields.ManagerEmail ? v.ToLowerInvariant() : v;
        }
        return record;
    }

    /// <summary>Mapping problems against a header: unknown EPMS fields, missing required fields, required columns not in the file.</summary>
    public static IReadOnlyDictionary<string, string[]> Validate(IReadOnlyDictionary<string, string> mapping, IReadOnlyCollection<string>? header)
    {
        var errors = new Dictionary<string, string[]>();
        foreach (var f in mapping.Keys.Where(k => !HrFields.All.Contains(k))) errors[$"mapping.{f}"] = ["unknown_field"];
        foreach (var f in HrFields.Required.Where(r => !mapping.TryGetValue(r, out var e) || string.IsNullOrWhiteSpace(e))) errors[$"mapping.{f}"] = ["required"];
        if (header is not null)
        {
            var cols = new HashSet<string>(header, StringComparer.OrdinalIgnoreCase);
            // Optional fields whose columns are absent are simply left empty (one mapping serves exports with fewer columns).
            foreach (var (f, e) in mapping.Where(kv => HrFields.Required.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)))
                if (Columns(e).Any(c => !cols.Contains(c))) errors[$"mapping.{f}"] = ["column_not_found"];
        }
        return errors;
    }
}

/// <summary>A person's last applied HR record.</summary>
public sealed record SnapshotEntry(IReadOnlyDictionary<string, string> Record, bool Active, Guid? UserId);

/// <summary>One change the engine found: the event, the new record, the field diff, and an error code for rows that can't be applied.</summary>
public sealed record JmlChange(int Seq, string EmployeeNo, string? Name, string Event, IReadOnlyDictionary<string, string> Record,
    IReadOnlyDictionary<string, (string? From, string? To)> Diff, string? ErrorCode);

/// <summary>
/// Joiner / mover / leaver detection against the last snapshot by employee number (ADM-02). Pure: the same file against the snapshot it
/// produced is all noop (SDC-07). Rows that can't be read are returned with an error code so the valid rows still apply.
/// </summary>
public static partial class JmlEngine
{
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex Email();

    public sealed record Result(IReadOnlyList<JmlChange> Changes, int Records)
    {
        public int Count(string evt) => Changes.Count(c => c.Event == evt && c.ErrorCode is null);
        public int Errors => Changes.Count(c => c.ErrorCode is not null);
    }

    public static Result Diff(IReadOnlyDictionary<string, SnapshotEntry> snapshot, Csv.Table table, IReadOnlyDictionary<string, string> mapping,
        bool fullFile = true)
    {
        var changes = new List<JmlChange>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seq = 0;
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var raw = table.Rows[r];
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < table.Header.Count && c < raw.Length; c++) row[table.Header[c]] = raw[c];
            var record = HrMapping.Map(mapping, row);
            var empNo = record.GetValueOrDefault(HrFields.EmployeeNo) ?? $"row-{r + 2}";
            var name = record.GetValueOrDefault(HrFields.NameEn);
            seq++;
            string? error = null;
            if (raw.Length != table.Header.Count) error = "column_count";
            else if (HrFields.Required.FirstOrDefault(f => !record.ContainsKey(f)) is { } missing) error = $"missing_{missing}";
            else if (!Email().IsMatch(record[HrFields.Email])) error = "invalid_email";
            else if (record.TryGetValue(HrFields.ManagerEmail, out var me) && !Email().IsMatch(me)) error = "invalid_manager_email";
            else if (!seen.Add(empNo)) error = "duplicate_employee_no";
            if (error is not null)
            {
                changes.Add(new JmlChange(seq, empNo, name, snapshot.ContainsKey(empNo) ? JmlEvents.Update : JmlEvents.Join, record, new Dictionary<string, (string?, string?)>(), error));
                continue;
            }

            var left = HrFields.IsLeft(record.GetValueOrDefault(HrFields.Status));
            snapshot.TryGetValue(empNo, out var prev);
            var known = prev is { Active: true };
            string evt;
            if (left) evt = known ? JmlEvents.Leave : JmlEvents.Noop;
            else if (!known) evt = JmlEvents.Join;
            else
            {
                var diffFields = FieldDiff(prev!.Record, record);
                evt = diffFields.Count == 0 ? JmlEvents.Noop : diffFields.Keys.Any(HrFields.Placement.Contains) ? JmlEvents.Move : JmlEvents.Update;
            }
            changes.Add(new JmlChange(seq, empNo, name, evt, record, FieldDiff(prev?.Record, record), null));
        }

        // A full export: an active person missing from the file has left.
        if (fullFile)
            foreach (var (empNo, prev) in snapshot.Where(kv => kv.Value.Active && !seen.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                changes.Add(new JmlChange(++seq, empNo, prev.Record.GetValueOrDefault(HrFields.NameEn), JmlEvents.Leave, prev.Record,
                    new Dictionary<string, (string?, string?)> { [HrFields.Status] = (prev.Record.GetValueOrDefault(HrFields.Status), "missing_from_file") }, null));
        return new Result(changes, table.Rows.Count);
    }

    public static Dictionary<string, (string? From, string? To)> FieldDiff(IReadOnlyDictionary<string, string>? before, IReadOnlyDictionary<string, string> after)
    {
        var d = new Dictionary<string, (string?, string?)>();
        foreach (var k in (before?.Keys ?? []).Union(after.Keys).Order(StringComparer.Ordinal))
        {
            var a = before?.GetValueOrDefault(k);
            var b = after.GetValueOrDefault(k);
            if (!string.Equals(a, b, StringComparison.Ordinal)) d[k] = (a, b);
        }
        return d;
    }

    /// <summary>Safety stop (truncated files): more leavers than the threshold share of active people.</summary>
    public static bool ExceedsSafety(int leavers, int activeInSnapshot, decimal thresholdPct) =>
        activeInSnapshot > 0 && leavers > 0 && leavers * 100m / activeInSnapshot > thresholdPct;

    public static byte[] Hash(IReadOnlyDictionary<string, string> record) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new SortedDictionary<string, string>(record.ToDictionary(), StringComparer.Ordinal))));
}

/// <summary>
/// A five-field cron schedule (minute hour day-of-month month day-of-week) in the tenant's time zone: numbers, <c>*</c>, lists, ranges and
/// steps. Used to decide whether a scheduled HR run is due.
/// </summary>
public static class CronSchedule
{
    public static bool IsValid(string cron)
    {
        try { _ = Fields(cron); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>The latest scheduled minute in (after, now], or null.</summary>
    public static DateTime? LastOccurrence(string cron, DateTime afterLocal, DateTime nowLocal)
    {
        var f = Fields(cron);
        var t = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, nowLocal.Hour, nowLocal.Minute, 0, nowLocal.Kind);
        var floor = afterLocal > nowLocal.AddMinutes(-60 * 24 * 8) ? afterLocal : nowLocal.AddMinutes(-60 * 24 * 8);
        for (; t > floor; t = t.AddMinutes(-1))
            if (f[0].Contains(t.Minute) && f[1].Contains(t.Hour) && f[2].Contains(t.Day) && f[3].Contains(t.Month) && f[4].Contains((int)t.DayOfWeek))
                return t;
        return null;
    }

    private static HashSet<int>[] Fields(string cron)
    {
        var parts = (cron ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5) throw new FormatException("cron_fields");
        (int Min, int Max)[] ranges = [(0, 59), (0, 23), (1, 31), (1, 12), (0, 7)];
        var result = new HashSet<int>[5];
        for (var i = 0; i < 5; i++)
        {
            var set = new HashSet<int>();
            foreach (var item in parts[i].Split(','))
            {
                var step = 1;
                var range = item;
                if (item.Contains('/'))
                {
                    var s = item.Split('/');
                    range = s[0];
                    if (!int.TryParse(s[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1) throw new FormatException("cron_step");
                }
                int lo, hi;
                if (range == "*") (lo, hi) = ranges[i];
                else if (range.Contains('-'))
                {
                    var b = range.Split('-');
                    if (!int.TryParse(b[0], out lo) || !int.TryParse(b[1], out hi)) throw new FormatException("cron_range");
                }
                else if (int.TryParse(range, out lo)) hi = item.Contains('/') ? ranges[i].Max : lo;
                else throw new FormatException("cron_value");
                if (lo < ranges[i].Min || hi > ranges[i].Max || lo > hi) throw new FormatException("cron_range");
                for (var v = lo; v <= hi; v += step) set.Add(i == 4 && v == 7 ? 0 : v);
            }
            result[i] = set;
        }
        return result;
    }
}
