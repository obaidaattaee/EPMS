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

    // M05: number, change info, hash and lifecycle.
    public int? Major { get; set; }
    public int? Minor { get; set; }
    public string? Label { get; set; }
    public string? ChangeClass { get; set; }
    public string? ChangeSummaryEn { get; set; }
    public string? ChangeSummaryAr { get; set; }
    public string? WhatChangedEn { get; set; }
    public string? WhatChangedAr { get; set; }
    public string? WhatChangedAiInteractionId { get; set; }
    public Guid? WhatChangedConfirmedBy { get; set; }
    public Guid? RestoredFromVersionId { get; set; }
    public byte[]? ContentHash { get; set; }
    public string? HashAlgo { get; set; }
    public Guid? ApprovalRecordId { get; set; }
    public int SubmitCount { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public DateTimeOffset? SupersededAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset? PurgedAt { get; set; }

    /// <summary>What people see: the reserved number once submitted, else the provisional draft label.</summary>
    public string DisplayLabel => Label is { } l && Status != VersionStatuses.Draft ? $"v{l}" : ProvisionalLabel;
}

public sealed class DiffCacheEntry : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AId { get; set; }
    public Guid BId { get; set; }
    public string Language { get; set; } = "en";
    public string Payload { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public static class VersionStatuses
{
    public const string Draft = "draft", InReview = "in_review", Approved = "approved", Published = "published", Superseded = "superseded",
        Retired = "retired", Archived = "archived";

    /// <summary>Statuses whose content and record are frozen (SDC-04; the database enforces the same set).</summary>
    public static bool IsFrozen(string status) => status is Approved or Published or Superseded or Retired or Archived;

    /// <summary>Prior versions: no longer in force but kept as history (VER-06 visibility).</summary>
    public static bool IsPrior(string status) => status is Superseded or Retired or Archived;

    /// <summary>Allowed status changes (SRS §6.3); mirrors ver.transition_allowed in the database.</summary>
    public static bool CanMove(string from, string to) => (from, to) switch
    {
        (Draft, InReview) or (InReview, Draft) or (InReview, Approved) or (Approved, Published) or (Approved, Draft)
            or (Published, Superseded) or (Published, Retired) or (Superseded, Archived) or (Retired, Archived) => true,
        _ => false,
    };
}

public static class ChangeClasses
{
    public const string Major = "major", Minor = "minor";
    public static bool IsValid(string? c) => c is Major or Minor;
}

/// <summary>Provisional labels for drafts until submit reserves a number.</summary>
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

    /// <summary>Never-published drafts show "0.{n} draft", n = times submitted + 1 (VER-01 display rule).</summary>
    public static string NeverPublished(int submitCount) => $"v0.{submitCount + 1} draft";
}

/// <summary>Version numbers (VER-01, BR-03), reserved at submit.</summary>
public static class VersionNumbering
{
    /// <summary>
    /// The number a submitted version gets. A never-published document must start at 1.0 (a minor first version is refused);
    /// later versions count from the base published version: major → (x+1).0, minor → x.(y+1).
    /// </summary>
    public static (int Major, int Minor) Next(string changeClass, (int Major, int Minor)? basePublished)
    {
        if (basePublished is not { } b)
            return changeClass == ChangeClasses.Major ? (1, 0) : throw new Epms.Kernel.Api.EpmsProblemException(422, "first_version_must_be_major");
        return changeClass == ChangeClasses.Major ? (b.Major + 1, 0) : (b.Major, b.Minor + 1);
    }

    public static (int Major, int Minor)? Parse(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var parts = label.Trim().TrimStart('v', 'V').Split('.');
        return parts.Length >= 1 && int.TryParse(parts[0], out var maj) && maj > 0
            ? (maj, parts.Length > 1 && int.TryParse(parts[1], out var min) ? min : 0)
            : null;
    }
}
