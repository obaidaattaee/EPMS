namespace Epms.Modules.Cmp.Domain;

public sealed record CoverageControl(Guid Id, Guid FrameworkId, Guid DomainId, bool Active);
public sealed record CoverageMapping(Guid ControlId, Guid DocumentId, string Coverage);
public sealed record CoverageEquivalence(Guid A, Guid B);

/// <summary>A control's level: full, partial or none, and whether it is only covered through an equivalent control (CMP-05).</summary>
public sealed record ControlCoverage(string Level, bool ViaEquivalence, bool Pending)
{
    public bool Covered => Level != CoverageLevels.None;
}

public sealed record DomainCoverage(Guid DomainId, int Controls, int Mapped);
public sealed record FrameworkCoverage(Guid FrameworkId, int Controls, int Mapped, int Full, int Partial, IReadOnlyList<DomainCoverage> Domains)
{
    public int Pct => Controls == 0 ? 0 : (int)Math.Round(Mapped * 100.0 / Controls, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The coverage rules (M15 §5), in one pure function so the UI, M17 and the tests agree:
/// a control is covered when at least one mapping points at a document whose current version is Published (approved-not-published is
/// "pending"); its level is the best of those mappings (any full → Full, else Partial); with <c>countEquivalence</c>, a control with no
/// qualifying mapping of its own takes the level of a covered equivalent control and is marked "via equivalence". Removed controls
/// (<c>Active = false</c>) are left out of every count.
/// </summary>
public static class CoverageCalculator
{
    public static IReadOnlyDictionary<Guid, ControlCoverage> Levels(IReadOnlyCollection<CoverageControl> controls, IEnumerable<CoverageMapping> mappings,
        IReadOnlySet<Guid> publishedDocuments, IReadOnlySet<Guid> pendingDocuments, IEnumerable<CoverageEquivalence> equivalences, bool countEquivalence)
    {
        var own = new Dictionary<Guid, string>();
        var pending = new HashSet<Guid>();
        foreach (var m in mappings)
        {
            if (publishedDocuments.Contains(m.DocumentId))
            {
                own[m.ControlId] = m.Coverage == CoverageLevels.Full || own.GetValueOrDefault(m.ControlId) == CoverageLevels.Full
                    ? CoverageLevels.Full : CoverageLevels.Partial;
            }
            else if (pendingDocuments.Contains(m.DocumentId)) pending.Add(m.ControlId);
        }

        var result = new Dictionary<Guid, ControlCoverage>(controls.Count);
        foreach (var c in controls)
            result[c.Id] = own.TryGetValue(c.Id, out var lvl) ? new ControlCoverage(lvl, false, false)
                : new ControlCoverage(CoverageLevels.None, false, pending.Contains(c.Id));

        if (countEquivalence)
        {
            // One hop only: equivalence links controls that each satisfy the other, not chains of them.
            foreach (var e in equivalences)
            {
                Borrow(e.A, e.B);
                Borrow(e.B, e.A);
            }
        }
        return result;

        void Borrow(Guid to, Guid from)
        {
            if (!result.TryGetValue(to, out var target) || !own.TryGetValue(from, out var lvl)) return;
            if (target.Covered && !target.ViaEquivalence) return; // its own mapping always wins
            // Two equivalents can both lend a level: keep the best.
            if (target.ViaEquivalence && (target.Level == CoverageLevels.Full || lvl != CoverageLevels.Full)) return;
            result[to] = new ControlCoverage(lvl, true, target.Pending);
        }
    }

    public static FrameworkCoverage Framework(Guid frameworkId, IEnumerable<CoverageControl> controls, IReadOnlyDictionary<Guid, ControlCoverage> levels,
        IReadOnlyList<Guid> domainOrder)
    {
        var active = controls.Where(c => c.FrameworkId == frameworkId && c.Active).ToList();
        var full = 0; var partial = 0;
        foreach (var c in active)
        {
            var l = levels.TryGetValue(c.Id, out var v) ? v.Level : CoverageLevels.None;
            if (l == CoverageLevels.Full) full++;
            else if (l == CoverageLevels.Partial) partial++;
        }
        var byDomain = active.GroupBy(c => c.DomainId).ToDictionary(g => g.Key, g => (Controls: g.Count(),
            Mapped: g.Count(c => levels.TryGetValue(c.Id, out var v) && v.Covered)));
        var domains = domainOrder.Select(d => byDomain.TryGetValue(d, out var x) ? new DomainCoverage(d, x.Controls, x.Mapped) : new DomainCoverage(d, 0, 0)).ToList();
        return new FrameworkCoverage(frameworkId, active.Count, full + partial, full, partial, domains);
    }

    public static int Pct(int mapped, int controls) => controls == 0 ? 0 : (int)Math.Round(mapped * 100.0 / controls, MidpointRounding.AwayFromZero);
}
