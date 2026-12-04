namespace Epms.Modules.Iam.Domain;

/// <summary>Effective permissions: the union over roles, keeping the broadest scope (M01 §5.2).</summary>
public static class PermissionMath
{
    /// <summary>All &gt; Team / Audience / Assigned (and the other named scopes) &gt; Own.</summary>
    public static int Rank(string scope) => scope switch
    {
        "all" => 3,
        "own" => 1,
        _ => 2,
    };

    public static IReadOnlySet<string> Broadest(IEnumerable<string> scopes)
    {
        var list = scopes.Distinct().ToList();
        if (list.Count == 0) return new HashSet<string>();
        var max = list.Max(Rank);
        return list.Where(s => Rank(s) == max).ToHashSet();
    }

    /// <summary>Union of role grants (permission → scope per role) into permission → broadest scopes.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Union(IEnumerable<IReadOnlyDictionary<string, string>> roles) =>
        roles.SelectMany(r => r)
            .GroupBy(kv => kv.Key, kv => kv.Value)
            .ToDictionary(g => g.Key, g => Broadest(g));

    /// <summary>True when every grant of <paramref name="role"/> is covered by <paramref name="holder"/>'s effective permissions.</summary>
    public static bool Covers(IReadOnlyDictionary<string, IReadOnlySet<string>> holder, IReadOnlyDictionary<string, string> role) =>
        role.All(g => holder.TryGetValue(g.Key, out var scopes) &&
                      (scopes.Contains(g.Value) || scopes.Contains("all") || scopes.Max(Rank) > Rank(g.Value)));
}
