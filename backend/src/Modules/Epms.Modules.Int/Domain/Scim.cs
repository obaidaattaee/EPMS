using System.Globalization;
using System.Text.Json.Nodes;

namespace Epms.Modules.Int.Domain;

/// <summary>SCIM 2.0 constants (RFC 7643/7644).</summary>
public static class ScimSchemas
{
    public const string User = "urn:ietf:params:scim:schemas:core:2.0:User";
    public const string Group = "urn:ietf:params:scim:schemas:core:2.0:Group";
    public const string Enterprise = "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User";
    public const string ListResponse = "urn:ietf:params:scim:api:messages:2.0:ListResponse";
    public const string PatchOp = "urn:ietf:params:scim:api:messages:2.0:PatchOp";
    public const string Error = "urn:ietf:params:scim:api:messages:2.0:Error";
    public const string ServiceProviderConfig = "urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig";
    public const string ResourceType = "urn:ietf:params:scim:schemas:core:2.0:ResourceType";
    public const string Schema = "urn:ietf:params:scim:schemas:core:2.0:Schema";
    public const string MediaType = "application/scim+json";
}

/// <summary>A SCIM protocol error (RFC 7644 §3.12): status, optional scimType and a safe detail.</summary>
public sealed class ScimException(int status, string? scimType, string detail) : Exception(detail)
{
    public int Status { get; } = status;
    public string? ScimType { get; } = scimType;
}

/// <summary>
/// SCIM filter (RFC 7644 §3.4.2.2), the subset IdPs send: <c>attr op "value"</c> with eq, ne, co, sw, ew, gt, ge, lt, le, <c>attr pr</c>,
/// <c>and</c> / <c>or</c> / <c>not ( … )</c> and parentheses. Attribute names and string comparisons are case-insensitive (caseExact=false).
/// </summary>
public abstract record ScimFilter
{
    public abstract bool Matches(Func<string, IReadOnlyList<string>> values);

    public sealed record Compare(string Attribute, string Op, string? Value) : ScimFilter
    {
        public override bool Matches(Func<string, IReadOnlyList<string>> values)
        {
            var vs = values(Attribute);
            if (Op == "pr") return vs.Any(v => !string.IsNullOrEmpty(v));
            if (Op == "ne") return vs.All(v => !string.Equals(v, Value, StringComparison.OrdinalIgnoreCase));
            return vs.Any(v => Test(v, Value ?? ""));
        }

        private bool Test(string v, string x) => Op switch
        {
            "eq" => string.Equals(v, x, StringComparison.OrdinalIgnoreCase),
            "co" => v.Contains(x, StringComparison.OrdinalIgnoreCase),
            "sw" => v.StartsWith(x, StringComparison.OrdinalIgnoreCase),
            "ew" => v.EndsWith(x, StringComparison.OrdinalIgnoreCase),
            "gt" => string.Compare(v, x, StringComparison.OrdinalIgnoreCase) > 0,
            "ge" => string.Compare(v, x, StringComparison.OrdinalIgnoreCase) >= 0,
            "lt" => string.Compare(v, x, StringComparison.OrdinalIgnoreCase) < 0,
            "le" => string.Compare(v, x, StringComparison.OrdinalIgnoreCase) <= 0,
            _ => false,
        };
    }

    public sealed record And(ScimFilter Left, ScimFilter Right) : ScimFilter
    {
        public override bool Matches(Func<string, IReadOnlyList<string>> values) => Left.Matches(values) && Right.Matches(values);
    }

    public sealed record Or(ScimFilter Left, ScimFilter Right) : ScimFilter
    {
        public override bool Matches(Func<string, IReadOnlyList<string>> values) => Left.Matches(values) || Right.Matches(values);
    }

    public sealed record Not(ScimFilter Inner) : ScimFilter
    {
        public override bool Matches(Func<string, IReadOnlyList<string>> values) => !Inner.Matches(values);
    }

    /// <summary>The single <c>attr eq "value"</c> of a simple filter (indexed lookups), else null.</summary>
    public (string Attribute, string Value)? SimpleEquality => this is Compare { Op: "eq", Value: { } v } c ? (c.Attribute, v) : null;

    private static readonly string[] Ops = ["eq", "ne", "co", "sw", "ew", "gt", "ge", "lt", "le", "pr"];

    public static ScimFilter Parse(string filter)
    {
        var tokens = Tokenize(filter);
        var pos = 0;
        var result = ParseOr(tokens, ref pos);
        if (pos != tokens.Count) throw new ScimException(400, "invalidFilter", "Unexpected text in the filter.");
        return result;
    }

    private static ScimFilter ParseOr(List<string> t, ref int pos)
    {
        var left = ParseAnd(t, ref pos);
        while (pos < t.Count && t[pos].Equals("or", StringComparison.OrdinalIgnoreCase)) { pos++; left = new Or(left, ParseAnd(t, ref pos)); }
        return left;
    }

    private static ScimFilter ParseAnd(List<string> t, ref int pos)
    {
        var left = ParseTerm(t, ref pos);
        while (pos < t.Count && t[pos].Equals("and", StringComparison.OrdinalIgnoreCase)) { pos++; left = new And(left, ParseTerm(t, ref pos)); }
        return left;
    }

    private static ScimFilter ParseTerm(List<string> t, ref int pos)
    {
        if (pos >= t.Count) throw new ScimException(400, "invalidFilter", "The filter ends too early.");
        if (t[pos].Equals("not", StringComparison.OrdinalIgnoreCase)) { pos++; return new Not(ParseTerm(t, ref pos)); }
        if (t[pos] == "(")
        {
            pos++;
            var inner = ParseOr(t, ref pos);
            if (pos >= t.Count || t[pos] != ")") throw new ScimException(400, "invalidFilter", "Missing closing parenthesis.");
            pos++;
            return inner;
        }
        var attr = t[pos++];
        if (attr.StartsWith('"') || attr is ")" or "(") throw new ScimException(400, "invalidFilter", "Expected an attribute name.");
        if (pos >= t.Count) throw new ScimException(400, "invalidFilter", "Missing operator.");
        var op = t[pos++].ToLowerInvariant();
        if (!Ops.Contains(op)) throw new ScimException(400, "invalidFilter", $"Unsupported operator '{op}'.");
        if (op == "pr") return new Compare(attr, op, null);
        if (pos >= t.Count) throw new ScimException(400, "invalidFilter", "Missing value.");
        var raw = t[pos++];
        string? value = raw.StartsWith('"') ? raw[1..^1].Replace("\\\"", "\"") : raw.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : raw;
        return new Compare(attr, op, value);
    }

    private static List<string> Tokenize(string s)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c is '(' or ')') { tokens.Add(c.ToString()); i++; continue; }
            if (c == '"')
            {
                var j = i + 1;
                while (j < s.Length && (s[j] != '"' || s[j - 1] == '\\')) j++;
                if (j >= s.Length) throw new ScimException(400, "invalidFilter", "Unterminated string.");
                tokens.Add(s[i..(j + 1)]);
                i = j + 1;
                continue;
            }
            var k = i;
            while (k < s.Length && !char.IsWhiteSpace(s[k]) && s[k] is not ('(' or ')')) k++;
            tokens.Add(s[i..k]);
            i = k;
        }
        if (tokens.Count > 200) throw new ScimException(400, "invalidFilter", "The filter is too long.");
        return tokens;
    }
}

/// <summary>One PATCH operation, normalised from the shapes Entra ID and Okta send.</summary>
public sealed record ScimPatchOp(string Op, string? Path, JsonNode? Value);

public static class ScimPatch
{
    public static IReadOnlyList<ScimPatchOp> Parse(JsonObject body)
    {
        if (body["Operations"] is not JsonArray ops || ops.Count == 0) throw new ScimException(400, "invalidSyntax", "Operations are required.");
        var list = new List<ScimPatchOp>();
        foreach (var o in ops.OfType<JsonObject>())
        {
            var op = (o["op"]?.GetValue<string>() ?? "").ToLowerInvariant();
            if (op is not ("add" or "replace" or "remove")) throw new ScimException(400, "invalidSyntax", $"Unsupported op '{op}'.");
            var path = o["path"]?.GetValue<string>();
            if (op == "remove" && string.IsNullOrEmpty(path)) throw new ScimException(400, "noTarget", "Remove needs a path.");
            list.Add(new ScimPatchOp(op, path, o["value"]?.DeepClone()));
        }
        return list;
    }

    /// <summary>SCIM booleans arrive as JSON booleans or as "True"/"False" strings (Entra ID).</summary>
    public static bool? AsBool(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) && bool.TryParse(s, out var b2) => b2,
        _ => null,
    };

    public static string? AsString(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => Convert.ToString(v.GetValue<object>(), CultureInfo.InvariantCulture),
        JsonObject o when o["value"] is { } inner => AsString(inner),
        _ => node.ToJsonString(),
    };
}
