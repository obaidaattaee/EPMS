using Epms.Kernel.Data;

namespace Epms.Modules.Iam.Domain;

/// <summary>
/// A tenant-editable bundle of permissions (IAM-04). Seed templates (SRS §10) are copied in as ordinary roles that
/// remember their template so they can be reset. Nothing in code checks a role's key (SDC-23).
/// </summary>
public sealed class Role : ITenantOwned
{
    private Role() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Key { get; private set; } = "";
    public string NameEn { get; private set; } = "";
    public string NameAr { get; private set; } = "";
    public string? DescriptionEn { get; private set; }
    public string? DescriptionAr { get; private set; }
    public string? TemplateKey { get; private set; }
    public int? TemplateVersion { get; private set; }
    public Guid? ClonedFrom { get; private set; }
    public int SortOrder { get; private set; }
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public List<RolePermission> Permissions { get; private set; } = [];

    public IReadOnlyDictionary<string, string> Grants => Permissions.ToDictionary(p => p.PermissionKey, p => p.Scope);

    public static Role Create(string key, string nameEn, string nameAr, string? descEn, string? descAr,
        IReadOnlyDictionary<string, string> grants, DateTimeOffset now, string? templateKey = null, int? templateVersion = null,
        Guid? clonedFrom = null, int sortOrder = 100)
    {
        var r = new Role
        {
            Id = Guid.CreateVersion7(),
            Key = key,
            NameEn = nameEn.Trim(),
            NameAr = nameAr.Trim(),
            DescriptionEn = descEn,
            DescriptionAr = descAr,
            TemplateKey = templateKey,
            TemplateVersion = templateVersion,
            ClonedFrom = clonedFrom,
            SortOrder = sortOrder,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        r.ReplaceGrants(grants);
        return r;
    }

    public bool Rename(string nameEn, string nameAr, string? descEn, string? descAr, DateTimeOffset now)
    {
        if (NameEn == nameEn.Trim() && NameAr == nameAr.Trim() && DescriptionEn == descEn && DescriptionAr == descAr) return false;
        (NameEn, NameAr, DescriptionEn, DescriptionAr) = (nameEn.Trim(), nameAr.Trim(), descEn, descAr);
        Touch(now);
        return true;
    }

    /// <summary>Replaces the grants. Returns false when nothing changed.</summary>
    public bool SetGrants(IReadOnlyDictionary<string, string> grants, DateTimeOffset now)
    {
        var current = Grants;
        if (current.Count == grants.Count && current.All(kv => grants.TryGetValue(kv.Key, out var s) && s == kv.Value)) return false;
        ReplaceGrants(grants);
        Touch(now);
        return true;
    }

    /// <summary>
    /// Brings a template-based role up to <paramref name="templateVersion"/> by adding the grants the template gained (additive only:
    /// existing grants and their scopes stay as the tenant set them). Returns the grants actually added.
    /// </summary>
    public IReadOnlyDictionary<string, string> UpgradeTemplate(IReadOnlyDictionary<string, string> added, int templateVersion, DateTimeOffset now)
    {
        var applied = new Dictionary<string, string>();
        foreach (var (key, scope) in added)
            if (Permissions.All(p => p.PermissionKey != key))
            {
                Permissions.Add(new RolePermission { RoleId = Id, PermissionKey = key, Scope = scope });
                applied[key] = scope;
            }
        TemplateVersion = templateVersion;
        Touch(now);
        return applied;
    }

    /// <summary>Reset to template: the role now matches the current template version.</summary>
    public void MarkTemplateVersion(int templateVersion) => TemplateVersion = templateVersion;

    private void ReplaceGrants(IReadOnlyDictionary<string, string> grants)
    {
        Permissions.RemoveAll(p => !grants.ContainsKey(p.PermissionKey));
        foreach (var (key, scope) in grants)
        {
            var existing = Permissions.FirstOrDefault(p => p.PermissionKey == key);
            if (existing is null) Permissions.Add(new RolePermission { RoleId = Id, PermissionKey = key, Scope = scope });
            else existing.Scope = scope;
        }
    }

    private void Touch(DateTimeOffset now) { UpdatedAt = now; Version++; }
}

public sealed class RolePermission : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid RoleId { get; set; }
    public string PermissionKey { get; set; } = "";
    public string Scope { get; set; } = "all";
}
