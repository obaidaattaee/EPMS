using System.Diagnostics;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;

namespace Epms.Modules.Versions.Tests;

public class DiffTextTests
{
    [Fact]
    public void Tatweel_is_removed_and_whitespace_collapsed() =>
        Assert.Equal("سياسة الاستخدام", DiffText.Normalize("  سيـــاسة \n\t الاستخدام "));

    [Fact]
    public void Text_is_NFC_normalised()
    {
        var decomposed = "Résumé";
        Assert.Equal("Résumé".Normalize(System.Text.NormalizationForm.FormC), DiffText.Normalize(decomposed));
    }

    [Fact]
    public void Diacritics_are_kept() => Assert.NotEqual(DiffText.Normalize("عَلَم"), DiffText.Normalize("علم"));

    [Fact]
    public void Arabic_words_with_marks_stay_whole()
    {
        var tokens = DiffText.Tokenize("يُمنع منعاً باتاً.").Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        Assert.Equal(["يُمنع", "منعاً", "باتاً", "."], tokens);
    }
}

public class WordDiffTests
{
    private static string Render(IEnumerable<DiffToken> t) => string.Concat(t.Select(x => x.Op == WordDiff.Eq ? x.Text : $"[{x.Op}:{x.Text}]"));

    [Fact]
    public void Identical_text_is_one_equal_run() => Assert.Equal("same text", Render(WordDiff.Diff("same  text", "same text")));

    [Fact]
    public void A_short_replacement_reads_as_one_change() =>
        Assert.Equal("Report within [del:2 hours][ins:1 hour].", Render(WordDiff.Diff("Report within 2 hours.", "Report within 1 hour.")));

    [Fact]
    public void Arabic_replacement() =>
        Assert.Equal("خلال [del:ساعتين][ins:ساعة واحدة].", Render(WordDiff.Diff("خلال ساعتين.", "خلال ساعة واحدة.")));

    [Fact]
    public void Insertions_and_deletions_are_kept_apart_from_equal_text()
    {
        var t = WordDiff.Diff("must use MFA wherever available", "must use MFA on all systems");
        Assert.Equal("must use MFA ", t[0].Text);
        Assert.Equal(WordDiff.Del, t[1].Op);
        Assert.Equal(WordDiff.Ins, t[2].Op);
    }
}

public class ClauseAlignerTests
{
    private static VersionClause C(string key, string number, string text, string? section = "s") => new(key, number, text, false, section, 0);

    [Fact]
    public void Classifies_added_removed_modified_moved_and_unchanged()
    {
        IReadOnlyList<VersionClause> a = [C("k1", "1", "one"), C("k2", "2", "two"), C("k3", "3", "three"), C("k4", "4", "four"), C("k5", "5", "five", "other")];
        IReadOnlyList<VersionClause> b = [C("k1", "1", "one"), C("k4", "2", "four"), C("k2", "3", "two"), C("k3", "4", "three changed"), C("k6", "5", "six")];
        var (clauses, summary) = ClauseAligner.Compare(a, b);
        var byKey = clauses.ToDictionary(c => c.StableKey);
        Assert.Equal(ClauseAligner.Unchanged, byKey["k1"].Change);
        Assert.Equal(ClauseAligner.Modified, byKey["k3"].Change);
        Assert.Equal(ClauseAligner.Removed, byKey["k5"].Change);
        Assert.Equal(ClauseAligner.Added, byKey["k6"].Change);
        // k2 and k3 keep their relative order; k4 jumped ahead of them.
        Assert.Equal(ClauseAligner.Moved, byKey["k4"].Change);
        Assert.Equal("4", byKey["k4"].MovedFrom);
        Assert.Equal(ClauseAligner.Unchanged, byKey["k2"].Change);
        Assert.Equal((1, 1, 1, 1, 2), (summary.Added, summary.Removed, summary.Modified, summary.Moved, summary.Unchanged));
        Assert.Equal(["s", "other"], summary.AffectedSections);
    }

    [Fact]
    public void Removed_clauses_follow_the_clause_they_came_after()
    {
        var (clauses, _) = ClauseAligner.Compare([C("a", "1", "a"), C("b", "2", "b"), C("c", "3", "c")], [C("a", "1", "a"), C("c", "2", "c")]);
        Assert.Equal(["a", "b", "c"], clauses.Select(c => c.StableKey));
        var (top, _) = ClauseAligner.Compare([C("x", "1", "x"), C("a", "2", "a")], [C("a", "1", "a")]);
        Assert.Equal(["x", "a"], top.Select(c => c.StableKey));
    }

    [Fact]
    public void Renumbering_alone_is_not_a_change()
    {
        var (clauses, summary) = ClauseAligner.Compare([C("a", "3.5", "text")], [C("a", "3.6", "text")]);
        Assert.Equal(ClauseAligner.Unchanged, clauses[0].Change);
        Assert.Equal(1, summary.Unchanged);
    }

    [Fact]
    public void Three_hundred_clauses_diff_fast()
    {
        var a = Enumerable.Range(0, 300).Select(i => C($"k{i}", $"{i}", $"Clause {i}: users must keep information secure and report incidents within {i % 24} hours.")).ToList();
        var b = a.Select((c, i) => i % 10 == 0 ? c with { Text = c.Text.Replace("secure", "safe and secure", StringComparison.Ordinal) } : c).ToList();
        b.RemoveAt(150);
        b.Insert(20, C("new", "x", "A new clause."));
        ClauseAligner.Compare(a, b); // warm up
        var sw = Stopwatch.StartNew();
        var (_, summary) = ClauseAligner.Compare(a, b);
        sw.Stop();
        Assert.Equal((29, 1, 1), (summary.Modified, summary.Removed, summary.Added)); // clause 150 was one of the 30 edited ones
        Assert.True(sw.ElapsedMilliseconds < 800, $"took {sw.ElapsedMilliseconds} ms");
    }
}

public class HashTests
{
    private static VersionContentSnapshot S(string json, params AttachmentSnapshot[] files) =>
        new([new VariantSnapshot("en", true, json, "editor", null, null)], files);

    [Fact]
    public void Key_order_and_whitespace_do_not_change_the_hash() =>
        Assert.Equal(VersionHash.Hex(VersionHash.Compute(S("""{"type":"doc","content":[{"type":"text","text":"a"}]}"""), "major")),
            VersionHash.Hex(VersionHash.Compute(S("""{ "content" : [ { "text":"a", "type":"text" } ], "type":"doc" }"""), "major")));

    [Fact]
    public void Text_class_and_attachments_change_the_hash()
    {
        var baseline = VersionHash.Hex(VersionHash.Compute(S("""{"t":"a"}"""), "major"));
        Assert.NotEqual(baseline, VersionHash.Hex(VersionHash.Compute(S("""{"t":"b"}"""), "major")));
        Assert.NotEqual(baseline, VersionHash.Hex(VersionHash.Compute(S("""{"t":"a"}"""), "minor")));
        Assert.NotEqual(baseline, VersionHash.Hex(VersionHash.Compute(S("""{"t":"a"}""", new AttachmentSnapshot(Guid.Empty, "ab")), "major")));
    }

    [Fact]
    public void Variant_and_attachment_order_do_not_change_the_hash()
    {
        var en = new VariantSnapshot("en", true, "{}", "editor", null, null);
        var ar = new VariantSnapshot("ar", false, "{}", "editor", null, null);
        var f1 = new AttachmentSnapshot(Guid.NewGuid(), "01");
        var f2 = new AttachmentSnapshot(Guid.NewGuid(), "02");
        Assert.Equal(VersionHash.Compute(new([en, ar], [f1, f2]), "major"), VersionHash.Compute(new([ar, en], [f2, f1]), "major"));
    }
}
