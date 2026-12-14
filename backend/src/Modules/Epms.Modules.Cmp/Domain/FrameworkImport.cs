using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Epms.Modules.Cmp.Domain;

/// <summary>The EPMS fields a framework file maps to (CMP-02). Headers are matched in English and Arabic.</summary>
public static class ImportFields
{
    public const string Code = "code";
    public const string Domain = "domain";
    public const string DomainAr = "domain_ar";
    public const string TitleEn = "title_en";
    public const string TitleAr = "title_ar";
    public const string TextEn = "text_en";
    public const string TextAr = "text_ar";

    public static readonly string[] All = [Code, Domain, DomainAr, TitleEn, TitleAr, TextEn, TextAr];
    public static readonly string[] Required = [Code, Domain];

    /// <summary>Header aliases per field, compared after lower-casing and dropping spaces, dashes, underscores and brackets.</summary>
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        [Code] = ["code", "controlcode", "controlid", "control", "id", "ref", "reference", "رمز", "الرمز", "رمزالضابط", "المعرف"],
        [Domain] = ["domain", "domainen", "domainenglish", "group", "category", "section", "المجال", "مجال"],
        [DomainAr] = ["domainar", "domainarabic", "المجالعربي", "المجالبالعربي"],
        [TitleEn] = ["title", "titleen", "titleenglish", "name", "controltitle", "controlname", "العنوانانجليزي", "العنوانالإنجليزي", "العنوانإنجليزي"],
        [TitleAr] = ["titlear", "titlearabic", "namear", "arabictitle", "العنوان", "العنوانعربي", "العنوانالعربي"],
        [TextEn] = ["requirement", "requirementtext", "text", "texten", "description", "statement", "requirementen", "requirementtexten", "requirementtextenglish", "نصالمتطلبانجليزي", "نصالمتطلبإنجليزي"],
        [TextAr] = ["requirementar", "requirementtextar", "textar", "requirementarabic", "requirementtextarabic", "descriptionar", "نصالمتطلب", "المتطلب", "نصالمتطلبعربي"],
    };

    private static string Norm(string h) => Regex.Replace(h.Trim().ToLowerInvariant(), @"[\s\-_()\[\]\.:]", "");

    /// <summary>Field → header suggestions; each header is used at most once, exact alias matches first.</summary>
    public static Dictionary<string, string?> Suggest(IReadOnlyList<string> headers)
    {
        var map = All.ToDictionary(f => f, _ => (string?)null);
        var used = new HashSet<string>();
        foreach (var f in All)
        {
            var hit = headers.FirstOrDefault(h => !used.Contains(h) && Aliases[f].Contains(Norm(h)));
            if (hit is null) continue;
            map[f] = hit;
            used.Add(hit);
        }
        return map;
    }
}

public sealed record ParsedControl(int RowNo, string? Code, string? Domain, string? DomainAr, string? TitleEn, string? TitleAr, string? TextEn, string? TextAr);

public sealed record ParsedFile(IReadOnlyList<string> Headers, IReadOnlyList<string?[]> Rows);

public sealed record OscalCatalog(string? Title, string? Version, IReadOnlyList<ParsedControl> Controls);

public sealed record ImportIssue(int RowNo, string? Field, string Code, bool Blocking);

public sealed record PreviewRow(int RowNo, string? Code, string? Domain, string? TitleEn, string? TitleAr, string Status);

public sealed record ValidationReport(int Total, int Valid, int Duplicates, int MissingArabic, int Errors, int Domains, IReadOnlyList<ImportIssue> Issues,
    IReadOnlyList<PreviewRow> Preview)
{
    public bool CanSave => Errors == 0 && Total > 0;
}

public static partial class ImportRules
{
    public const int PreviewRows = 50;
    public const int MaxTitle = 500;
    public const int MaxText = 8000;

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N}._\-/() ]{0,39}$")]
    private static partial Regex CodePattern();

    public static bool ValidCode(string code) => CodePattern().IsMatch(code) && !code.EndsWith(' ');

    /// <summary>Splits a tabular file into its header row and data rows (blank header cells become "Column n").</summary>
    public static ParsedFile Split(List<string?[]> rows)
    {
        if (rows.Count == 0) return new ParsedFile([], []);
        var header = rows[0].Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"Column {i + 1}" : h.Trim()).ToList();
        return new ParsedFile(header, rows.Skip(1).ToList());
    }

    public static IReadOnlyList<ParsedControl> Apply(ParsedFile file, IReadOnlyDictionary<string, string?> columnMap)
    {
        var index = columnMap.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => file.Headers.ToList().IndexOf(kv.Value!));
        string? Get(string?[] row, string field) =>
            index.TryGetValue(field, out var i) && i >= 0 && i < row.Length && !string.IsNullOrWhiteSpace(row[i]) ? row[i]!.Trim() : null;
        return file.Rows.Select((r, n) => new ParsedControl(n + 2, Get(r, ImportFields.Code), Get(r, ImportFields.Domain), Get(r, ImportFields.DomainAr),
            Get(r, ImportFields.TitleEn), Get(r, ImportFields.TitleAr), Get(r, ImportFields.TextEn), Get(r, ImportFields.TextAr))).ToList();
    }

    /// <summary>
    /// Validates parsed rows (CMP-02). Blocking: a missing or malformed code, a code repeated in the file, no domain, no title, too long.
    /// Codes that already exist in the target framework are "duplicates (will update)"; a missing Arabic title is an allowed warning.
    /// </summary>
    public static ValidationReport Validate(IReadOnlyList<ParsedControl> rows, IReadOnlySet<string> existingCodes)
    {
        var issues = new List<ImportIssue>();
        var preview = new List<PreviewRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int valid = 0, dupes = 0, noAr = 0, errors = 0;
        foreach (var r in rows)
        {
            var rowIssues = new List<ImportIssue>();
            void Block(string? field, string code) => rowIssues.Add(new ImportIssue(r.RowNo, field, code, true));
            if (r.Code is null) Block(ImportFields.Code, "missing_code");
            else if (!ValidCode(r.Code)) Block(ImportFields.Code, "invalid_code");
            else if (!seen.Add(r.Code)) Block(ImportFields.Code, "duplicate_in_file");
            if (r.Domain is null && r.DomainAr is null) Block(ImportFields.Domain, "missing_domain");
            if (r.TitleEn is null && r.TitleAr is null) Block(ImportFields.TitleEn, "missing_title");
            if ((r.TitleEn?.Length ?? 0) > MaxTitle || (r.TitleAr?.Length ?? 0) > MaxTitle) Block(ImportFields.TitleEn, "too_long");
            if ((r.TextEn?.Length ?? 0) > MaxText || (r.TextAr?.Length ?? 0) > MaxText) Block(ImportFields.TextEn, "too_long");

            string status;
            if (rowIssues.Count > 0) { errors++; status = "error"; }
            else
            {
                var isDupe = existingCodes.Contains(r.Code!);
                var missingAr = r.TitleAr is null;
                if (isDupe) { dupes++; rowIssues.Add(new ImportIssue(r.RowNo, ImportFields.Code, "will_update", false)); }
                if (missingAr) { noAr++; rowIssues.Add(new ImportIssue(r.RowNo, ImportFields.TitleAr, "missing_arabic", false)); }
                if (!isDupe && !missingAr) valid++;
                status = isDupe ? "update" : missingAr ? "no_arabic" : "ok";
            }
            issues.AddRange(rowIssues);
            if (preview.Count < PreviewRows) preview.Add(new PreviewRow(r.RowNo, r.Code, r.Domain ?? r.DomainAr, r.TitleEn, r.TitleAr, status));
        }
        var domains = rows.Where(r => r.Domain is not null || r.DomainAr is not null)
            .Select(r => (r.Domain ?? r.DomainAr)!.ToLowerInvariant()).Distinct().Count();
        return new ValidationReport(rows.Count, valid, dupes, noAr, errors, domains, issues, preview);
    }

    /// <summary>Codes of the domain a row falls in: a stable slug of its English (or Arabic) name.</summary>
    public static string DomainCode(string name) => Regex.Replace(name.Trim().ToLowerInvariant(), @"\s+", "-");
}

/// <summary>NIST OSCAL catalog reader (JSON or XML): groups become domains, control ids (or their label prop) become codes, titles are English,
/// and the statement part's prose (nested parts included) is the requirement text. Control enhancements are imported as controls.</summary>
public static class OscalParser
{
    public static OscalCatalog Parse(byte[] content)
    {
        var text = System.Text.Encoding.UTF8.GetString(content).TrimStart('﻿').TrimStart();
        return text.StartsWith('<') ? ParseXml(text) : ParseJson(text);
    }

    private static OscalCatalog ParseJson(string text)
    {
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("catalog", out var cat)) throw new FormatException("not_oscal_catalog");
        var title = cat.TryGetProperty("metadata", out var md) && md.TryGetProperty("title", out var t) ? t.GetString() : null;
        var version = md.ValueKind == JsonValueKind.Object && md.TryGetProperty("version", out var v) ? v.GetString() : null;
        var rows = new List<ParsedControl>();
        if (cat.TryGetProperty("groups", out var groups))
            foreach (var g in groups.EnumerateArray()) Group(g, rows);
        if (cat.TryGetProperty("controls", out var loose))
            foreach (var c in loose.EnumerateArray()) Control(c, "General", rows);
        return new OscalCatalog(title, version, rows);

        static void Group(JsonElement g, List<ParsedControl> rows)
        {
            var name = Str(g, "title") ?? Str(g, "id") ?? "General";
            if (g.TryGetProperty("controls", out var cs)) foreach (var c in cs.EnumerateArray()) Control(c, name, rows);
            if (g.TryGetProperty("groups", out var gs)) foreach (var sub in gs.EnumerateArray()) Group(sub, rows);
        }

        static void Control(JsonElement c, string domain, List<ParsedControl> rows)
        {
            var label = c.TryGetProperty("props", out var props)
                ? props.EnumerateArray().Where(p => Str(p, "name") == "label").Select(p => Str(p, "value")).FirstOrDefault() : null;
            var statement = new List<string>();
            if (c.TryGetProperty("parts", out var parts))
                foreach (var p in parts.EnumerateArray().Where(p => Str(p, "name") == "statement")) Prose(p, statement);
            rows.Add(new ParsedControl(rows.Count + 1, label ?? Str(c, "id")?.ToUpperInvariant(), domain, null, Str(c, "title"), null,
                statement.Count == 0 ? null : string.Join(" ", statement), null));
            if (c.TryGetProperty("controls", out var enh)) foreach (var e in enh.EnumerateArray()) Control(e, domain, rows);
        }

        static void Prose(JsonElement part, List<string> into)
        {
            if (Str(part, "prose") is { Length: > 0 } p) into.Add(p.Trim());
            if (part.TryGetProperty("parts", out var subs)) foreach (var s in subs.EnumerateArray()) Prose(s, into);
        }

        static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
    }

    private static OscalCatalog ParseXml(string text)
    {
        var doc = XDocument.Parse(text);
        var root = doc.Root ?? throw new FormatException("not_oscal_catalog");
        if (root.Name.LocalName != "catalog") throw new FormatException("not_oscal_catalog");
        XElement? Child(XElement e, string n) => e.Elements().FirstOrDefault(x => x.Name.LocalName == n);
        IEnumerable<XElement> Children(XElement e, string n) => e.Elements().Where(x => x.Name.LocalName == n);
        var md = Child(root, "metadata");
        var rows = new List<ParsedControl>();
        foreach (var g in Children(root, "group")) Group(g);
        foreach (var c in Children(root, "control")) Control(c, "General");
        return new OscalCatalog(md is null ? null : Child(md, "title")?.Value.Trim(), md is null ? null : Child(md, "version")?.Value.Trim(), rows);

        void Group(XElement g)
        {
            var name = Child(g, "title")?.Value.Trim() ?? (string?)g.Attribute("id") ?? "General";
            foreach (var c in Children(g, "control")) Control(c, name);
            foreach (var sub in Children(g, "group")) Group(sub);
        }

        void Control(XElement c, string domain)
        {
            var label = Children(c, "prop").Where(p => (string?)p.Attribute("name") == "label").Select(p => (string?)p.Attribute("value")).FirstOrDefault();
            var statement = Children(c, "part").Where(p => (string?)p.Attribute("name") == "statement")
                .SelectMany(p => p.Descendants().Where(d => d.Name.LocalName == "p")).Select(p => p.Value.Trim()).Where(s => s.Length > 0).ToList();
            rows.Add(new ParsedControl(rows.Count + 1, label ?? ((string?)c.Attribute("id"))?.ToUpperInvariant(), domain, null, Child(c, "title")?.Value.Trim(),
                null, statement.Count == 0 ? null : string.Join(" ", statement), null));
            foreach (var e in Children(c, "control")) Control(e, domain);
        }
    }
}

public sealed record ControlSnapshot(string Code, string DomainKey, string? TitleEn, string? TitleAr, string? TextEn, string? TextAr);
public sealed record ControlChange(string Change, string Code, ControlSnapshot? Before, ControlSnapshot? After, IReadOnlyDictionary<string, object?[]> Diff);

/// <summary>The CMP-07 change log between two versions of a framework, matched by code: a code only in the new version is added, only in
/// the old one removed, and in both with a different title, text or domain changed.</summary>
public static class ChangeLog
{
    public static IReadOnlyList<ControlChange> Diff(IReadOnlyCollection<ControlSnapshot> before, IReadOnlyCollection<ControlSnapshot> after)
    {
        var old = before.ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);
        var neu = after.ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);
        var list = new List<ControlChange>();
        foreach (var a in after)
        {
            if (!old.TryGetValue(a.Code, out var b)) { list.Add(new ControlChange("added", a.Code, null, a, new Dictionary<string, object?[]>())); continue; }
            var diff = new Dictionary<string, object?[]>();
            void Cmp(string field, string? x, string? y) { if (!string.Equals(Norm(x), Norm(y), StringComparison.Ordinal)) diff[field] = [x, y]; }
            Cmp("domain", b.DomainKey, a.DomainKey);
            Cmp("titleEn", b.TitleEn, a.TitleEn);
            Cmp("titleAr", b.TitleAr, a.TitleAr);
            Cmp("textEn", b.TextEn, a.TextEn);
            Cmp("textAr", b.TextAr, a.TextAr);
            if (diff.Count > 0) list.Add(new ControlChange("changed", a.Code, b, a, diff));
        }
        foreach (var b in before.Where(b => !neu.ContainsKey(b.Code)))
            list.Add(new ControlChange("removed", b.Code, b, null, new Dictionary<string, object?[]>()));
        return list;
    }

    private static string? Norm(string? s) => string.IsNullOrWhiteSpace(s) ? null : Regex.Replace(s.Trim(), @"\s+", " ");
}
