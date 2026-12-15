using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;

namespace Epms.Modules.Loc.Application;

/// <summary>
/// Inline rich text of a translated clause (G-M06-2): text with bold, italic, underline, superscript and link marks, line breaks and
/// footnotes, the same inline model the policy editor uses. Anything else is refused; unsafe links lose their link mark.
/// </summary>
internal static class InlineContent
{
    private static readonly HashSet<string> SimpleMarks = new(StringComparer.Ordinal) { "bold", "italic", "underline", "superscript" };
    public const int MaxNodes = 2_000;

    public static JsonArray Sanitize(JsonArray input)
    {
        if (input.Count > MaxNodes) throw Invalid("too_large");
        var output = new JsonArray();
        foreach (var node in input)
        {
            if (node is not JsonObject o) throw Invalid("invalid");
            switch ((string?)o["type"])
            {
                case "text":
                    var text = (string?)o["text"];
                    if (string.IsNullOrEmpty(text)) continue;
                    var t = new JsonObject { ["type"] = "text", ["text"] = text };
                    var marks = new JsonArray();
                    foreach (var m in (o["marks"] as JsonArray ?? []).OfType<JsonObject>())
                    {
                        var type = (string?)m["type"];
                        if (type is not null && SimpleMarks.Contains(type)) marks.Add(new JsonObject { ["type"] = type });
                        else if (type == "link" && SafeHref((string?)m["attrs"]?["href"]) is { } href)
                            marks.Add(new JsonObject { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = href } });
                        // comment, suggestion and unknown marks are dropped
                    }
                    if (marks.Count > 0) t["marks"] = marks;
                    output.Add(t);
                    break;
                case "hardBreak":
                    output.Add(new JsonObject { ["type"] = "hardBreak" });
                    break;
                case "footnote":
                    var note = ((string?)o["attrs"]?["text"])?.Trim();
                    if (string.IsNullOrEmpty(note)) continue;
                    output.Add(new JsonObject { ["type"] = "footnote", ["attrs"] = new JsonObject { ["text"] = note } });
                    break;
                default:
                    throw Invalid("invalid");
            }
        }
        // Only whitespace (and breaks) left: the clause is untranslated.
        return output.OfType<JsonObject>().Any(n => (string?)n["type"] == "footnote" || !string.IsNullOrWhiteSpace((string?)n["text"])) ? output : [];
    }

    /// <summary>The visible text (footnote texts included) for the length limit.</summary>
    public static string Plain(JsonArray content)
    {
        var sb = new StringBuilder();
        foreach (var n in content.OfType<JsonObject>())
            sb.Append((string?)n["type"] switch { "text" => (string?)n["text"], "footnote" => (string?)n["attrs"]?["text"], _ => " " });
        return sb.ToString();
    }

    /// <summary>The inline content of each heading and clause by stable key.</summary>
    public static Dictionary<string, JsonArray> ByKey(JsonObject? doc)
    {
        var map = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        if (doc?["content"] is not JsonArray sections) return map;
        foreach (var s in sections.OfType<JsonObject>().Where(s => (string?)s["type"] == "section"))
        {
            var children = (s["content"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if ((string?)s["attrs"]?["stableKey"] is { } sk && children.FirstOrDefault(c => (string?)c["type"] == "heading") is { } h)
                map[sk] = (JsonArray)(h["content"]?.DeepClone() ?? new JsonArray());
            foreach (var c in children.Where(c => (string?)c["type"] == "clause"))
                if ((string?)c["attrs"]?["stableKey"] is { } k) map[k] = (JsonArray)(c["content"]?.DeepClone() ?? new JsonArray());
        }
        return map;
    }

    private static string? SafeHref(string? href) =>
        href is not null && Uri.TryCreate(href.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" ? href.Trim() : null;

    private static ValidationFailedException Invalid(string code) => new(new Dictionary<string, string[]> { ["content"] = [code] });
}
