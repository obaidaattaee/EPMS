using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Versions.Domain;

namespace Epms.Modules.Authoring.Tests;

/// <summary>The content model: numbering (shared vectors), keys, guards, rendering and the small rules around them.</summary>
public sealed class ContentModelTests
{
    public static TheoryData<string> VectorNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in Vectors()) data.Add(c["name"]!.GetValue<string>());
        return data;
    }

    private static IEnumerable<JsonObject> Vectors() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "numbering.json")))!["cases"]!.AsArray().OfType<JsonObject>();

    [Fact]
    public void There_are_at_least_twenty_shared_vectors() => Assert.True(Vectors().Count() >= 20);

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Numbering_matches_the_shared_vector(string name)
    {
        var v = Vectors().Single(c => c["name"]!.GetValue<string>() == name);
        var doc = v["doc"]!.AsObject();
        var rows = ContentModel.Project(doc).Select(r => (r.StableKey, r.Number, r.IsHeading, r.SectionKey)).ToList();
        var expected = v["expected"]!.AsArray().Select(e => (e!["key"]!.GetValue<string>(), e["number"]!.GetValue<string>(), e["heading"]!.GetValue<bool>(),
            e["section"]!.GetValue<string>())).ToList();
        Assert.Equal(expected, rows);
        var dups = v["duplicates"]!.AsArray().Select(d => d!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(dups, ContentModel.DuplicateKeys(doc).Order(StringComparer.Ordinal).ToList());
    }

    private static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    private const string Sample = """
        {"type":"doc","content":[
          {"type":"section","attrs":{"key":"purpose","mandatory":true,"stableKey":"s1"},"content":[
            {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Purpose"}]},
            {"type":"clause","attrs":{"stableKey":"c1","dir":"auto","aiSuggested":false},"content":[
              {"type":"text","text":"Keep "},{"type":"text","text":"data","marks":[{"type":"comment","attrs":{"threadId":"t-1"}},{"type":"bold"}]},
              {"type":"text","text":" safe <script>alert(1)</script>"},{"type":"footnote","attrs":{"text":"See PRC-IS-0007"}}]}]},
          {"type":"section","attrs":{"key":"statements","mandatory":false,"stableKey":"s2"},"content":[
            {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Statements"}]},
            {"type":"clause","attrs":{"stableKey":"c2","dir":"rtl","aiSuggested":true},"content":[{"type":"text","text":"بند عربي"},
              {"type":"text","text":"link","marks":[{"type":"link","attrs":{"href":"javascript:alert(1)"}}]}]}]}]}
        """;

    [Fact]
    public void Comment_marks_are_tracked_but_never_rendered()
    {
        var doc = Doc(Sample);
        Assert.Equal(["t-1"], ContentModel.Project(doc).Single(r => r.StableKey == "c1").ThreadIds);
        var html = Html.Document(doc, new Html.Options());
        Assert.DoesNotContain("t-1", html, StringComparison.Ordinal);
        Assert.Contains("<strong>data</strong>", html, StringComparison.Ordinal);
        var clean = ContentModel.WithoutComments(doc);
        Assert.Empty(ContentModel.Threads(clean));
        Assert.NotEmpty(ContentModel.Threads(doc)); // the original is untouched
    }

    [Theory]
    [InlineData("en", "Network diagram", "مخطط الشبكة", "Network diagram")]
    [InlineData("ar", "Network diagram", "مخطط الشبكة", "مخطط الشبكة")]
    [InlineData("ar", "Network diagram", "", "Network diagram")] // an image described in one language only keeps that description
    public void Images_carry_the_description_in_the_export_language(string lang, string altEn, string altAr, string expected)
    {
        var doc = Doc($$$"""
            {"type":"doc","content":[{"type":"section","attrs":{"key":"s"},"content":[{"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"S"}]},
              {"type":"image","attrs":{"fileId":"f1","altEn":"{{{altEn}}}","altAr":"{{{altAr}}}"}}]}]}
            """);
        var html = Html.Document(doc, new Html.Options(lang, _ => "data:image/png;base64,AA=="));
        Assert.Contains($"alt=\"{System.Net.WebUtility.HtmlEncode(expected)}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Rendering_escapes_text_and_drops_unsafe_links()
    {
        var html = Html.Document(Doc(Sample), new Html.Options());
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript:", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"num\">1.</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"num\">2.1</span>", html, StringComparison.Ordinal);
        Assert.Contains("dir=\"rtl\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"fn1\"", html, StringComparison.Ordinal); // footnotes collected at the end
        Assert.Null(Html.SafeHref("data:text/html,x"));
        Assert.Equal("https://nour.example", Html.SafeHref("https://nour.example"));
    }

    [Fact]
    public void Clones_get_new_keys_and_lose_their_comments()
    {
        var doc = Doc(Sample);
        var n = 0;
        var clone = ContentModel.WithNewKeys(doc, () => $"k{++n}");
        var keys = ContentModel.Project(clone).Select(r => r.StableKey).ToList();
        Assert.Equal(["k1", "k2", "k3", "k4"], keys);
        Assert.Empty(ContentModel.Threads(clone));
        Assert.Equal(ContentModel.Project(doc).Select(r => r.Number), ContentModel.Project(clone).Select(r => r.Number));
    }

    [Fact]
    public void Editing_a_locked_mandatory_heading_is_detected_but_optional_headings_and_clauses_are_free()
    {
        // FS-M04-3: text typed after a locked heading must not end up in the heading.
        var before = Doc(Sample);
        var typed = (JsonObject)before.DeepClone();
        typed["content"]![0]!["content"]![0]!["content"]!.AsArray().Add(new JsonObject { ["type"] = "text", ["text"] = "It applies to all" });
        Assert.Equal(["purpose"], ContentModel.ChangedMandatoryHeadings(before, typed));
        var optional = (JsonObject)before.DeepClone();
        optional["content"]![1]!["content"]![0]!["content"]![0]!["text"] = "Policy statements";
        Assert.Empty(ContentModel.ChangedMandatoryHeadings(before, optional));
        var clause = (JsonObject)before.DeepClone();
        clause["content"]![0]!["content"]![1]!["content"]![0]!["text"] = "Protect ";
        Assert.Empty(ContentModel.ChangedMandatoryHeadings(before, clause));
    }

    [Fact]
    public void Locked_sections_are_judged_against_the_stored_structure()
    {
        // Security review: dropping "mandatory", re-keying, duplicating the key or deleting the section must not unlock a template heading.
        var before = Doc(Sample);
        JsonObject Edit(Action<JsonArray> change) { var d = (JsonObject)before.DeepClone(); change(d["content"]!.AsArray()); return d; }
        static JsonObject Attrs(JsonArray c, int i) => c[i]!["attrs"]!.AsObject();

        var unflagged = Edit(c => { Attrs(c, 0)["mandatory"] = false; c[0]!["content"]![0]!["content"]![0]!["text"] = "Anything"; });
        Assert.Contains(("purpose", "unlocked"), ContentModel.LockedSectionViolations(before, unflagged));
        var noAttr = Edit(c => Attrs(c, 0).Remove("mandatory"));
        Assert.Contains(("purpose", "unlocked"), ContentModel.LockedSectionViolations(before, noAttr));
        var rekeyed = Edit(c => Attrs(c, 0)["key"] = "other");
        Assert.Contains(("purpose", "removed"), ContentModel.LockedSectionViolations(before, rekeyed));
        var deleted = Edit(c => c.RemoveAt(0));
        Assert.Contains(("purpose", "removed"), ContentModel.LockedSectionViolations(before, deleted));

        // Duplicating the key: a second "purpose" section with a different heading is refused (duplicate key, and its heading differs).
        var dup = Edit(c =>
        {
            var copy = c[0]!.DeepClone().AsObject();
            copy["content"]![0]!["content"]![0]!["text"] = "Purpose and more";
            c.Add(copy);
        });
        Assert.Equal(["purpose"], ContentModel.DuplicateSectionKeys(dup));
        Assert.Contains(("purpose", "heading"), ContentModel.LockedSectionViolations(before, dup));

        // Normal body edits pass.
        var body = Edit(c => c[0]!["content"]![1]!["content"]![0]!["text"] = "Protect ");
        Assert.Empty(ContentModel.LockedSectionViolations(before, body));
        Assert.Empty(ContentModel.DuplicateSectionKeys(body));
    }

    [Fact]
    public void Removing_a_mandatory_section_is_detected()
    {
        var before = Doc(Sample);
        var after = (JsonObject)before.DeepClone();
        after["content"]!.AsArray().RemoveAt(0);
        Assert.Equal(["purpose"], ContentModel.RemovedMandatorySections(before, after));
        var optionalGone = (JsonObject)before.DeepClone();
        optionalGone["content"]!.AsArray().RemoveAt(1);
        Assert.Empty(ContentModel.RemovedMandatorySections(before, optionalGone));
    }

    [Fact]
    public void Empty_mandatory_sections_are_listed_but_not_optional_or_generated_ones()
    {
        // FS-M04-1 / AUT-03: heading only, or clauses without text, is empty; the revision history is filled by the platform.
        static JsonObject Section(string key, bool mandatory, string? text) => new()
        {
            ["type"] = "section", ["attrs"] = new JsonObject { ["key"] = key, ["mandatory"] = mandatory, ["stableKey"] = "s-" + key },
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = 1 }, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = key }) },
                new JsonObject
                {
                    ["type"] = "clause", ["attrs"] = new JsonObject { ["stableKey"] = "c-" + key },
                    ["content"] = text is null ? new JsonArray() : new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                }),
        };
        var doc = new JsonObject
        {
            ["type"] = "doc",
            ["content"] = new JsonArray(Section("purpose", true, "Why."), Section("scope", true, null), Section("roles", true, "   "),
                Section("related", false, null), Section("history", true, null)),
        };
        Assert.Equal(["scope", "roles"], ContentModel.EmptyMandatorySections(doc));
        doc["content"]![1]!["content"]![1]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Everyone." });
        doc["content"]![2]!["content"]![1]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Owners." });
        Assert.Empty(ContentModel.EmptyMandatorySections(doc));
    }

    [Fact]
    public void Unresolved_ai_suggestions_block_the_submit_check()
    {
        var doc = Doc(Sample);
        Assert.True(ContentModel.HasUnresolvedAiSuggestions(doc));
        doc["content"]![1]!["content"]![1]!["attrs"]!["aiSuggested"] = false;
        Assert.False(ContentModel.HasUnresolvedAiSuggestions(doc));
    }

    [Fact]
    public void Plain_text_counts_words_and_clauses()
    {
        var doc = Doc(Sample);
        Assert.Equal(2, ContentModel.ClauseCount(doc));
        Assert.Contains("Keep data safe", ContentModel.PlainText(doc), StringComparison.Ordinal);
        Assert.True(ContentModel.WordCount(doc) >= 8);
    }

    [Fact]
    public void Stable_keys_are_ten_url_safe_characters_and_unique()
    {
        var keys = Enumerable.Range(0, 2000).Select(_ => StableKeys.New()).ToList();
        Assert.All(keys, k => Assert.Matches("^[A-Za-z0-9_-]{10}$", k));
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("Users must use MFA", "ltr")]
    [InlineData("يجب على المستخدمين", "rtl")]
    [InlineData("  123 يجب", "rtl")]
    [InlineData("", "ltr")]
    [InlineData("12345", "ltr")]
    public void Direction_follows_the_first_strong_character(string text, string expected) => Assert.Equal(expected, TextDirection.Detect(text));

    [Fact]
    public void Mentions_are_parsed_from_tokens_only()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var found = Mentions.Parse($"@{{{a}}} please check with @{{{b}}} and @{{{a}}}; @Noura is plain text");
        Assert.Equal([a, b], found);
        Assert.Empty(Mentions.Parse(null));
    }

    [Theory]
    [InlineData("3.1", "4.0")]
    [InlineData("v3.1", "4.0")]
    [InlineData("0.3", "0.4")]
    [InlineData("1", "2.0")]
    [InlineData(null, "0.1")]
    [InlineData("draft", "0.1")]
    public void Provisional_labels_follow_the_version_rule(string? current, string next) => Assert.Equal(next, ProvisionalLabels.Next(current));

    [Fact]
    public void Comments_can_be_edited_for_ten_minutes_and_deleted_before_replies()
    {
        var me = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        var c = new Comment { AuthorId = me, CreatedAt = at };
        Assert.True(CommentRules.CanEdit(c, me, at.AddMinutes(10)));
        Assert.False(CommentRules.CanEdit(c, me, at.AddMinutes(11)));
        Assert.False(CommentRules.CanEdit(c, Guid.NewGuid(), at));
        Assert.True(CommentRules.CanDelete(c, me, hasLaterReplies: false));
        Assert.False(CommentRules.CanDelete(c, me, hasLaterReplies: true));
        Assert.False(CommentRules.CanDelete(c, Guid.NewGuid(), false));
    }

    [Fact]
    public void Collab_tokens_verify_and_expire()
    {
        var secret = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)i).ToArray());
        var now = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        var payload = JsonSerializer.Serialize(new { doc = "nour:x", exp = now.AddMinutes(5).ToUnixTimeSeconds() });
        var token = CollabTokens.Sign(payload, secret);
        Assert.Equal(payload, CollabTokens.Verify(token, secret, now));
        Assert.Null(CollabTokens.Verify(token, secret, now.AddMinutes(6)));
        Assert.Null(CollabTokens.Verify(token, Convert.ToBase64String(new byte[32]), now));
        var parts = token.Split('.');
        var forged = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload.Replace("nour:x", "nour:y", StringComparison.Ordinal)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Null(CollabTokens.Verify($"{forged}.{parts[1]}", secret, now));
        Assert.Null(CollabTokens.Verify("garbage", secret, now));
    }

    [Theory]
    [InlineData("policy.docx", new byte[] { 0x50, 0x4B, 3, 4 }, true)]
    [InlineData("policy.pdf", new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D }, true)]
    [InlineData("policy.docx", new byte[] { 0x4D, 0x5A, 0x90, 0 }, false)] // a renamed .exe
    [InlineData("policy.pdf", new byte[] { 0x50, 0x4B, 3, 4 }, false)]
    [InlineData("policy.txt", new byte[] { 0x25, 0x50, 0x44, 0x46 }, false)]
    public void Uploaded_sources_are_sniffed(string name, byte[] head, bool ok) => Assert.Equal(ok, SourceFiles.MatchesType(name, head));
}
