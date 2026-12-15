using Epms.Modules.Notifications.Application;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Domain;

namespace Epms.Modules.Notifications.Tests;

public sealed class RecipientLanguageTests
{
    [Theory]
    [InlineData("ar", "en", "ar")]
    [InlineData("en", "ar", "en")]
    [InlineData(null, "ar", "ar")]
    [InlineData("fr", "ar", "ar")]
    [InlineData(null, null, "en")]
    [InlineData("", "xx", "en")]
    public void Preference_then_tenant_default_then_english(string? preferred, string? tenantDefault, string expected) =>
        Assert.Equal(expected, RecipientLanguage.Resolve(preferred, tenantDefault));
}

public sealed class PreferenceRuleTests
{
    private static readonly string[] Both = [NotificationChannels.Email, NotificationChannels.InApp];

    private static Preference Row(string category, string channel, bool enabled, string frequency = Frequencies.Immediate) =>
        new() { Category = category, Channel = channel, Enabled = enabled, Frequency = frequency };

    [Theory]
    [InlineData(NotificationCategories.Attestation)]
    [InlineData(NotificationCategories.Approval)]
    public void Mandatory_categories_are_always_on_and_immediate_even_if_a_row_says_otherwise(string category)
    {
        var stored = new[] { Row(category, NotificationChannels.Email, false, Frequencies.Digest) };
        var choice = PreferenceRules.Effective(category, NotificationChannels.Email, stored, Both);
        Assert.True(choice.Enabled);
        Assert.Equal(Frequencies.Immediate, choice.Frequency);
    }

    [Fact]
    public void Stored_row_wins_over_the_event_default()
    {
        var stored = new[] { Row(NotificationCategories.Mention, NotificationChannels.Email, false) };
        Assert.False(PreferenceRules.Effective(NotificationCategories.Mention, NotificationChannels.Email, stored, Both).Enabled);
        Assert.True(PreferenceRules.Effective(NotificationCategories.Mention, NotificationChannels.InApp, stored, Both).Enabled);
    }

    [Fact]
    public void Without_a_row_the_event_defaults_apply()
    {
        Assert.True(PreferenceRules.Effective(NotificationCategories.Publication, NotificationChannels.Email, [], Both).Enabled);
        Assert.False(PreferenceRules.Effective(NotificationCategories.Publication, NotificationChannels.Email, [], [NotificationChannels.InApp]).Enabled);
    }

    [Fact]
    public void Frequency_only_shapes_email_in_app_is_always_immediate()
    {
        var digest = new ChannelChoice(true, Frequencies.Digest);
        Assert.Equal(Frequencies.Digest, PreferenceRules.FrequencyFor(NotificationChannels.Email, digest));
        Assert.Equal(Frequencies.Immediate, PreferenceRules.FrequencyFor(NotificationChannels.InApp, digest));
    }

    [Fact]
    public void Validate_flags_mandatory_off_disabled_channel_unknown_category_and_frequency()
    {
        var errors = PreferenceRules.Validate(
        [
            (NotificationCategories.Attestation, NotificationChannels.Email, false, Frequencies.Immediate),
            (NotificationCategories.Approval, NotificationChannels.InApp, true, Frequencies.Digest),
            (NotificationCategories.Publication, NotificationChannels.Sms, true, Frequencies.Immediate),
            ("nonsense", NotificationChannels.Email, true, Frequencies.Immediate),
            (NotificationCategories.Review, NotificationChannels.Email, true, "weekly"),
            (NotificationCategories.Mention, NotificationChannels.Email, false, Frequencies.Digest),
        ], Both);
        Assert.Equal(["mandatory_category"], errors["attestation.email"]);
        Assert.Equal(["mandatory_category"], errors["approval.inapp"]);
        Assert.Equal(["channel_disabled"], errors["publication.sms"]);
        Assert.Equal(["unknown_category"], errors["nonsense.email"]);
        Assert.Equal(["unknown_frequency"], errors["review.email"]);
        Assert.False(errors.ContainsKey("mention.email"));
    }
}

public sealed class PlaceholderTests
{
    [Fact]
    public void Find_lists_each_token_once_and_tolerates_spaces()
    {
        Assert.Equal(["document.title", "user.first_name"], Placeholders.Find("{{document.title}} {{ user.first_name }} {{document.title}}"));
        Assert.Empty(Placeholders.Find(null));
    }

    [Fact]
    public void Unknown_reports_tokens_the_event_does_not_have()
    {
        var allowed = NotificationEventCatalog.Get("document.published").Placeholders.ToList();
        Assert.Equal(["salary"], Placeholders.Unknown(["{{document.title}} {{salary}}", null, "{{version}}"], allowed));
    }

    [Fact]
    public void Html_rendering_encodes_values_so_a_title_cannot_inject_markup()
    {
        var html = Placeholders.RenderHtml("<p>{{document.title}}</p>", new Dictionary<string, string> { ["document.title"] = "<script>x</script> & co" });
        Assert.Equal("<p>&lt;script&gt;x&lt;/script&gt; &amp; co</p>", html);
    }

    [Fact]
    public void Missing_values_render_empty()
    {
        Assert.Equal("Hi  !", Placeholders.RenderText("Hi {{user.first_name}} !", new Dictionary<string, string>()));
    }
}

public sealed class TemplateMarkdownTests
{
    [Fact]
    public void Paragraphs_bold_lists_and_safe_links()
    {
        var html = TemplateMarkdown.ToHtml("Hello **Sara**,\n\n- one\n- two\n\n[Open](https://x.test/a) [bad](javascript:alert(1)) [p]({{deep_link}})");
        Assert.Contains("<p>Hello <strong>Sara</strong>,</p>", html);
        Assert.Contains("<ul><li>one</li><li>two</li></ul>", html);
        Assert.Contains("<a href=\"https://x.test/a\">Open</a>", html);
        Assert.Contains("<a href=\"{{deep_link}}\">p</a>", html);
        Assert.DoesNotContain("javascript:", html);
    }

    [Fact]
    public void Source_markup_is_encoded_before_formatting()
    {
        Assert.Contains("&lt;img src=x&gt;", TemplateMarkdown.ToHtml("<img src=x>"));
    }

    [Fact]
    public void Text_part_drops_markers_and_spells_out_links()
    {
        Assert.Equal("Hello Sara, see Open (https://x.test)", TemplateMarkdown.ToText("Hello **Sara**, see [Open](https://x.test)"));
    }
}

public sealed class TitleRuleTests
{
    private static readonly NotificationObjectInfo Info = new("Acceptable Use Policy", "سياسة الاستخدام المقبول", new Dictionary<string, string> { ["document.id"] = "POL-IT-0012" });

    [Fact]
    public void Visible_object_shows_its_title_in_each_language()
    {
        Assert.Equal(("Acceptable Use Policy", "سياسة الاستخدام المقبول"), TitleRule.For(Info, canSee: true));
    }

    [Fact]
    public void Hidden_or_missing_object_gets_the_generic_title()
    {
        Assert.Equal((TitleRule.GenericEn, TitleRule.GenericAr), TitleRule.For(Info, canSee: false));
        Assert.Equal((TitleRule.GenericEn, TitleRule.GenericAr), TitleRule.For(null, canSee: true));
    }

    [Fact]
    public void Missing_arabic_title_falls_back_to_english()
    {
        Assert.Equal(("Policy", "Policy"), TitleRule.For(new NotificationObjectInfo("Policy", "", new Dictionary<string, string>()), true));
    }
}

public sealed class DigestClockTests
{
    private static readonly TimeSpan Riyadh = TimeSpan.FromHours(3);

    // Saudi weekend: Friday and Saturday.
    private static bool Working(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday);

    [Fact]
    public void Before_eight_on_a_working_day_goes_out_today()
    {
        var sunday = new DateTimeOffset(2026, 12, 6, 7, 59, 0, Riyadh);
        Assert.Equal(new DateOnly(2026, 12, 6), DigestClock.SendDate(sunday, Working));
    }

    [Fact]
    public void After_eight_goes_out_the_next_working_day_skipping_the_weekend()
    {
        Assert.Equal(new DateOnly(2026, 12, 7), DigestClock.SendDate(new DateTimeOffset(2026, 12, 6, 8, 0, 0, Riyadh), Working));
        var thursdayEvening = new DateTimeOffset(2026, 12, 10, 18, 0, 0, Riyadh);
        Assert.Equal(new DateOnly(2026, 12, 13), DigestClock.SendDate(thursdayEvening, Working));
    }

    [Fact]
    public void Due_from_eight_on_the_scheduled_day()
    {
        var day = new DateOnly(2026, 12, 7);
        Assert.False(DigestClock.IsDue(day, new DateTimeOffset(2026, 12, 7, 7, 59, 0, Riyadh)));
        Assert.True(DigestClock.IsDue(day, new DateTimeOffset(2026, 12, 7, 8, 0, 0, Riyadh)));
        Assert.True(DigestClock.IsDue(day, new DateTimeOffset(2026, 12, 8, 1, 0, 0, Riyadh)));
    }
}

public sealed class EmailMaskTests
{
    [Theory]
    [InlineData("sara.alqahtani@nour.sa", "s***@nour.sa")]
    [InlineData("@nour.sa", "***")]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void Masks_the_local_part(string? email, string expected) => Assert.Equal(expected, EmailMask.Of(email));
}

public sealed class DeepLinkTests
{
    [Theory]
    [InlineData("approval", "WT-2291", "/approvals/WT-2291")]
    [InlineData("attestation", "a 1", "/acknowledgments?item=a%201")]
    [InlineData("campaign", "C-7", "/campaigns/C-7")]
    [InlineData("exception", "EXC-0044", "/exceptions/EXC-0044")]
    [InlineData("review", "R1", "/reviews?item=R1")]
    [InlineData("unknown", "x", "/tasks")]
    public void Default_paths_for_objects_without_a_source(string type, string id, string expected) =>
        Assert.Equal(expected, DeepLinkBuilder.DefaultPath(new Epms.Kernel.Notifications.NotificationObject(type, id)));
}

public sealed class CatalogueAndTemplateTests
{
    public static TheoryData<string> EventKeys => [.. NotificationEventCatalog.All.Select(e => e.Key)];

    [Fact]
    public void Catalogue_has_the_21_platform_events_with_common_placeholders()
    {
        Assert.True(NotificationEventCatalog.All.Count >= 21);
        foreach (var e in NotificationEventCatalog.All)
            Assert.All(NotificationEventCatalog.Common, p => Assert.Contains(p, e.Placeholders));
    }

    [Theory]
    [MemberData(nameof(EventKeys))]
    public void Every_event_has_bilingual_defaults_that_use_only_its_placeholders(string key)
    {
        var def = NotificationEventCatalog.Get(key);
        Assert.True(DefaultTemplates.Has(key));
        foreach (var channel in DefaultTemplates.Channels)
        {
            var t = DefaultTemplates.For(key, channel);
            Assert.False(string.IsNullOrWhiteSpace(t.SubjectEn));
            Assert.False(string.IsNullOrWhiteSpace(t.SubjectAr));
            Assert.Empty(Placeholders.Unknown([t.SubjectEn, t.SubjectAr, t.BodyEn, t.BodyAr], def.Placeholders.ToList()));
            TemplateService.Validate(def, t.SubjectEn, t.SubjectAr, channel == NotificationChannels.Email ? t.BodyEn : "x",
                channel == NotificationChannels.Email ? t.BodyAr : "x");
        }
    }

    [Fact]
    public void Mandatory_flag_follows_the_category()
    {
        Assert.True(NotificationEventCatalog.Get("attestation.assigned").Mandatory);
        Assert.True(NotificationEventCatalog.Get("workflow.task.assigned").Mandatory);
        Assert.False(NotificationEventCatalog.Get("document.published").Mandatory);
    }
}

public sealed class RendererTests
{
    private static readonly TenantLook Look = new("Nour Holding", "نور القابضة", "#0F766E", null);
    private static readonly NotificationEventDefinition Def = NotificationEventCatalog.Get("document.published");
    private static readonly NotificationObjectInfo Info = new("Acceptable Use Policy", "سياسة الاستخدام المقبول", new Dictionary<string, string> { ["document.id"] = "POL-IT-0012" });

    private static Dictionary<string, string> Values(string lang, bool canSee, IReadOnlyDictionary<string, string>? caller = null) =>
        MessageRenderer.Values(Def, new NotificationRecipient(Guid.NewGuid(), lang == "ar" ? "سارة القحطاني" : "Sara Al-Qahtani", "s@x.test", lang), lang, Look,
            "http://nour.localhost:5173/documents/POL-IT-0012", Info, canSee, caller);

    [Fact]
    public void Caller_cannot_override_reserved_values_or_add_foreign_ones()
    {
        var v = Values("en", canSee: true, new Dictionary<string, string> { ["document.title"] = "HACK", ["deep_link"] = "https://evil.test", ["version"] = "4.3", ["body"] = "secret" });
        Assert.Equal("Acceptable Use Policy", v["document.title"]);
        Assert.Equal("http://nour.localhost:5173/documents/POL-IT-0012", v["deep_link"]);
        Assert.Equal("4.3", v["version"]);
        Assert.False(v.ContainsKey("body"));
        Assert.Equal("Sara", v["user.first_name"]);
    }

    [Fact]
    public void Hidden_document_redacts_title_and_code()
    {
        var v = Values("en", canSee: false);
        Assert.Equal(TitleRule.GenericEn, v["document.title"]);
        Assert.Equal("", v["document.id"]);
    }

    [Fact]
    public void Arabic_email_is_rtl_in_almarai_with_tenant_name_and_link()
    {
        var m = MessageRenderer.Render(Def, DefaultTemplates.For(Def.Key, NotificationChannels.Email), "ar", Values("ar", true, new Dictionary<string, string> { ["version"] = "4.3" }), Look);
        Assert.Contains("dir=\"rtl\"", m.Html);
        Assert.Contains("Almarai", m.Html);
        Assert.Contains("نور القابضة", m.Html);
        Assert.Contains("سياسة الاستخدام المقبول", m.Subject);
        Assert.Contains("4.3", m.Subject);
        Assert.Contains("http://nour.localhost:5173/documents/POL-IT-0012", m.Text);
        Assert.DoesNotContain("padding-left", m.Html);
        Assert.DoesNotContain("margin-left", m.Html);
    }

    [Fact]
    public void Test_send_prefixes_the_subject()
    {
        var m = MessageRenderer.Render(Def, DefaultTemplates.For(Def.Key, NotificationChannels.Email), "en", Values("en", true), Look, isTest: true);
        Assert.StartsWith("[TEST] ", m.Subject);
        Assert.True(m.IsTest);
    }

    [Fact]
    public void Digest_lists_each_title_once_with_encoded_links()
    {
        var m = MessageRenderer.RenderDigest("en", Look, "Sara Al-Qahtani", [("A <b>", "https://x.test/1"), ("B", "https://x.test/2?a=1&b=2")], "https://x.test/notifications");
        Assert.Equal("Your daily digest: 2 notifications", m.Subject);
        Assert.Contains("A &lt;b&gt;", m.Html);
        Assert.Contains("https://x.test/2?a=1&amp;b=2", m.Html);
    }
}

public sealed class WebhookSignatureTests
{
    [Fact]
    public void Signature_is_hex_hmac_sha256_with_prefix()
    {
        // echo -n '{}' | openssl dgst -sha256 -hmac secret
        Assert.Equal("sha256=77325902caca812dc259733aacd046b73817372c777b8d95b402647474516e13", WebhookService.Sign("secret", "{}"));
        Assert.NotEqual(WebhookService.Sign("secret", "{}"), WebhookService.Sign("other", "{}"));
        Assert.Equal(WebhookService.Sign("secret", "{\"a\":1}"), WebhookService.Sign("secret", "{\"a\":1}"));
    }
}

/// <summary>FS-M07-1: every catalogued event has a readable name in both UI languages (the templates page shows ntf.ev.&lt;key&gt;).</summary>
public sealed class EventLabelTests
{
    private static string Locales([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "packages", "i18n", "src", "locales"));

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void Every_catalogue_event_has_a_label(string lang)
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Locales(), $"{lang}.json")));
        var missing = NotificationEventCatalog.All
            .Where(e => !json.RootElement.TryGetProperty($"ntf.ev.{e.Key}", out var v) || string.IsNullOrWhiteSpace(v.GetString()))
            .Select(e => e.Key).ToList();
        Assert.True(missing.Count == 0, $"{lang}: no label for {string.Join(", ", missing)}");
    }
}
