# M13 public contracts (`Epms.Modules.Rev.Contracts`)

Other modules use only these types; nothing references M13 internals.

## Queries

```csharp
public interface IReviewQuery
{
    Task<ReviewScheduleInfo?> GetScheduleAsync(Guid documentId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, ReviewScheduleInfo>> GetSchedulesAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct);
    Task<IReadOnlyList<ReviewScheduleInfo>> ListDueAsync(ReviewDueFilter filter, CancellationToken ct);
}

public interface IRetentionQuery
{
    Task<bool> IsUnderLegalHoldAsync(Guid documentId, CancellationToken ct);
}
```

- `ReviewScheduleInfo`: document, frequency (months) and its source (`type_default` | `override`), anchor date, next review date, the open
  cycle's stage and id, and the derived overdue flag with days overdue (LIB-04: a flag, not a status).
- `ReviewDueFilter`: due within N days, overdue only, department, a single date.
- `GetScheduleAsync` / `GetSchedulesAsync` apply no visibility filter (the caller already filtered the documents); `ListDueAsync` returns only
  what the current user may see (review scope, SDC-05).

Consumers: M03 (the library's Next review column reads the date M13 mirrors onto the document), M12 (`ReviewTaskSource`, a Kernel `ITaskSource` registered by M13), M17/M18 (reports, evidence packs) and M19 (tenant purge, via `IRetentionQuery`).

## Events

| Event | When |
|---|---|
| `Rev.ReviewDue(DocumentId, CycleId, Stage, OwnerId)` | a reminder milestone was sent |
| `Rev.ReviewEscalated(DocumentId, CycleId, ToUserIds)` | the escalation was sent |
| `Rev.ReviewCompleted(DocumentId, CycleId, Outcome, NextReviewDate?)` | the cycle completed (No change at once; Minor/Major on publish; Retire on retirement) |
| `Rev.OwnershipTransferred(DocumentIds, FromUserId, ToUserId, Reason)` | a leaver's or mover's documents changed owner (`leaver` \| `mover`) |
| `Rev.VersionArchived(DocumentId, VersionId)` | retention archived a version |
| `Rev.VersionPurged(DocumentId, VersionId)` | retention purged a version's content (the tombstone stays) |

## What M13 consumes

`Pub.VersionPublished`, `Pub.DocumentRetired`, `Pub.RetireUndone`, `Adm.DocumentTypeChanged`, `Iam.UserDeactivated`, `Iam.UserUpdated`;
`IRevisionStarter` and `IContentPurger` (Authoring), `IPublishing.RetireForReviewAsync` / `UndoRetireForReviewAsync` (Pub),
`IDocumentLifecycle.SetReviewScheduleAsync` / `TransferOwnerAsync` (Lib), `IVersionLifecycle.ArchiveAsync` / `MarkPurgedAsync` (Versions),
`IFileService.DeleteAsync` (Kernel), `IReminderPolicy` and `IOrgDirectory` (Adm).
