using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Epms.Modules.Adm.Domain;

/// <summary>
/// Document ID patterns (LIB-03). Tokens: <c>{TYPE}</c>, <c>{DEPT}</c>, <c>{YYYY}</c> and one running number <c>{###}</c>…<c>{######}</c>
/// (3–6 digits, zero-padded). Literal characters: A–Z, 0–9 and <c>- _ / .</c>.
/// </summary>
public static partial class IdPattern
{
    public const string Default = "{TYPE}-{DEPT}-{####}";

    [GeneratedRegex(@"\{[^{}]*\}")] private static partial Regex AnyToken();
    [GeneratedRegex(@"^(TYPE|DEPT|YYYY|#{3,6})$")] private static partial Regex KnownToken();
    [GeneratedRegex(@"^[A-Z0-9\-_/.]*$")] private static partial Regex Literal();

    /// <summary>Null when valid, otherwise an error code.</summary>
    public static string? Validate(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return "required";
        if (pattern.Length > 40) return "pattern_too_long";
        var tokens = AnyToken().Matches(pattern).Select(m => m.Value[1..^1]).ToList();
        if (tokens.Any(t => !KnownToken().IsMatch(t))) return "pattern_unknown_token";
        var numbers = tokens.Count(t => t.StartsWith('#'));
        if (numbers == 0) return "pattern_needs_number";
        if (numbers > 1) return "pattern_one_number";
        if (!Literal().IsMatch(AnyToken().Replace(pattern, ""))) return "pattern_invalid_chars";
        return null;
    }

    public static bool HasYear(string pattern) => pattern.Contains("{YYYY}", StringComparison.Ordinal);

    /// <summary>The counter a code draws from: per department, and per year when the pattern shows the year.</summary>
    public static string ScopeKey(string pattern, string dept, int year) => HasYear(pattern) ? $"{dept}|{year}" : dept;

    public static string Format(string pattern, string type, string dept, int year, long number) =>
        AnyToken().Replace(pattern, m => m.Value[1..^1] switch
        {
            "TYPE" => type,
            "DEPT" => dept,
            "YYYY" => year.ToString("D4", CultureInfo.InvariantCulture),
            var hashes => number.ToString(new string('0', hashes.Length), CultureInfo.InvariantCulture),
        });
}

public sealed record HolidayRule(DateOnly From, DateOnly To, bool RecurringHijri);

/// <summary>Working-day arithmetic for one tenant (ADM-07): weekend mask plus public holidays, some recurring on a Hijri date.</summary>
public sealed class WorkingCalendar(int workingDaysMask, IReadOnlyList<HolidayRule> holidays)
{
    public const int SundayToThursday = 0b0011111;
    private static readonly UmAlQuraCalendar Hijri = new();

    public int Mask { get; } = workingDaysMask;

    public static int MaskOf(IEnumerable<DayOfWeek> days) => days.Aggregate(0, (m, d) => m | 1 << (int)d);
    public static IReadOnlyList<DayOfWeek> DaysOf(int mask) => Enum.GetValues<DayOfWeek>().Where(d => (mask & 1 << (int)d) != 0).ToList();

    public bool IsWeekend(DateOnly day) => (Mask & 1 << (int)day.DayOfWeek) == 0;
    public bool IsWorkingDay(DateOnly day) => !IsWeekend(day) && !IsHoliday(day);

    public bool IsHoliday(DateOnly day) => holidays.Any(h => h.RecurringHijri ? MatchesHijri(h, day) : day >= h.From && day <= h.To);

    /// <summary>
    /// Counts <paramref name="days"/> working days after (or before, when negative) <paramref name="start"/>; the start day itself
    /// is never counted. Zero returns the start.
    /// </summary>
    public DateOnly AddWorkingDays(DateOnly start, int days)
    {
        var d = start;
        var step = days >= 0 ? 1 : -1;
        for (var left = Math.Abs(days); left > 0;)
        {
            d = d.AddDays(step);
            if (IsWorkingDay(d)) left--;
        }
        return d;
    }

    public DateOnly AddDays(DateOnly start, int days, bool workingDaysOnly) => workingDaysOnly ? AddWorkingDays(start, days) : start.AddDays(days);

    /// <summary>A Hijri-recurring holiday falls on the same Hijri month/day each Hijri year, for the same number of days.</summary>
    private static bool MatchesHijri(HolidayRule h, DateOnly day)
    {
        try
        {
            var from = h.From.ToDateTime(TimeOnly.MinValue);
            var (month, dom) = (Hijri.GetMonth(from), Hijri.GetDayOfMonth(from));
            var length = h.To.DayNumber - h.From.DayNumber;
            var hy = Hijri.GetYear(day.ToDateTime(TimeOnly.MinValue));
            foreach (var y in new[] { hy - 1, hy })
            {
                var start = DateOnly.FromDateTime(Hijri.ToDateTime(y, month, Math.Min(dom, Hijri.GetDaysInMonth(y, month)), 0, 0, 0, 0));
                if (day >= start && day <= start.AddDays(length)) return true;
            }
        }
        catch (ArgumentOutOfRangeException) { } // outside the Umm al-Qura table (1900–2077)
        return false;
    }
}

/// <summary>Gregorian and Hijri (Umm al-Qura) date text for the server side (exports, e-mails). The web app uses Intl.</summary>
public static class DateDisplay
{
    private static readonly UmAlQuraCalendar Hijri = new();
    private static readonly string[] HijriEn = ["Muharram", "Safar", "Rabi I", "Rabi II", "Jumada I", "Jumada II", "Rajab", "Sha'ban", "Ramadan", "Shawwal", "Dhu al-Qadah", "Dhu al-Hijjah"];
    private static readonly string[] HijriAr = ["محرم", "صفر", "ربيع الأول", "ربيع الآخر", "جمادى الأولى", "جمادى الآخرة", "رجب", "شعبان", "رمضان", "شوال", "ذو القعدة", "ذو الحجة"];
    private static readonly string[] MonthsAr = ["يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"];
    private static readonly string[] DaysAr = ["الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];

    public static (int Year, int Month, int Day) ToHijri(DateOnly d)
    {
        var dt = d.ToDateTime(TimeOnly.MinValue);
        return (Hijri.GetYear(dt), Hijri.GetMonth(dt), Hijri.GetDayOfMonth(dt));
    }

    public static string Format(DateOnly d, string language, string display)
    {
        var ar = language == "ar";
        var greg = ar
            ? $"{DaysAr[(int)d.DayOfWeek]} {d.Day} {MonthsAr[d.Month - 1]} {d.Year}"
            : d.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);
        var (hy, hm, hd) = ToHijri(d);
        var hijri = ar ? $"{hd} {HijriAr[hm - 1]} {hy}هـ" : $"{hd} {HijriEn[hm - 1]} {hy}";
        return display switch { "gregorian" => greg, "hijri" => hijri, _ => $"{greg} · {hijri}" };
    }
}

/// <summary>WCAG contrast for the branding colour (ADM-06).</summary>
public static class Contrast
{
    public const string White = "#FFFFFF";
    public const string DarkSurface = "#001E2B";
    public const double TextAa = 4.5;

    /// <summary>Curated, contrast-safe swatches offered in the branding screen.</summary>
    public static readonly string[] Palette = ["#00684A", "#0F766E", "#0369A1", "#1E3A8A", "#7C3AED", "#BE185D", "#9F1239", "#B45309"];

    public static bool IsHex(string? c) => c is { Length: 7 } && c[0] == '#' && c[1..].All(Uri.IsHexDigit);

    public static double Luminance(string hex)
    {
        static double Channel(int v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        var r = Convert.ToInt32(hex[1..3], 16);
        var g = Convert.ToInt32(hex[3..5], 16);
        var b = Convert.ToInt32(hex[5..7], 16);
        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    public static double Ratio(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// No single mid-tone reaches 4.5:1 against both white and the dark surface, so the colour must pass on white and the dark
    /// theme uses a tint of it, lightened until it passes on #001E2B (decision D-M02-2).
    /// </summary>
    public static string DarkVariant(string hex)
    {
        var (r, g, b) = (Convert.ToInt32(hex[1..3], 16), Convert.ToInt32(hex[3..5], 16), Convert.ToInt32(hex[5..7], 16));
        for (var t = 0.0; t <= 1.0; t += 0.05)
        {
            var mixed = $"#{Mix(r, t):X2}{Mix(g, t):X2}{Mix(b, t):X2}";
            if (Ratio(mixed, DarkSurface) >= TextAa) return mixed;
        }
        return White;
        static int Mix(int c, double t) => (int)Math.Round(c + (255 - c) * t);
    }
}

public sealed record DiffLine(char Op, string Text);

/// <summary>Configuration snapshots as YAML-style lines and a line diff between two versions (ADM-10).</summary>
public static class YamlDiff
{
    /// <summary>Keys are sorted everywhere: jsonb stores them in its own order, so source order can't be kept.</summary>
    public static IReadOnlyList<string> ToLines(string? json)
    {
        var lines = new List<string>();
        if (json is null) { lines.Add("deleted: true"); return lines; }
        Write(JsonNode.Parse(json), 0, lines, null);
        return lines;
    }

    private static void Write(JsonNode? node, int indent, List<string> lines, string? key)
    {
        var pad = new string(' ', indent);
        switch (node)
        {
            case JsonObject o:
                if (key is not null) { lines.Add($"{pad}{key}:"); indent += 2; pad = new string(' ', indent); }
                if (o.Count == 0 && key is not null) { lines[^1] += " {}"; return; }
                foreach (var (k, v) in o.OrderBy(p => p.Key, StringComparer.Ordinal)) Write(v, indent, lines, k);
                break;
            case JsonArray a:
                if (a.Count == 0) { lines.Add($"{pad}{key}: []"); return; }
                lines.Add($"{pad}{key}:");
                foreach (var item in a)
                    lines.Add(item is JsonObject io && io.All(p => p.Value is not (JsonObject or JsonArray))
                        ? $"{pad}  - {{{string.Join(", ", io.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {Scalar(p.Value)}"))}}}"
                        : item is JsonObject or JsonArray ? $"{pad}  - {item.ToJsonString()}" : $"{pad}  - {Scalar(item)}");
                break;
            default:
                lines.Add($"{pad}{key}: {Scalar(node)}");
                break;
        }
    }

    private static string Scalar(JsonNode? v) => v switch
    {
        null => "null",
        JsonValue jv when jv.GetValueKind() == JsonValueKind.String => Quote(jv.GetValue<string>()),
        _ => v.ToJsonString(),
    };

    private static string Quote(string s) =>
        s.Length == 0 || s.Contains(": ", StringComparison.Ordinal) || s.Contains('#') || s != s.Trim() || s is "true" or "false" or "null"
        || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? JsonSerializer.Serialize(s) : s;

    /// <summary>Longest-common-subsequence line diff: ' ' context, '-' removed, '+' added.</summary>
    public static IReadOnlyList<DiffLine> Diff(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var n = before.Count;
        var m = after.Count;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = before[i] == after[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var result = new List<DiffLine>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (before[x] == after[y]) { result.Add(new(' ', before[x])); x++; y++; }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) result.Add(new('-', before[x++]));
            else result.Add(new('+', after[y++]));
        }
        while (x < n) result.Add(new('-', before[x++]));
        while (y < m) result.Add(new('+', after[y++]));
        return result;
    }
}

public sealed record StepInput(int OffsetDays, string? Anchor, string? Action, string? Target);

/// <summary>Validation of reminder and escalation rule sets (ADM-07).</summary>
public static class ReminderRules
{
    public static readonly string[] Actions = ["remind", "escalate", "flag"];
    public static readonly string[] Targets = ["assignee", "owner", "line_manager", "department_head", "assignee_manager", "requester", "register_flag"];

    public static Dictionary<string, string[]> Validate(IReadOnlyList<StepInput> steps, int? repeatEveryDays, int? defaultDueDays, int? maxMonths)
    {
        var errors = new Dictionary<string, string[]>();
        if (steps.Count > 12) errors["steps"] = ["too_many_steps"];
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            var e = new List<string>();
            if ((s.Anchor ?? "due") != "due") e.Add("unknown_anchor");
            if (s.Action is null || !Actions.Contains(s.Action)) e.Add("unknown_action");
            if (s.Target is null || !Targets.Contains(s.Target)) e.Add("unknown_target");
            if (s.OffsetDays is < -365 or > 365) e.Add("offset_out_of_range");
            if (s.Action == "escalate" && s.OffsetDays <= 0 || s.Action == "flag" && s.OffsetDays < 0) e.Add("escalation_before_due");
            if (steps.Take(i).Any(p => p.OffsetDays == s.OffsetDays && p.Action == s.Action && p.Target == s.Target)) e.Add("duplicate_step");
            if (e.Count > 0) errors[$"steps[{i}]"] = [.. e];
        }
        if (repeatEveryDays is < 1 or > 60) errors["repeatEveryDays"] = ["1–60"];
        if (defaultDueDays is < 1 or > 365) errors["defaultDueDays"] = ["1–365"];
        if (maxMonths is < 1 or > 60) errors["maxMonths"] = ["1–60"];
        return errors;
    }
}

public sealed record FieldRule(string Key, string LabelEn, string LabelAr, string Type, bool Required, IReadOnlyList<string> OptionValues);
public sealed record FieldError(string Key, string Code, string MessageEn, string MessageAr);

/// <summary>Validation of a document's custom metadata values (ADM-04). Existence of users and org units is checked by the caller.</summary>
public static partial class MetadataRules
{
    public const int MaxText = 2000;
    [GeneratedRegex("^[A-Z0-9]{2,10}$")] private static partial Regex UnitCode();

    public static IReadOnlyList<FieldError> Validate(IReadOnlyList<FieldRule> fields, JsonObject values)
    {
        var errors = new List<FieldError>();
        var known = fields.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in values.Select(v => v.Key).Where(k => !known.Contains(k)))
            errors.Add(new(key, "unknown_field", "This field doesn't apply to this document type.", "هذا الحقل لا ينطبق على نوع الوثيقة هذا."));
        foreach (var f in fields)
        {
            var v = values[f.Key];
            if (IsEmpty(v))
            {
                if (f.Required) errors.Add(new(f.Key, "required", $"{f.LabelEn} is required.", $"{f.LabelAr} مطلوب."));
                continue;
            }
            var ok = f.Type switch
            {
                "text" => v is JsonValue t && t.TryGetValue<string>(out var s) && s.Length <= MaxText,
                "number" => v is JsonValue n && (n.TryGetValue<double>(out _) || n.TryGetValue<string>(out var ns) && double.TryParse(ns, NumberStyles.Float, CultureInfo.InvariantCulture, out _)),
                "date" => v is JsonValue d && d.TryGetValue<string>(out var ds) && DateOnly.TryParseExact(ds, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                "single_select" => v is JsonValue o && o.TryGetValue<string>(out var os) && f.OptionValues.Contains(os),
                "multi_select" => v is JsonArray arr && arr.All(x => x is JsonValue xv && xv.TryGetValue<string>(out var xs) && f.OptionValues.Contains(xs)),
                "user" => v is JsonValue u && u.TryGetValue<string>(out var us) && Guid.TryParse(us, out _),
                "org_unit" => v is JsonValue ou && ou.TryGetValue<string>(out var oc) && UnitCode().IsMatch(oc),
                _ => false,
            };
            if (!ok) errors.Add(Invalid(f));
        }
        return errors;
    }

    public static FieldError Invalid(FieldRule f) => f.Type switch
    {
        "number" => new(f.Key, "invalid_number", $"{f.LabelEn} must be a number.", $"{f.LabelAr} يجب أن يكون رقمًا."),
        "date" => new(f.Key, "invalid_date", $"{f.LabelEn} must be a date (YYYY-MM-DD).", $"{f.LabelAr} يجب أن يكون تاريخًا (YYYY-MM-DD)."),
        "single_select" or "multi_select" => new(f.Key, "invalid_option", $"{f.LabelEn} has a value that isn't one of its options.", $"{f.LabelAr} يحتوي قيمة ليست من خياراته."),
        "user" => new(f.Key, "invalid_user", $"{f.LabelEn} must be a person in this organization.", $"{f.LabelAr} يجب أن يكون شخصًا في هذه الجهة."),
        "org_unit" => new(f.Key, "invalid_org_unit", $"{f.LabelEn} must be a department of this organization.", $"{f.LabelAr} يجب أن يكون إدارة في هذه الجهة."),
        _ => new(f.Key, "invalid_text", $"{f.LabelEn} must be text of at most {MaxText} characters.", $"{f.LabelAr} يجب أن يكون نصًا لا يتجاوز {MaxText} حرف."),
    };

    private static bool IsEmpty(JsonNode? v) =>
        v is null || v is JsonValue s && s.TryGetValue<string>(out var str) && string.IsNullOrWhiteSpace(str) || v is JsonArray { Count: 0 };
}

/// <summary>Org tree checks (ADM-01).</summary>
public static class OrgTree
{
    /// <summary>True when making <paramref name="parent"/> the parent of <paramref name="unit"/> would create a cycle.</summary>
    public static bool WouldCycle(Guid unit, Guid? parent, IReadOnlyDictionary<Guid, Guid?> parentOf)
    {
        var seen = new HashSet<Guid>();
        for (var p = parent; p is { } id; p = parentOf.GetValueOrDefault(id))
        {
            if (id == unit || !seen.Add(id)) return true;
        }
        return false;
    }

    /// <summary>Depth of the deepest unit (a root unit has depth 1).</summary>
    public static int Depth(IReadOnlyDictionary<string, string?> parentByCode)
    {
        var max = 0;
        foreach (var code in parentByCode.Keys)
        {
            var depth = 0;
            var seen = new HashSet<string>();
            for (string? c = code; c is not null && seen.Add(c) && parentByCode.ContainsKey(c); c = parentByCode[c]) depth++;
            max = Math.Max(max, depth);
        }
        return max;
    }

    /// <summary>Lowercase-kebab tag value: "MFA" → "mfa", "Remote Work" → "remote-work".</summary>
    public static string TagValue(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim().ToLowerInvariant())
            sb.Append(char.IsAsciiLetterOrDigit(ch) ? ch : '-');
        return string.Join('-', sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
    }
}
