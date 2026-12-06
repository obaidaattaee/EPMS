using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Epms.Kernel.Audit;
using Epms.Modules.Versions.Contracts;

namespace Epms.Modules.Versions.Domain;

/// <summary>Text normalisation for comparing clauses (VER-03 §5.6): NFC, tatweel removed, whitespace collapsed. Diacritics are kept.</summary>
public static partial class DiffText
{
    public static string Normalize(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Normalize(NormalizationForm.FormC).Replace("ـ", "", StringComparison.Ordinal);
        return Spaces().Replace(t, " ").Trim();
    }

    /// <summary>Words (letters, marks and digits, so Arabic words stay whole), single punctuation marks and whitespace runs.</summary>
    public static IReadOnlyList<string> Tokenize(string? s) => [.. Token().Matches(Normalize(s)).Select(m => m.Value)];

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\s+|[\p{L}\p{M}\p{N}]+|[^\s\p{L}\p{M}\p{N}]")] private static partial Regex Token();
}

/// <summary>Word-level diff of two texts over tokens (longest common subsequence), with tiny equal runs merged for readability.</summary>
public static class WordDiff
{
    public const string Eq = "eq", Ins = "ins", Del = "del";

    public static IReadOnlyList<DiffToken> Diff(string? a, string? b)
    {
        var x = DiffText.Tokenize(a);
        var y = DiffText.Tokenize(b);
        var raw = Lcs(x, y);
        return Merge(raw);
    }

    private static List<(string Op, string Text)> Lcs(IReadOnlyList<string> x, IReadOnlyList<string> y)
    {
        // Trim the common prefix and suffix first: most edits touch a few words of a long clause.
        var start = 0;
        while (start < x.Count && start < y.Count && x[start] == y[start]) start++;
        var endX = x.Count; var endY = y.Count;
        while (endX > start && endY > start && x[endX - 1] == y[endY - 1]) { endX--; endY--; }
        var n = endX - start; var m = endY - start;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                dp[i, j] = x[start + i] == y[start + j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
        var ops = new List<(string, string)>();
        for (var k = 0; k < start; k++) ops.Add((Eq, x[k]));
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (x[start + a] == y[start + b]) { ops.Add((Eq, x[start + a])); a++; b++; }
            else if (dp[a + 1, b] >= dp[a, b + 1]) { ops.Add((Del, x[start + a])); a++; }
            else { ops.Add((Ins, y[start + b])); b++; }
        }
        for (; a < n; a++) ops.Add((Del, x[start + a]));
        for (; b < m; b++) ops.Add((Ins, y[start + b]));
        for (var k = endX; k < x.Count; k++) ops.Add((Eq, x[k]));
        return ops;
    }

    /// <summary>
    /// Groups the token ops into runs, then folds an equal run with fewer than two words that sits between changes into the
    /// deletion and the insertion around it ("2 hours" → "1 hour" reads as one replacement, not four fragments).
    /// </summary>
    private static List<DiffToken> Merge(List<(string Op, string Text)> ops)
    {
        var runs = new List<(string Op, StringBuilder Text, int Words)>();
        foreach (var (op, text) in ops)
        {
            var words = string.IsNullOrWhiteSpace(text) ? 0 : 1;
            if (runs.Count > 0 && runs[^1].Op == op) { runs[^1].Text.Append(text); runs[^1] = (op, runs[^1].Text, runs[^1].Words + words); }
            else runs.Add((op, new StringBuilder(text), words));
        }
        var changed = runs.Any(r => r.Op != Eq);
        if (!changed) return [.. runs.Select(r => new DiffToken(r.Op, r.Text.ToString()))];

        // Fold small equal runs between two changes into a del + ins pair.
        var folded = new List<(string Op, string Text)>();
        for (var i = 0; i < runs.Count; i++)
        {
            var r = runs[i];
            var between = i > 0 && i < runs.Count - 1 && runs[i - 1].Op != Eq && runs[i + 1].Op != Eq;
            if (r.Op == Eq && between && r.Words < 2) { folded.Add((Del, r.Text.ToString())); folded.Add((Ins, r.Text.ToString())); }
            else folded.Add((r.Op, r.Text.ToString()));
        }
        // Re-group: within each stretch between equal runs, all deletions first, then all insertions.
        var result = new List<DiffToken>();
        var del = new StringBuilder(); var ins = new StringBuilder();
        void Flush()
        {
            if (del.Length > 0) result.Add(new DiffToken(Del, del.ToString()));
            if (ins.Length > 0) result.Add(new DiffToken(Ins, ins.ToString()));
            del.Clear(); ins.Clear();
        }
        foreach (var (op, text) in folded)
        {
            if (op == Eq) { Flush(); result.Add(new DiffToken(Eq, text)); }
            else if (op == Del) del.Append(text);
            else ins.Append(text);
        }
        Flush();
        return result;
    }
}

/// <summary>Aligns two versions' clauses by stable key (VER-03 §5.6) and classifies each one.</summary>
public static class ClauseAligner
{
    public const string Added = "added", Removed = "removed", Modified = "modified", Moved = "moved", Unchanged = "unchanged";

    public static (IReadOnlyList<ClauseDiff> Clauses, DiffSummary Summary) Compare(IReadOnlyList<VersionClause> a, IReadOnlyList<VersionClause> b)
    {
        var aByKey = a.GroupBy(c => c.StableKey).ToDictionary(g => g.Key, g => g.First());
        var bByKey = b.GroupBy(c => c.StableKey).ToDictionary(g => g.Key, g => g.First());
        var common = a.Where(c => bByKey.ContainsKey(c.StableKey)).Select(c => c.StableKey).Distinct().ToList();
        var commonInB = b.Where(c => aByKey.ContainsKey(c.StableKey)).Select(c => c.StableKey).Distinct().ToList();
        var stay = LongestCommonSubsequence(common, commonInB);

        // Removed clauses are shown after the nearest earlier clause that still exists in B (or at the top).
        var removedAfter = new Dictionary<string, List<VersionClause>>();
        var removedAtTop = new List<VersionClause>();
        string? anchor = null;
        foreach (var c in a)
        {
            if (bByKey.ContainsKey(c.StableKey)) { anchor = c.StableKey; continue; }
            if (anchor is null) removedAtTop.Add(c);
            else (removedAfter.TryGetValue(anchor, out var l) ? l : removedAfter[anchor] = []).Add(c);
        }

        var result = new List<ClauseDiff>();
        result.AddRange(removedAtTop.Select(Removed_));
        foreach (var c in b)
        {
            if (!aByKey.TryGetValue(c.StableKey, out var old))
                result.Add(new ClauseDiff(c.StableKey, null, c.Number, Added, c.Heading, c.SectionKey, null, c.Text, [new DiffToken(WordDiff.Ins, DiffText.Normalize(c.Text))], null));
            else
            {
                var same = DiffText.Normalize(old.Text) == DiffText.Normalize(c.Text);
                var moved = !stay.Contains(c.StableKey);
                var change = !same ? Modified : moved ? Moved : Unchanged;
                var tokens = same ? [new DiffToken(WordDiff.Eq, DiffText.Normalize(c.Text))] : WordDiff.Diff(old.Text, c.Text);
                result.Add(new ClauseDiff(c.StableKey, old.Number, c.Number, change, c.Heading, c.SectionKey, old.Text, c.Text, tokens,
                    moved ? old.Number : null));
            }
            if (removedAfter.TryGetValue(c.StableKey, out var gone)) result.AddRange(gone.Select(Removed_));
        }

        var summary = new DiffSummary(
            result.Count(r => r.Change == Added), result.Count(r => r.Change == Removed), result.Count(r => r.Change == Modified),
            result.Count(r => r.Change == Moved), result.Count(r => r.Change == Unchanged),
            [.. result.Where(r => r.Change != Unchanged && r.SectionKey is not null).Select(r => r.SectionKey!).Distinct()]);
        return (result, summary);

        static ClauseDiff Removed_(VersionClause c) =>
            new(c.StableKey, c.Number, null, Removed, c.Heading, c.SectionKey, c.Text, null, [new DiffToken(WordDiff.Del, DiffText.Normalize(c.Text))], null);
    }

    private static HashSet<string> LongestCommonSubsequence(IReadOnlyList<string> x, IReadOnlyList<string> y)
    {
        var n = x.Count; var m = y.Count;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                dp[i, j] = x[i] == y[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
        var keep = new HashSet<string>();
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (x[a] == y[b]) { keep.Add(x[a]); a++; b++; }
            else if (dp[a + 1, b] >= dp[a, b + 1]) a++;
            else b++;
        }
        return keep;
    }
}

/// <summary>
/// Content hash of a version (WF-06): SHA-256 over the canonical JSON of every language variant (sorted by language), the attachment
/// file hashes (sorted) and the change class. Object key order and JSON whitespace don't change the hash; text does.
/// </summary>
public static class VersionHash
{
    public const string Algorithm = "sha256-v1";

    public static byte[] Compute(VersionContentSnapshot s, string? changeClass)
    {
        var variants = new JsonArray();
        foreach (var v in s.Variants.OrderBy(v => v.Language, StringComparer.Ordinal))
            variants.Add(new JsonObject
            {
                ["language"] = v.Language,
                ["master"] = v.IsMaster,
                ["content"] = JsonNode.Parse(string.IsNullOrWhiteSpace(v.ContentJson) ? "null" : v.ContentJson),
                ["sourceMode"] = v.SourceMode,
                ["sourceFile"] = v.SourceFileSha256,
            });
        var attachments = new JsonArray();
        foreach (var h in s.Attachments.Select(a => a.Sha256 ?? $"file:{a.FileId}").OrderBy(x => x, StringComparer.Ordinal)) attachments.Add(h);
        var root = new JsonObject { ["algo"] = Algorithm, ["changeClass"] = changeClass, ["variants"] = variants, ["attachments"] = attachments };
        return SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Write(root)));
    }

    public static string Hex(byte[] hash) => Convert.ToHexStringLower(hash);
}
