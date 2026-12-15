using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Modules.Loc.Application;

namespace Epms.Modules.Loc.Tests;

/// <summary>G-M06-2: translated clauses keep bold, links and footnotes; anything outside the inline model is refused or dropped.</summary>
public class InlineContentTests
{
    [Fact]
    public void Marks_links_and_footnotes_are_kept()
    {
        var input = JsonNode.Parse("""
            [{"type":"text","text":"يجب ","marks":[{"type":"bold"}]},
             {"type":"text","text":"السياسة","marks":[{"type":"link","attrs":{"href":"https://example.com/p","target":"_blank"}},{"type":"comment","attrs":{"threadId":"x"}}]},
             {"type":"footnote","attrs":{"text":" ملاحظة "}},
             {"type":"hardBreak"}]
            """)!.AsArray();
        var output = InlineContent.Sanitize(input);
        Assert.Equal("""[{"type":"text","text":"يجب ","marks":[{"type":"bold"}]},{"type":"text","text":"السياسة","marks":[{"type":"link","attrs":{"href":"https://example.com/p"}}]},{"type":"footnote","attrs":{"text":"ملاحظة"}},{"type":"hardBreak"}]""",
            output.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public void Unsafe_links_lose_the_mark_and_unknown_nodes_are_refused()
    {
        var js = InlineContent.Sanitize(JsonNode.Parse("""[{"type":"text","text":"x","marks":[{"type":"link","attrs":{"href":"javascript:alert(1)"}}]}]""")!.AsArray());
        Assert.Null(js[0]!["marks"]);
        Assert.Throws<ValidationFailedException>(() => InlineContent.Sanitize(JsonNode.Parse("""[{"type":"image","attrs":{"src":"x"}}]""")!.AsArray()));
        Assert.Throws<ValidationFailedException>(() => InlineContent.Sanitize(JsonNode.Parse("""["text"]""")!.AsArray()));
    }

    [Fact]
    public void Whitespace_only_is_untranslated()
    {
        Assert.Empty(InlineContent.Sanitize(JsonNode.Parse("""[{"type":"text","text":"  "},{"type":"hardBreak"}]""")!.AsArray()));
    }

    [Fact]
    public void Inline_content_is_read_by_stable_key()
    {
        var doc = JsonNode.Parse("""
            {"type":"doc","content":[{"type":"section","attrs":{"stableKey":"s1"},"content":[
              {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"الغرض"}]},
              {"type":"clause","attrs":{"stableKey":"c1"},"content":[{"type":"text","text":"نص","marks":[{"type":"italic"}]}]}]}]}
            """)!.AsObject();
        var map = InlineContent.ByKey(doc);
        Assert.Equal("الغرض", (string?)map["s1"][0]!["text"]);
        Assert.Equal("italic", (string?)map["c1"][0]!["marks"]![0]!["type"]);
    }
}
