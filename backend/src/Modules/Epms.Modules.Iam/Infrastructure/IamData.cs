using System.Text.Json;
using Epms.Modules.Iam.Contracts;

namespace Epms.Modules.Iam.Infrastructure;

/// <summary>Template metadata and defaults from packages/permissions/role-templates.json (seed data, not code).</summary>
public sealed class TemplateData
{
    public sealed record Meta(string NameEn, string NameAr, string DescriptionEn, string DescriptionAr, int Order);
    /// <summary>Grants templates gained at <paramref name="Version"/> (packages/permissions/template-upgrades.json).</summary>
    public sealed record Upgrade(int Version, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Grants);

    public required int Version { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Templates { get; init; }
    public required IReadOnlyDictionary<string, Meta> Metas { get; init; }
    /// <summary>Template used for just-in-time SSO users without a group mapping.</summary>
    public required string JitTemplate { get; init; }
    /// <summary>Template used for invited external users.</summary>
    public required string ExternalTemplate { get; init; }
    /// <summary>Template every user holds by default (hidden from role chips in the Users table).</summary>
    public required string BaselineTemplate { get; init; }
    /// <summary>Additive template changes since version 1, oldest first.</summary>
    public IReadOnlyList<Upgrade> Upgrades { get; init; } = [];

    /// <summary>
    /// The grants a role made from <paramref name="templateKey"/> at <paramref name="roleVersion"/> gained since then, minus keys the role
    /// already holds (the tenant's scope wins; nothing is ever removed). Only keys introduced by upgrade entries newer than the role's version
    /// are candidates, so a key that existed at the role's version and was removed by an admin is never re-added. Empty when the role is
    /// current or its version is unknown.
    /// </summary>
    public IReadOnlyDictionary<string, string> MissingGrants(string templateKey, int? roleVersion, IReadOnlyDictionary<string, string> held)
    {
        // Unknown version: we can't tell which keys an admin removed, so nothing is added (never "from 0", which would re-grant everything).
        if (roleVersion is not { } from) return new Dictionary<string, string>();
        var add = new Dictionary<string, string>();
        foreach (var u in Upgrades.Where(u => u.Version > from && u.Version <= Version).OrderBy(u => u.Version))
            if (u.Grants.TryGetValue(templateKey, out var g))
                foreach (var (key, scope) in g)
                    if (!held.ContainsKey(key)) add[key] = scope;
        return add;
    }

    public static TemplateData Load()
    {
        using var s = typeof(TemplateData).Assembly.GetManifestResourceStream("Epms.Modules.Iam.role-templates.json")!;
        using var doc = JsonDocument.Parse(s);
        var root = doc.RootElement;
        var defaults = root.GetProperty("defaults");
        using var us = typeof(TemplateData).Assembly.GetManifestResourceStream("Epms.Modules.Iam.template-upgrades.json")!;
        using var udoc = JsonDocument.Parse(us);
        var upgrades = udoc.RootElement.GetProperty("upgrades").EnumerateArray().Select(u => new Upgrade(u.GetProperty("version").GetInt32(),
            u.GetProperty("grants").EnumerateObject().ToDictionary(t => t.Name,
                t => (IReadOnlyDictionary<string, string>)t.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!))))
            .OrderBy(u => u.Version).ToList();
        return new TemplateData
        {
            Version = root.GetProperty("templateVersion").GetInt32(),
            Templates = root.GetProperty("templates").EnumerateObject().ToDictionary(t => t.Name,
                t => (IReadOnlyDictionary<string, string>)t.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)),
            Metas = root.GetProperty("templateMeta").EnumerateObject().ToDictionary(t => t.Name, t => new Meta(
                t.Value.GetProperty("nameEn").GetString()!, t.Value.GetProperty("nameAr").GetString()!,
                t.Value.GetProperty("descriptionEn").GetString()!, t.Value.GetProperty("descriptionAr").GetString()!,
                t.Value.GetProperty("order").GetInt32())),
            JitTemplate = defaults.GetProperty("jitTemplate").GetString()!,
            ExternalTemplate = defaults.GetProperty("externalTemplate").GetString()!,
            BaselineTemplate = defaults.GetProperty("baselineTemplate").GetString()!,
            Upgrades = upgrades,
        };
    }
}

/// <summary>The permission catalogue (packages/permissions/catalogue.json).</summary>
internal sealed class PermissionCatalogue : IPermissionCatalogue
{
    private readonly Dictionary<string, CataloguePermission> _byKey;

    public IReadOnlyList<CatalogueGroup> Groups { get; }
    public IReadOnlyList<CataloguePermission> Permissions { get; }
    public IReadOnlyDictionary<string, (string En, string Ar)> ScopeLabels { get; }

    public PermissionCatalogue()
    {
        using var s = typeof(PermissionCatalogue).Assembly.GetManifestResourceStream("Epms.Modules.Iam.catalogue.json")!;
        using var doc = JsonDocument.Parse(s);
        var root = doc.RootElement;
        static (string, string) Pair(JsonElement e) => (e[0].GetString()!, e[1].GetString()!);
        Groups = root.GetProperty("groups").EnumerateArray()
            .Select(g => { var (en, ar) = Pair(g.GetProperty("label")); return new CatalogueGroup(g.GetProperty("key").GetString()!, en, ar); }).ToList();
        Permissions = root.GetProperty("permissions").EnumerateArray().Select(p =>
        {
            var (le, la) = Pair(p.GetProperty("label"));
            var (de, da) = Pair(p.GetProperty("description"));
            return new CataloguePermission(p.GetProperty("key").GetString()!, p.GetProperty("group").GetString()!, le, la, de, da,
                p.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()!).ToList());
        }).ToList();
        ScopeLabels = root.GetProperty("scopeLabels").EnumerateObject().ToDictionary(x => x.Name, x => Pair(x.Value));
        _byKey = Permissions.ToDictionary(p => p.Key);
    }

    public CataloguePermission? Find(string key) => _byKey.GetValueOrDefault(key);
    public bool Allows(string key, string scope) => _byKey.TryGetValue(key, out var p) && p.Scopes.Contains(scope);
}
