using Epms.Modules.Cmp.Domain;

namespace Epms.Modules.Cmp.Tests;

public class CoverageCalculatorTests
{
    private static readonly Guid Fw = Guid.NewGuid(), Fw2 = Guid.NewGuid(), D1 = Guid.NewGuid(), D2 = Guid.NewGuid();
    private static readonly Guid DocPub = Guid.NewGuid(), DocPub2 = Guid.NewGuid(), DocPending = Guid.NewGuid(), DocDraft = Guid.NewGuid();
    private static readonly HashSet<Guid> Published = [DocPub, DocPub2];
    private static readonly HashSet<Guid> Pending = [DocPending];

    private static CoverageControl Ctl(Guid? fw = null, Guid? domain = null, bool active = true) => new(Guid.NewGuid(), fw ?? Fw, domain ?? D1, active);

    [Fact]
    public void Control_with_a_published_full_mapping_is_full()
    {
        var c = Ctl();
        var l = CoverageCalculator.Levels([c], [new(c.Id, DocPub, CoverageLevels.Full)], Published, Pending, [], true);
        Assert.Equal(CoverageLevels.Full, l[c.Id].Level);
        Assert.False(l[c.Id].ViaEquivalence);
    }

    [Fact]
    public void Best_mapping_wins_whatever_the_order()
    {
        var c = Ctl();
        var l = CoverageCalculator.Levels([c], [new(c.Id, DocPub, CoverageLevels.Partial), new(c.Id, DocPub2, CoverageLevels.Full), new(c.Id, DocPub, CoverageLevels.Partial)],
            Published, Pending, [], true);
        Assert.Equal(CoverageLevels.Full, l[c.Id].Level);
    }

    [Fact]
    public void Only_partial_mappings_give_partial()
    {
        var c = Ctl();
        var l = CoverageCalculator.Levels([c], [new(c.Id, DocPub, CoverageLevels.Partial)], Published, Pending, [], true);
        Assert.Equal(CoverageLevels.Partial, l[c.Id].Level);
    }

    [Fact]
    public void Draft_mapping_does_not_count_and_approved_unpublished_is_pending()
    {
        var a = Ctl(); var b = Ctl();
        var l = CoverageCalculator.Levels([a, b], [new(a.Id, DocDraft, CoverageLevels.Full), new(b.Id, DocPending, CoverageLevels.Full)], Published, Pending, [], true);
        Assert.Equal(new ControlCoverage(CoverageLevels.None, false, false), l[a.Id]);
        Assert.Equal(new ControlCoverage(CoverageLevels.None, false, true), l[b.Id]);
    }

    [Fact]
    public void Equivalence_lends_coverage_one_hop_only_and_both_ways()
    {
        var a = Ctl(); var b = Ctl(Fw2); var c = Ctl();
        var eq = new[] { new CoverageEquivalence(a.Id, b.Id), new CoverageEquivalence(b.Id, c.Id) };
        var l = CoverageCalculator.Levels([a, b, c], [new(a.Id, DocPub, CoverageLevels.Partial)], Published, Pending, eq, true);
        Assert.Equal(new ControlCoverage(CoverageLevels.Partial, true, false), l[b.Id]);
        Assert.Equal(CoverageLevels.None, l[c.Id].Level); // a → b → c is a chain: not followed

        var reverse = CoverageCalculator.Levels([a, b], [new(b.Id, DocPub, CoverageLevels.Full)], Published, Pending, [new(a.Id, b.Id)], true);
        Assert.Equal(new ControlCoverage(CoverageLevels.Full, true, false), reverse[a.Id]);
    }

    [Fact]
    public void Equivalence_is_ignored_when_the_tenant_turns_it_off()
    {
        var a = Ctl(); var b = Ctl(Fw2);
        var l = CoverageCalculator.Levels([a, b], [new(a.Id, DocPub, CoverageLevels.Full)], Published, Pending, [new(a.Id, b.Id)], false);
        Assert.Equal(CoverageLevels.None, l[b.Id].Level);
    }

    [Fact]
    public void Own_mapping_beats_a_borrowed_level_and_best_equivalent_is_kept()
    {
        var a = Ctl(); var b = Ctl(Fw2); var c = Ctl(Fw2);
        var l = CoverageCalculator.Levels([a, b, c], [new(a.Id, DocPub, CoverageLevels.Partial), new(b.Id, DocPub, CoverageLevels.Partial), new(c.Id, DocPub2, CoverageLevels.Full)],
            Published, Pending, [new(a.Id, b.Id), new(a.Id, c.Id)], true);
        Assert.Equal(new ControlCoverage(CoverageLevels.Partial, false, false), l[a.Id]);

        var d = Ctl();
        var best = CoverageCalculator.Levels([d, b, c], [new(b.Id, DocPub, CoverageLevels.Partial), new(c.Id, DocPub2, CoverageLevels.Full)],
            Published, Pending, [new(d.Id, b.Id), new(d.Id, c.Id)], true);
        Assert.Equal(CoverageLevels.Full, best[d.Id].Level);
        var other = CoverageCalculator.Levels([d, b, c], [new(b.Id, DocPub, CoverageLevels.Partial), new(c.Id, DocPub2, CoverageLevels.Full)],
            Published, Pending, [new(d.Id, c.Id), new(d.Id, b.Id)], true);
        Assert.Equal(CoverageLevels.Full, other[d.Id].Level);
    }

    [Fact]
    public void Framework_rollup_counts_only_active_controls_per_domain()
    {
        var a = Ctl(domain: D1); var b = Ctl(domain: D1); var c = Ctl(domain: D2); var removed = Ctl(domain: D2, active: false); var other = Ctl(Fw2);
        var all = new[] { a, b, c, removed, other };
        var l = CoverageCalculator.Levels(all, [new(a.Id, DocPub, CoverageLevels.Full), new(c.Id, DocPub, CoverageLevels.Partial), new(removed.Id, DocPub, CoverageLevels.Full)],
            Published, Pending, [], true);
        var fw = CoverageCalculator.Framework(Fw, all, l, [D1, D2]);
        Assert.Equal(3, fw.Controls);
        Assert.Equal(2, fw.Mapped);
        Assert.Equal(1, fw.Full);
        Assert.Equal(1, fw.Partial);
        Assert.Equal(67, fw.Pct);
        Assert.Equal([new DomainCoverage(D1, 2, 1), new DomainCoverage(D2, 1, 1)], fw.Domains);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 2, 50)]
    [InlineData(39, 54, 72)]
    [InlineData(1, 8, 13)] // 12.5 rounds away from zero
    [InlineData(5, 5, 100)]
    public void Pct_rounds_half_away_from_zero(int mapped, int controls, int pct) => Assert.Equal(pct, CoverageCalculator.Pct(mapped, controls));
}
