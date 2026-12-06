using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Epms.Modules.Authoring.Domain;

/// <summary>One row of the clause projection: a section heading ("3") or a clause ("3.4") of a content variant.</summary>
public sealed record ClauseRow(string StableKey, string SectionKey, string Number, bool IsHeading, string TextPlain, string Html, int Order,
    bool AiSuggested, IReadOnlyList<string> ThreadIds);

/// <summary>A section of a document (template or draft), as the guard and the outline see it.</summary>
public sealed record SectionInfo(string Key, string StableKey, bool Mandatory, string Title);

/// <summary>
/// The editor content model (M04 §5.3) over ProseMirror JSON: doc → section+; a section starts with its level-1 heading, followed by
/// clauses and other blocks. Numbering and the projection are the C# twin of packages/editor/src/numbering.ts; both are checked
/// against the shared vectors in packages/editor/test-vectors/numbering.json.
/// </summary>
public static class ContentModel
{
    public const string Doc = "doc", Section = "section", Heading = "heading", Clause = "clause", Text = "text";

    public static IEnumerable<JsonObject> Children(JsonNode? node) =>
        (node?["content"] as JsonArray ?? []).OfType<JsonObject>();

    public static string TypeOf(JsonObject n) => (string?)n["type"] ?? "";
    public static string? Attr(JsonObject n, string name) => n["attrs"]?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static int? Level(JsonObject n) => n["attrs"]?["level"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
    public static bool BoolAttr(JsonObject n, string name) => n["attrs"]?[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static IEnumerable<JsonObject> Sections(JsonObject doc) => Children(doc).Where(n => TypeOf(n) == Section);

    /// <summary>Section n = its index among sections (1-based); clause n.m = index among the clauses directly in that section.</summary>
    public static IReadOnlyList<ClauseRow> Project(JsonObject doc)
    {
        var rows = new List<ClauseRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = 0;
        var n = 0;
        foreach (var section in Sections(doc))
        {
            n++;
            var sectionKey = Attr(section, "key") ?? "";
            var sectionStable = Attr(section, "stableKey") ?? $"s{n}";
            var title = Children(section).FirstOrDefault(c => TypeOf(c) == Heading);
            if (seen.Add(sectionStable))
                rows.Add(new ClauseRow(sectionStable, sectionKey, n.ToString(), true, PlainText(title).Trim(), Html.Inline(title), order++, false, Threads(title)));
            var m = 0;
            foreach (var clause in Children(section).Where(c => TypeOf(c) == Clause))
            {
                m++;
                var key = Attr(clause, "stableKey");
                // Duplicate or missing keys never reach the projection (the editor regenerates them; PUT saves reject them).
                if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
                rows.Add(new ClauseRow(key, sectionKey, $"{n}.{m}", false, PlainText(clause).Trim(), Html.Inline(clause), order++,
                    BoolAttr(clause, "aiSuggested"), Threads(clause)));
            }
        }
        return rows;
    }

    /// <summary>Stable keys used more than once (sections and clauses share one key space).</summary>
    public static IReadOnlyList<string> DuplicateKeys(JsonObject doc)
    {
        var keys = new List<string>();
        foreach (var s in Sections(doc))
        {
            if (Attr(s, "stableKey") is { Length: > 0 } sk) keys.Add(sk);
            keys.AddRange(Children(s).Where(c => TypeOf(c) == Clause).Select(c => Attr(c, "stableKey")).OfType<string>().Where(k => k.Length > 0));
        }
        return keys.GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
    }

    public static IReadOnlyList<SectionInfo> SectionList(JsonObject doc) =>
        Sections(doc).Select(s => new SectionInfo(Attr(s, "key") ?? "", Attr(s, "stableKey") ?? "", BoolAttr(s, "mandatory"),
            PlainText(Children(s).FirstOrDefault(c => TypeOf(c) == Heading)).Trim())).ToList();

    /// <summary>Mandatory sections of <paramref name="before"/> missing from <paramref name="after"/> (AUT-03: they can't be deleted).</summary>
    public static IReadOnlyList<string> RemovedMandatorySections(JsonObject before, JsonObject after)
    {
        var now = SectionList(after).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        return SectionList(before).Where(s => s.Mandatory && !now.Contains(s.Key)).Select(s => s.Key).ToList();
    }

    public static bool HasUnresolvedAiSuggestions(JsonObject doc) =>
        Sections(doc).SelectMany(Children).Any(c => TypeOf(c) == Clause && BoolAttr(c, "aiSuggested"));

    public static string PlainText(JsonNode? node)
    {
        if (node is not JsonObject o) return "";
        if (TypeOf(o) == Text) return (string?)o["text"] ?? "";
        if (TypeOf(o) == "hardBreak") return " ";
        var sb = new StringBuilder();
        foreach (var c in Children(o))
        {
            var t = PlainText(c);
            if (sb.Length > 0 && IsBlock(c) && t.Length > 0) sb.Append(' ');
            sb.Append(t);
        }
        return sb.ToString();
    }

    private static bool IsBlock(JsonObject n) => TypeOf(n) is not (Text or "hardBreak" or "footnote");

    public static int WordCount(JsonObject doc) =>
        PlainText(doc).Split((char[])[' ', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries).Length;

    public static int ClauseCount(JsonObject doc) => Project(doc).Count(r => !r.IsHeading);

    /// <summary>Thread ids of the comment marks inside a node.</summary>
    public static IReadOnlyList<string> Threads(JsonNode? node)
    {
        var ids = new List<string>();
        void Walk(JsonNode? n)
        {
            if (n is not JsonObject o) return;
            foreach (var m in (o["marks"] as JsonArray ?? []).OfType<JsonObject>())
                if ((string?)m["type"] == "comment" && m["attrs"]?["threadId"] is JsonValue v && v.TryGetValue<string>(out var id) && !ids.Contains(id)) ids.Add(id);
            foreach (var c in Children(o)) Walk(c);
        }
        Walk(node);
        return ids;
    }

    /// <summary>Every stable key gets a fresh value (clones are new documents, AUT-09) and comment marks are dropped.</summary>
    public static JsonObject WithNewKeys(JsonObject doc, Func<string> newKey)
    {
        var copy = (JsonObject)doc.DeepClone();
        void Walk(JsonObject o)
        {
            if (TypeOf(o) is Section or Clause && o["attrs"] is JsonObject a && a.ContainsKey("stableKey")) a["stableKey"] = newKey();
            if (o["marks"] is JsonArray marks)
            {
                foreach (var m in marks.OfType<JsonObject>().Where(m => (string?)m["type"] == "comment").ToList()) marks.Remove(m);
                if (marks.Count == 0) o.Remove("marks");
            }
            foreach (var c in Children(o)) Walk(c);
        }
        Walk(copy);
        return copy;
    }

    /// <summary>Removes comment marks (comments never appear in exports or published content).</summary>
    public static JsonObject WithoutComments(JsonObject doc)
    {
        var copy = (JsonObject)doc.DeepClone();
        void Walk(JsonObject o)
        {
            if (o["marks"] is JsonArray marks)
            {
                foreach (var m in marks.OfType<JsonObject>().Where(m => (string?)m["type"] == "comment").ToList()) marks.Remove(m);
                if (marks.Count == 0) o.Remove("marks");
            }
            foreach (var c in Children(o)) Walk(c);
        }
        Walk(copy);
        return copy;
    }
}

/// <summary>Stable clause keys (AUT-04): 10 characters from the nanoid alphabet, assigned once and never changed.</summary>
public static class StableKeys
{
    private const string Alphabet = "useandom-26T198340PX75pxJACKVERYMINDBUSHWOLF_GQZbfghjklqvwyzrict";
    public static string New() => new(System.Security.Cryptography.RandomNumberGenerator.GetItems<char>(Alphabet, 10));
}

/// <summary>First-strong-character direction (AUT-01: per-block dir auto-detection). Same rule as packages/editor/src/dir.ts.</summary>
public static class TextDirection
{
    public static string Detect(string? text)
    {
        foreach (var ch in text ?? "")
        {
            if (IsRtl(ch)) return "rtl";
            if (char.IsLetter(ch)) return "ltr";
        }
        return "ltr";
    }

    public static bool IsRtl(char c) => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿';
}

/// <summary>Mentions in comment bodies are written as @{userId} tokens.</summary>
public static class Mentions
{
    private static readonly System.Text.RegularExpressions.Regex Token =
        new(@"@\{([0-9a-fA-F-]{36})\}", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static IReadOnlyList<Guid> Parse(string? body) =>
        Token.Matches(body ?? "").Select(m => Guid.TryParse(m.Groups[1].Value, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
}

/// <summary>ProseMirror JSON → HTML for the projection, the published reader and exports. Comment marks are never rendered.</summary>
public static class Html
{
    public sealed record Options(string Lang = "en", Func<string, string?>? ImageSource = null, bool NumberClauses = true);

    public static string Inline(JsonNode? node)
    {
        var sb = new StringBuilder();
        foreach (var c in ContentModel.Children(node)) RenderInline(c, sb, null);
        return sb.ToString();
    }

    private static void RenderInline(JsonObject n, StringBuilder sb, List<string>? footnotes)
    {
        switch (ContentModel.TypeOf(n))
        {
            case "text":
                var text = WebUtility.HtmlEncode((string?)n["text"] ?? "");
                foreach (var m in (n["marks"] as JsonArray ?? []).OfType<JsonObject>()) text = Wrap(m, text);
                sb.Append(text);
                break;
            case "hardBreak": sb.Append("<br>"); break;
            case "footnote":
                var note = ContentModel.Attr(n, "text") ?? "";
                if (footnotes is null) { sb.Append("<sup class=\"fn\">*</sup>"); break; }
                footnotes.Add(note);
                sb.Append($"<sup class=\"fn\"><a href=\"#fn{footnotes.Count}\">{footnotes.Count}</a></sup>");
                break;
        }
    }

    private static string Wrap(JsonObject mark, string inner) => (string?)mark["type"] switch
    {
        "bold" => $"<strong>{inner}</strong>",
        "italic" => $"<em>{inner}</em>",
        "underline" => $"<u>{inner}</u>",
        "superscript" => $"<sup>{inner}</sup>",
        "code" => $"<code>{inner}</code>",
        "link" when SafeHref((string?)mark["attrs"]?["href"]) is { } href => $"<a href=\"{WebUtility.HtmlEncode(href)}\">{inner}</a>",
        _ => inner, // comment, suggestion and unknown marks render as plain text
    };

    public static string? SafeHref(string? href) =>
        href is not null && (href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || href.StartsWith('#')) ? href : null;

    /// <summary>The whole document as HTML: numbered sections and clauses, blocks, and the footnotes at the end.</summary>
    public static string Document(JsonObject doc, Options o)
    {
        var sb = new StringBuilder();
        var footnotes = new List<string>();
        var n = 0;
        foreach (var section in ContentModel.Sections(doc))
        {
            n++;
            var m = 0;
            sb.Append($"<section data-key=\"{Enc(ContentModel.Attr(section, "key"))}\">");
            foreach (var child in ContentModel.Children(section))
            {
                switch (ContentModel.TypeOf(child))
                {
                    case ContentModel.Heading when ContentModel.Level(child) is null or 1:
                        sb.Append($"<h2 dir=\"auto\"><span class=\"num\">{n}.</span> ");
                        foreach (var c in ContentModel.Children(child)) RenderInline(c, sb, footnotes);
                        sb.Append("</h2>");
                        break;
                    case ContentModel.Clause:
                        m++;
                        sb.Append($"<p class=\"clause\" dir=\"{Dir(child)}\">");
                        if (o.NumberClauses) sb.Append($"<span class=\"num\">{n}.{m}</span> ");
                        foreach (var c in ContentModel.Children(child)) RenderInline(c, sb, footnotes);
                        sb.Append("</p>");
                        break;
                    default:
                        Block(child, sb, footnotes, o);
                        break;
                }
            }
            sb.Append("</section>");
        }
        if (footnotes.Count > 0)
        {
            sb.Append("<ol class=\"footnotes\">");
            for (var i = 0; i < footnotes.Count; i++) sb.Append($"<li id=\"fn{i + 1}\" dir=\"auto\">{Enc(footnotes[i])}</li>");
            sb.Append("</ol>");
        }
        return sb.ToString();
    }

    private static string Dir(JsonObject n) => ContentModel.Attr(n, "dir") is "ltr" or "rtl" ? ContentModel.Attr(n, "dir")! : "auto";

    private static void Block(JsonObject n, StringBuilder sb, List<string> footnotes, Options o)
    {
        void Kids(JsonObject x) { foreach (var c in ContentModel.Children(x)) Block(c, sb, footnotes, o); }
        void Inl(JsonObject x) { foreach (var c in ContentModel.Children(x)) RenderInline(c, sb, footnotes); }
        switch (ContentModel.TypeOf(n))
        {
            case "heading":
                var level = Math.Clamp((int?)n["attrs"]?["level"] ?? 2, 2, 3) + 1;
                sb.Append($"<h{level} dir=\"auto\">"); Inl(n); sb.Append($"</h{level}>"); break;
            case "paragraph": sb.Append($"<p dir=\"{Dir(n)}\">"); Inl(n); sb.Append("</p>"); break;
            case "bulletList": sb.Append("<ul>"); Kids(n); sb.Append("</ul>"); break;
            case "orderedList": sb.Append("<ol>"); Kids(n); sb.Append("</ol>"); break;
            case "listItem": sb.Append("<li>"); Kids(n); sb.Append("</li>"); break;
            case "blockquote": sb.Append("<blockquote>"); Kids(n); sb.Append("</blockquote>"); break;
            case "callout":
                var kind = ContentModel.Attr(n, "kind") is "note" or "warning" ? ContentModel.Attr(n, "kind") : "info";
                sb.Append($"<div class=\"callout callout-{kind}\">"); Kids(n); sb.Append("</div>"); break;
            case "table": sb.Append("<table>"); Kids(n); sb.Append("</table>"); break;
            case "tableRow": sb.Append("<tr>"); Kids(n); sb.Append("</tr>"); break;
            case "tableHeader": sb.Append("<th>"); Kids(n); sb.Append("</th>"); break;
            case "tableCell": sb.Append("<td>"); Kids(n); sb.Append("</td>"); break;
            case "image":
                var src = ContentModel.Attr(n, "fileId") is { } fid ? o.ImageSource?.Invoke(fid) : null;
                // The description in the export's language, else the other one (older images may only have one).
                var alt = new[] { ContentModel.Attr(n, o.Lang == "ar" ? "altAr" : "altEn"), ContentModel.Attr(n, o.Lang == "ar" ? "altEn" : "altAr"), ContentModel.Attr(n, "alt") }
                    .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? "";
                if (src is not null) sb.Append($"<figure><img src=\"{Enc(src)}\" alt=\"{Enc(alt)}\"></figure>");
                break;
            case "horizontalRule": sb.Append("<hr>"); break;
        }
    }

    private static string Enc(string? s) => WebUtility.HtmlEncode(s ?? "");
}
