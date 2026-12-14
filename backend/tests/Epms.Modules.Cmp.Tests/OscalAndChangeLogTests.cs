using System.Text;
using Epms.Modules.Cmp.Domain;

namespace Epms.Modules.Cmp.Tests;

public class OscalParserTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "frameworks", name);

    [Fact]
    public void Reads_a_json_catalog_with_groups_labels_nested_prose_and_enhancements()
    {
        var cat = OscalParser.Parse(File.ReadAllBytes(Fixture("cloud-controls.oscal.json")));
        Assert.Equal("Cloud Controls (sample)", cat.Title);
        Assert.Equal("2.0", cat.Version);
        Assert.Equal(["AC-1", "AC-2", "AC-2(1)", "IR-1", "GEN-1"], cat.Controls.Select(c => c.Code));
        var ac1 = cat.Controls[0];
        Assert.Equal("Access Control", ac1.Domain);
        Assert.Equal("Access control policy", ac1.TitleEn);
        Assert.Equal("Develop an access control policy. Review it every year.", ac1.TextEn);
        Assert.Equal("Access Control", cat.Controls[2].Domain); // enhancement keeps its parent's group
        Assert.Equal("General", cat.Controls[4].Domain);        // loose control
        Assert.Null(cat.Controls[3].TextEn);
    }

    [Fact]
    public void Reads_an_xml_catalog()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <catalog xmlns="http://csrc.nist.gov/ns/oscal/1.0" uuid="x">
              <metadata><title>XML sample</title><version>1.1</version></metadata>
              <group id="ac"><title>Access</title>
                <control id="ac-1"><title>Policy</title><part name="statement"><p>Have a policy.</p><part name="item"><p>Approve it.</p></part></part></control>
              </group>
            </catalog>
            """;
        var cat = OscalParser.Parse(Encoding.UTF8.GetBytes(xml));
        Assert.Equal("XML sample", cat.Title);
        Assert.Equal("1.1", cat.Version);
        var c = Assert.Single(cat.Controls);
        Assert.Equal(("AC-1", "Access", "Policy", "Have a policy. Approve it."), (c.Code, c.Domain, c.TitleEn, c.TextEn));
    }

    [Fact]
    public void A_file_that_is_not_a_catalog_is_rejected()
    {
        Assert.Throws<FormatException>(() => OscalParser.Parse(Encoding.UTF8.GetBytes("""{"profile":{}}""")));
        Assert.Throws<FormatException>(() => OscalParser.Parse(Encoding.UTF8.GetBytes("<profile/>")));
        Assert.ThrowsAny<Exception>(() => OscalParser.Parse(File.ReadAllBytes(Fixture("broken.oscal.json"))));
    }
}

public class ChangeLogTests
{
    private static ControlSnapshot S(string code, string title, string domain = "gov", string? text = null) => new(code, domain, title, null, text, null);

    [Fact]
    public void Diff_lists_added_changed_and_removed_by_code()
    {
        var changes = ChangeLog.Diff(
            [S("C-1", "Policy"), S("C-2", "MFA"), S("C-3", "Dial-up")],
            [S("C-1", "Policy"), S("c-2", "MFA for remote access"), S("C-4", "Cloud")]);
        Assert.Equal([("changed", "c-2"), ("added", "C-4"), ("removed", "C-3")], changes.Select(c => (c.Change, c.Code)));
        var changed = changes[0];
        Assert.Equal(["titleEn"], changed.Diff.Keys);
        Assert.Equal(new object?[] { "MFA", "MFA for remote access" }, changed.Diff["titleEn"]);
    }

    [Fact]
    public void Whitespace_only_edits_are_not_changes_but_domain_moves_are()
    {
        var changes = ChangeLog.Diff([S("C-1", "Policy  text", text: " ")], [S("C-1", " Policy text ", text: null)]);
        Assert.Empty(changes);
        var moved = Assert.Single(ChangeLog.Diff([S("C-1", "P")], [S("C-1", "P", domain: "ops")]));
        Assert.Equal(["domain"], moved.Diff.Keys);
    }
}
