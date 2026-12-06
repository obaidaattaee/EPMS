using Epms.Kernel.Data;

namespace Epms.Modules.Versions.Domain;

public sealed class DocumentVersion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string Status { get; set; } = VersionStatuses.Draft;
    public string ProvisionalLabel { get; set; } = "";
    public Guid? BasedOnVersionId { get; set; }
    public string? BasedOnLabel { get; set; }
    public Guid AuthorId { get; set; }
    public List<Guid> CoAuthorIds { get; set; } = [];
    public List<Guid> Editors { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSavedAt { get; set; }
    public long Version { get; set; } = 1;
}

public static class VersionStatuses
{
    public const string Draft = "draft", InReview = "in_review";
}

/// <summary>Provisional labels for drafts until M05 numbers versions (major by default).</summary>
public static class ProvisionalLabels
{
    /// <summary>"3.1" → "4.0"; "0.3" (never published) → "0.4"; nothing yet → "0.1".</summary>
    public static string Next(string? current)
    {
        if (string.IsNullOrWhiteSpace(current)) return "0.1";
        var parts = current.Trim().TrimStart('v', 'V').Split('.');
        if (!int.TryParse(parts[0], out var major)) return "0.1";
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var m) ? m : 0;
        return major == 0 ? $"0.{minor + 1}" : $"{major + 1}.0";
    }
}
