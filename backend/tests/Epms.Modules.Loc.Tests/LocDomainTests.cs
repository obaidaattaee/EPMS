using Epms.Modules.Loc.Domain;

namespace Epms.Modules.Loc.Tests;

public class StatusCalcTests
{
    [Theory]
    [InlineData(new[] { "current", "current" }, false, "in_progress")]
    [InlineData(new[] { "current", "current" }, true, "current")]
    [InlineData(new[] { "current", "untranslated" }, true, "in_progress")]
    [InlineData(new[] { "current", "untranslated" }, false, "in_progress")]
    [InlineData(new[] { "outdated", "untranslated" }, false, "outdated")]
    [InlineData(new[] { "current", "outdated" }, true, "outdated")]
    [InlineData(new[] { "ai_pending", "current" }, true, "outdated")]
    [InlineData(new[] { "ai_pending" }, false, "outdated")]
    [InlineData(new string[0], false, "in_progress")]
    [InlineData(new string[0], true, "current")]
    public void Status_follows_the_truth_table(string[] states, bool marked, string expected) =>
        Assert.Equal(expected, StatusCalc.Compute(states, marked));
}

public class ClauseHashTests
{
    [Theory]
    [InlineData("Users must use MFA.", "Users  must use\tMFA. ")]
    [InlineData("يجب استخدام المصادقة", "يجــب استخدام   المصادقة")] // tatweel and spaces
    [InlineData("café", "café")] // NFC
    public void Normalised_text_hashes_the_same(string a, string b) => Assert.Equal(ClauseHash.Of(a), ClauseHash.Of(b));

    [Fact]
    public void Different_words_hash_differently() => Assert.NotEqual(ClauseHash.Of("within 1 hour"), ClauseHash.Of("within 2 hours"));

    [Fact]
    public void Empty_and_whitespace_are_empty()
    {
        Assert.True(ClauseHash.IsEmpty(null));
        Assert.True(ClauseHash.IsEmpty("  \t"));
        Assert.False(ClauseHash.IsEmpty("x"));
    }
}

public class MasterSyncTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static Translation Synced(params (string Key, string Master, string Text)[] clauses)
    {
        var t = new Translation { Id = Guid.NewGuid(), Language = "ar", MarkedCurrentAt = Now.AddDays(-1), MarkedCurrentBy = Guid.NewGuid(), Status = "current" };
        foreach (var c in clauses)
        {
            var row = new ClauseSync { TranslationId = t.Id, StableKey = c.Key };
            MasterSync.Resolve(row, c.Master, Resolutions.Updated, Guid.NewGuid(), Now.AddDays(-1));
            t.Clauses.Add(row);
        }
        return t;
    }

    private static Dictionary<string, string> Texts(params (string Key, string Text)[] t) => t.ToDictionary(x => x.Key, x => x.Text);

    [Fact]
    public void Only_changed_clauses_are_flagged_and_moves_or_whitespace_never_are()
    {
        var t = Synced(("c1", "One.", "واحد."), ("c2", "Two words here.", "اثنان."), ("c3", "Three.", "ثلاثة."));
        var texts = Texts(("c1", "واحد."), ("c2", "اثنان."), ("c3", "ثلاثة."));
        // c3 moved first, c1 got a double space, c2 changed.
        var r = MasterSync.Apply(t, [new("c3", "Three."), new("c1", "One. "), new("c2", "Two  words changed.")], texts, Now);

        Assert.Equal(["c2"], r.Flagged);
        Assert.Equal(SyncStates.Outdated, t.Clauses.Single(c => c.StableKey == "c2").State);
        Assert.Equal(MasterChanges.Modified, t.Clauses.Single(c => c.StableKey == "c2").MasterChange);
        Assert.All(t.Clauses.Where(c => c.StableKey != "c2"), c => Assert.Equal(SyncStates.Current, c.State));
        Assert.Null(t.MarkedCurrentAt); // a flag withdraws "current"
        Assert.Equal("outdated", StatusCalc.Compute(t.Clauses.Select(c => c.State), t.MarkedCurrentAt is not null));
    }

    [Fact]
    public void A_second_run_with_the_same_master_changes_nothing()
    {
        var t = Synced(("c1", "One.", "واحد."));
        var master = new List<MasterClause> { new("c1", "One changed."), new("c2", "New clause.") };
        var texts = Texts(("c1", "واحد."));
        var first = MasterSync.Apply(t, master, texts, Now);
        Assert.Equal(["c1", "c2"], first.Flagged);
        var second = MasterSync.Apply(t, master, texts, Now.AddMinutes(1));
        Assert.Empty(second.Flagged);
        Assert.False(second.Changed);
    }

    [Fact]
    public void An_added_master_clause_is_an_untranslated_row()
    {
        var t = Synced(("c1", "One.", "واحد."));
        var r = MasterSync.Apply(t, [new("c1", "One."), new("c9", "Brand new.")], Texts(("c1", "واحد.")), Now);
        var row = t.Clauses.Single(c => c.StableKey == "c9");
        Assert.Equal(["c9"], r.Flagged);
        Assert.Equal(SyncStates.Untranslated, row.State);
        Assert.Equal(MasterChanges.Added, row.MasterChange);
    }

    [Fact]
    public void An_empty_new_master_clause_needs_no_translation_until_it_gets_text()
    {
        var t = Synced();
        MasterSync.Apply(t, [new("c1", "")], Texts(), Now);
        Assert.Equal(SyncStates.Current, t.Clauses.Single().State);
        var r = MasterSync.Apply(t, [new("c1", "Now written.")], Texts(), Now);
        Assert.Equal(["c1"], r.Flagged);
        Assert.Equal(MasterChanges.Modified, t.Clauses.Single().MasterChange);
    }

    [Fact]
    public void A_removed_master_clause_with_a_translation_is_flagged_removed_and_an_untranslated_one_is_dropped()
    {
        var t = Synced(("c1", "One.", "واحد."), ("c2", "Two.", "اثنان."));
        MasterSync.Apply(t, [new("c1", "One."), new("c2", "Two."), new("c3", "Three.")], Texts(("c1", "واحد."), ("c2", "اثنان.")), Now);
        var r = MasterSync.Apply(t, [new("c1", "One.")], Texts(("c1", "واحد."), ("c2", "اثنان.")), Now);

        Assert.Equal(["c2"], r.Flagged);
        var c2 = t.Clauses.Single(c => c.StableKey == "c2");
        Assert.Equal(SyncStates.Outdated, c2.State);
        Assert.Equal(MasterChanges.Removed, c2.MasterChange);
        Assert.DoesNotContain(t.Clauses, c => c.StableKey == "c3");
    }

    [Fact]
    public void A_master_changed_back_clears_its_flag()
    {
        var t = Synced(("c1", "One.", "واحد."));
        MasterSync.Apply(t, [new("c1", "One changed.")], Texts(("c1", "واحد.")), Now);
        Assert.Equal(SyncStates.Outdated, t.Clauses.Single().State);
        MasterSync.Apply(t, [new("c1", "One.")], Texts(("c1", "واحد.")), Now);
        Assert.Equal(SyncStates.Current, t.Clauses.Single().State);
        Assert.Null(t.Clauses.Single().MasterChange);
    }

    [Fact]
    public void A_removed_clause_that_returns_is_compared_again()
    {
        var t = Synced(("c1", "One.", "واحد."));
        MasterSync.Apply(t, [], Texts(("c1", "واحد.")), Now);
        Assert.Equal(MasterChanges.Removed, t.Clauses.Single().MasterChange);
        MasterSync.Apply(t, [new("c1", "One.")], Texts(("c1", "واحد.")), Now);
        Assert.Equal(SyncStates.Current, t.Clauses.Single().State);
    }

    [Fact]
    public void An_ai_pending_clause_whose_master_changes_becomes_outdated()
    {
        var t = Synced(("c1", "One.", "واحد."));
        t.Clauses[0].State = SyncStates.AiPending;
        MasterSync.Apply(t, [new("c1", "One, revised.")], Texts(("c1", "واحد.")), Now);
        Assert.Equal(SyncStates.Outdated, t.Clauses[0].State);
    }

    [Fact]
    public void Resolve_records_the_master_text_and_who()
    {
        var row = new ClauseSync { StableKey = "c1", State = SyncStates.Outdated, MasterChange = MasterChanges.Modified, TranslationHashAtFlag = "x" };
        var who = Guid.NewGuid();
        MasterSync.Resolve(row, "New text.", Resolutions.Confirmed, who, Now);
        Assert.Equal(SyncStates.Current, row.State);
        Assert.Equal(ClauseHash.Of("New text."), row.MasterHashAtSync);
        Assert.Equal("New text.", row.MasterTextAtSync);
        Assert.Equal(who, row.ResolvedBy);
        Assert.Null(row.MasterChange);
        Assert.Null(row.TranslationHashAtFlag);
    }
}

public class PublishGateTests
{
    [Fact]
    public void All_translations_current_blocks_on_any_required_language_not_current()
    {
        var r = PublishGate.Evaluate("all_translations_current", ["ar"], new Dictionary<string, string> { ["ar"] = "outdated" });
        Assert.False(r.Allowed);
        Assert.Equal(["ar"], r.BlockingLanguages);
    }

    [Fact]
    public void A_missing_required_translation_blocks_too()
    {
        var r = PublishGate.Evaluate("all_translations_current", ["ar"], new Dictionary<string, string>());
        Assert.False(r.Allowed);
    }

    [Fact]
    public void All_current_is_allowed()
    {
        var r = PublishGate.Evaluate("all_translations_current", ["ar"], new Dictionary<string, string> { ["ar"] = "current" });
        Assert.True(r.Allowed);
        Assert.Empty(r.BlockingLanguages);
    }

    [Fact]
    public void Master_only_allows_with_banners()
    {
        var r = PublishGate.Evaluate("master_only_with_banner", ["ar"], new Dictionary<string, string> { ["ar"] = "outdated" });
        Assert.True(r.Allowed);
        Assert.Equal(["ar"], r.BannerLanguages);
    }

    [Fact]
    public void A_language_that_is_not_required_never_blocks()
    {
        var r = PublishGate.Evaluate("all_translations_current", [], new Dictionary<string, string> { ["ar"] = "outdated" });
        Assert.True(r.Allowed);
        Assert.Empty(r.BannerLanguages);
    }
}

public class ReaderLanguageTests
{
    [Theory]
    // requested, preferred, master, ar status (null = no variant) → language, fallback, outdated, notice
    [InlineData(null, "ar", "en", "current", "ar", false, false, null)]
    [InlineData(null, "ar", "en", "outdated", "ar", false, true, "translation_outdated")]
    [InlineData(null, "ar", "en", "in_progress", "ar", false, true, "translation_outdated")]
    [InlineData(null, "ar", "en", null, "en", true, false, "master_only")]
    [InlineData(null, "en", "en", "outdated", "en", false, false, null)]
    [InlineData("ar", "en", "en", "current", "ar", false, false, null)]
    [InlineData("en", "ar", "en", "current", "en", false, false, null)]
    [InlineData("ar", "en", "en", null, "en", true, false, "master_only")]
    public void Reader_resolution_matrix(string? requested, string preferred, string master, string? arStatus, string lang, bool fallback, bool outdated,
        string? notice)
    {
        var statuses = arStatus is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["ar"] = arStatus };
        var r = ReaderLanguage.Resolve(requested, preferred, master, statuses);
        Assert.Equal(lang, r.Language);
        Assert.Equal(fallback, r.IsFallback);
        Assert.Equal(outdated, r.IsOutdated);
        Assert.Equal(notice, r.Notice);
        Assert.Equal(master, r.Available[0]);
    }

    [Fact]
    public void An_arabic_master_falls_back_to_arabic_for_an_english_reader()
    {
        var r = ReaderLanguage.Resolve(null, "en", "ar", new Dictionary<string, string>());
        Assert.Equal("ar", r.Language);
        Assert.Equal("master_only", r.Notice);
    }
}
