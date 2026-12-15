using Epms.Kernel.Events;

namespace Epms.Modules.Rev.Contracts;

public static class RevPermissions
{
    public const string View = "review.view", RecordAny = "review.record_any", Remind = "review.remind", Configure = "review.configure";
    public const string LegalHold = "retention.legal_hold", RetentionView = "retention.view";
}

/// <summary>A document's review schedule (REV-01) with its derived overdue flag (LIB-04: a flag, not a status).</summary>
public sealed record ReviewScheduleInfo(Guid DocumentId, int FrequencyMonths, string FrequencySource, DateOnly AnchorDate, DateOnly NextReviewDate,
    string Stage, bool IsOverdue, int DaysOverdue, Guid? OpenCycleId);

public sealed record ReviewDueFilter(int? DueWithinDays = null, bool OverdueOnly = false, string? Department = null, DateOnly? Date = null);

/// <summary>Read model for M03 (documents list), M12 (My Tasks), M17 and M18. Never exposes M13 internals.</summary>
public interface IReviewQuery
{
    Task<ReviewScheduleInfo?> GetScheduleAsync(Guid documentId, CancellationToken ct);
    /// <summary>Schedules for many documents at once (no visibility filter: the caller already filtered the documents).</summary>
    Task<IReadOnlyDictionary<Guid, ReviewScheduleInfo>> GetSchedulesAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct);
    /// <summary>Due and overdue reviews the current user may see (review.view scope; SDC-05).</summary>
    Task<IReadOnlyList<ReviewScheduleInfo>> ListDueAsync(ReviewDueFilter filter, CancellationToken ct);
}

/// <summary>Legal holds for M18 evidence packs and M19 tenant purge.</summary>
public interface IRetentionQuery
{
    Task<bool> IsUnderLegalHoldAsync(Guid documentId, CancellationToken ct);
}

[IntegrationEvent("Rev.ReviewDue")]
public sealed record ReviewDue(Guid DocumentId, Guid CycleId, string Stage, Guid OwnerId) : IntegrationEvent;

[IntegrationEvent("Rev.ReviewEscalated")]
public sealed record ReviewEscalated(Guid DocumentId, Guid CycleId, IReadOnlyList<Guid> ToUserIds) : IntegrationEvent;

[IntegrationEvent("Rev.ReviewCompleted")]
public sealed record ReviewCompleted(Guid DocumentId, Guid CycleId, string Outcome, DateOnly? NextReviewDate) : IntegrationEvent
{
    /// <summary>Who recorded the outcome; for activity feeds (FS-M17-5).</summary>
    public Guid? ActorId { get; init; }
}

[IntegrationEvent("Rev.OwnershipTransferred")]
public sealed record OwnershipTransferred(IReadOnlyList<Guid> DocumentIds, Guid FromUserId, Guid ToUserId, string Reason) : IntegrationEvent;

[IntegrationEvent("Rev.VersionArchived")]
public sealed record VersionArchived(Guid DocumentId, Guid VersionId) : IntegrationEvent;

[IntegrationEvent("Rev.VersionPurged")]
public sealed record VersionPurged(Guid DocumentId, Guid VersionId) : IntegrationEvent;
