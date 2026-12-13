using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;
using Epms.Modules.Pub.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Application;

internal static class AudienceJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Write(IReadOnlyList<AudienceLine> lines) => JsonSerializer.Serialize(lines, Options);
    public static IReadOnlyList<AudienceLine> Read(string json) => JsonSerializer.Deserialize<List<AudienceLine>>(json, Options) ?? [];
    public static string Write(ReadProof p) => JsonSerializer.Serialize(p, Options);
    public static ReadProof ReadProof(string json) => JsonSerializer.Deserialize<ReadProof>(json, Options) ?? new ReadProof(false, null, false);
}

/// <summary>
/// IAudienceResolver over the user and org directories (M01, M02). The people are loaded once per scope (one lean query), then the rule is
/// evaluated in memory: at 25,000 people a preview is a few set operations.
/// </summary>
internal sealed class AudienceService(PubDbContext db, IUserDirectory users, IOrgDirectory org) : IAudienceResolver
{
    private IReadOnlyList<PersonFacts>? _people;

    public async Task<IReadOnlyList<PersonFacts>> PeopleAsync(CancellationToken ct) => _people ??= await users.PeopleAsync(null, ct);

    /// <summary>Unit expansion and group members for the values the lines name.</summary>
    public async Task<AudienceContext> ContextAsync(IReadOnlyList<AudienceLine> lines, CancellationToken ct)
    {
        var units = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in lines.Where(l => l.Attr == AudienceAttributes.OrgUnit && l.IncludeDescendants).SelectMany(l => l.Values).Distinct())
            units[code] = (await org.DescendantsAsync(code, ct)).Select(u => u.Code).Append(code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<Guid, IReadOnlySet<Guid>>();
        foreach (var g in lines.Where(l => l.Attr == AudienceAttributes.Group).SelectMany(l => l.Values).Select(v => Guid.TryParse(v, out var x) ? x : Guid.Empty)
                     .Where(x => x != Guid.Empty).Distinct())
            groups[g] = (await org.GroupMembersAsync(g, ct)).ToHashSet();
        return new AudienceContext(units, groups);
    }

    public async Task<AudienceResult> EvaluateAsync(IReadOnlyList<AudienceLine> lines, string classification, CancellationToken ct)
    {
        if (AudienceEvaluator.Check(lines, classification) is { } error) throw new EpmsProblemException(422, error);
        return AudienceEvaluator.Evaluate(lines, await PeopleAsync(ct), await ContextAsync(lines, ct));
    }

    public async Task<IReadOnlyList<Guid>> MembersAsync(IReadOnlyList<AudienceLine> lines, string classification, CancellationToken ct) =>
        (await EvaluateAsync(lines, classification, ct)).Members.ToList();

    public async Task<AudiencePreview> CountAsync(IReadOnlyList<AudienceLine> lines, string classification, CancellationToken ct)
    {
        var result = await EvaluateAsync(lines, classification, ct);
        var people = (await PeopleAsync(ct)).ToDictionary(p => p.Id);
        var names = (await org.UnitsAsync(ct)).ToDictionary(u => u.Code, StringComparer.OrdinalIgnoreCase);
        var byUnit = result.Members.GroupBy(id => people.TryGetValue(id, out var p) ? p.OrgUnitCode : null)
            .Select(g => g.Key is { } code && names.TryGetValue(code, out var u)
                ? new AudienceUnitCount(code, u.NameEn, u.NameAr, g.Count())
                : new AudienceUnitCount(g.Key, g.Key ?? "", g.Key ?? "", g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.UnitCode).ToList();
        return new AudiencePreview(result.Members.Count, result.Deltas.Select((d, i) => new AudienceDelta(i, d)).ToList(), byUnit);
    }

    public async Task<IReadOnlyList<Guid>> ResolveAsync(Guid ruleId, CancellationToken ct)
    {
        var rule = await db.AudienceRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == ruleId, ct) ?? throw new NotFoundException("audience_not_found");
        var lines = AudienceJson.Read(rule.Rules);
        return AudienceEvaluator.Evaluate(lines, await PeopleAsync(ct), await ContextAsync(lines, ct)).Members.ToList();
    }

    public async Task<bool> ContainsAsync(Guid ruleId, Guid userId, CancellationToken ct)
    {
        var rule = await db.AudienceRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == ruleId, ct);
        if (rule is null) return false;
        return await ContainsAsync(AudienceJson.Read(rule.Rules), userId, ct);
    }

    /// <summary>One person against the lines: their facts and their groups only (dynamic audiences re-evaluate joiners and movers this way).</summary>
    public async Task<bool> ContainsAsync(IReadOnlyList<AudienceLine> lines, Guid userId, CancellationToken ct)
    {
        var person = (await users.PeopleAsync([userId], ct)).FirstOrDefault();
        if (person is null) return false;
        var mine = (await org.GroupsOfUserAsync(userId, ct)).Select(g => g.Id).ToHashSet();
        var units = (await ContextAsync(lines.Where(l => l.Attr == AudienceAttributes.OrgUnit).ToList(), ct)).UnitWithDescendants;
        var groups = lines.Where(l => l.Attr == AudienceAttributes.Group).SelectMany(l => l.Values)
            .Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct()
            .ToDictionary(g => g, g => (IReadOnlySet<Guid>)(mine.Contains(g) ? new HashSet<Guid> { userId } : new HashSet<Guid>()));
        return AudienceEvaluator.Contains(lines, person, new AudienceContext(units, groups));
    }
}
