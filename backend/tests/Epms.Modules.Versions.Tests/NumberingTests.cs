using Epms.Kernel.Api;
using Epms.Modules.Versions.Domain;

namespace Epms.Modules.Versions.Tests;

public class NumberingTests
{
    [Fact]
    public void First_version_is_1_0_and_a_minor_first_version_is_refused()
    {
        Assert.Equal((1, 0), VersionNumbering.Next(ChangeClasses.Major, null));
        var e = Assert.Throws<EpmsProblemException>(() => VersionNumbering.Next(ChangeClasses.Minor, null));
        Assert.Equal(422, e.Status);
        Assert.Equal("first_version_must_be_major", e.Code);
    }

    [Theory]
    [InlineData("major", 3, 1, 4, 0)]
    [InlineData("minor", 3, 1, 3, 2)]
    [InlineData("minor", 1, 0, 1, 1)]
    [InlineData("major", 9, 9, 10, 0)]
    public void Later_versions_count_from_the_base_published_version(string cls, int bMaj, int bMin, int maj, int min) =>
        Assert.Equal((maj, min), VersionNumbering.Next(cls, (bMaj, bMin)));

    [Fact]
    public void Resubmitting_with_another_class_recomputes_from_the_same_base()
    {
        // v3.1 in force: submitted as minor (3.2), returned, resubmitted as major → 4.0, not 3.3 or 5.0.
        Assert.Equal((3, 2), VersionNumbering.Next(ChangeClasses.Minor, (3, 1)));
        Assert.Equal((4, 0), VersionNumbering.Next(ChangeClasses.Major, (3, 1)));
    }

    [Theory]
    [InlineData(null, "0.1")]
    [InlineData("3.1", "4.0")]
    [InlineData("v2.0", "3.0")]
    [InlineData("0.3", "0.4")]
    public void Provisional_labels(string? current, string expected) => Assert.Equal(expected, ProvisionalLabels.Next(current));

    [Fact]
    public void Never_published_drafts_show_0_n_by_submit_count()
    {
        Assert.Equal("v0.1 draft", ProvisionalLabels.NeverPublished(0));
        Assert.Equal("v0.3 draft", ProvisionalLabels.NeverPublished(2));
    }

    [Theory]
    [InlineData("3.1", 3, 1)]
    [InlineData("v4.0", 4, 0)]
    [InlineData("2", 2, 0)]
    public void Labels_parse(string label, int maj, int min) => Assert.Equal((maj, min), VersionNumbering.Parse(label));

    [Theory]
    [InlineData("0.3")]
    [InlineData("")]
    [InlineData("draft")]
    public void Unnumbered_labels_do_not_parse(string label) => Assert.Null(VersionNumbering.Parse(label));
}

public class TransitionTests
{
    private static readonly string[] All = ["draft", "in_review", "approved", "published", "superseded", "retired", "archived"];
    private static readonly HashSet<(string, string)> Allowed =
    [
        ("draft", "in_review"), ("in_review", "draft"), ("in_review", "approved"), ("approved", "published"), ("approved", "draft"),
        ("published", "superseded"), ("published", "retired"), ("superseded", "archived"), ("retired", "archived"),
    ];

    public static TheoryData<string, string> Pairs()
    {
        var d = new TheoryData<string, string>();
        foreach (var a in All) foreach (var b in All) if (a != b) d.Add(a, b);
        return d;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Guard_table_matches_the_state_machine(string from, string to) =>
        Assert.Equal(Allowed.Contains((from, to)), VersionStatuses.CanMove(from, to));

    [Theory]
    [InlineData("draft", false)]
    [InlineData("in_review", false)]
    [InlineData("approved", true)]
    [InlineData("published", true)]
    [InlineData("superseded", true)]
    [InlineData("retired", true)]
    [InlineData("archived", true)]
    public void Frozen_statuses(string status, bool frozen) => Assert.Equal(frozen, VersionStatuses.IsFrozen(status));
}
