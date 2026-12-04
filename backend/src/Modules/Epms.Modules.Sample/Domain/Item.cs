using Epms.Kernel.Data;

namespace Epms.Modules.Sample.Domain;

/// <summary>Hello-world aggregate. Pure C#: no EF, HTTP or other module references (doc 12 §3.1).</summary>
public sealed class Item : ITenantOwned
{
    public const int CodeMax = 40;
    public const int NameMax = 200;
    public const int DescriptionMax = 2000;

    private Item() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string? Description { get; private set; }
    public Guid? FileId { get; private set; }
    public long Version { get; private set; }
    public string? CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static Item Create(string code, string name, string? description, Guid? fileId, string? createdBy, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        Code = NormalizeCode(code),
        Name = name.Trim(),
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
        FileId = fileId,
        Version = 1,
        CreatedBy = createdBy,
        CreatedAt = now,
        UpdatedAt = now,
    };

    /// <summary>Applies changes; returns false when nothing changed (so no version bump or audit).</summary>
    public bool Update(string name, string? description, DateTimeOffset now)
    {
        var d = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (Name == name.Trim() && Description == d) return false;
        (Name, Description, UpdatedAt) = (name.Trim(), d, now);
        Version++;
        return true;
    }

    public static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();
}

public sealed class ItemStats : ITenantOwned
{
    public Guid TenantId { get; set; }
    public long CreatedCount { get; set; }
}
