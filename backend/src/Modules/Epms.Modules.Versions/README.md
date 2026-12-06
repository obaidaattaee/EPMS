# Versions module (M05)

Owns the record of every document version, its lifecycle, the content hash, compare and restore. Content itself
(clauses, variants, attachments) stays in Authoring; this module reads it through `IVersionContentSource`.

## Lifecycle

```
draft → in_review → approved → published → superseded | retired → archived
          ↘ draft (returned)        ↘ withdrawn
```

- Only `draft` versions change. From `in_review` on, the row is frozen: a database trigger (`ver.reject_mutation`)
  refuses updates to frozen columns and deletes, and `epms_app` has no TRUNCATE grant.
- Numbering (`VersionNumbering`): the first published version is always `1.0` (major). After that, major → `(x+1).0`
  and minor → `x.(y+1)`, counted from the published version the draft was based on. The number is set on submit.
- Submit requires a change class, a change summary in the master language, and, when the reader-facing note was drafted
  by AI, the author's confirmation (VER-07). Submit stores a SHA-256 of the canonical content (clauses of every language,
  without comments, plus attachment hashes). Approve and publish recompute and compare it. The nightly job
  `ver.hash-verify` (02:40, per tenant) does the same for every frozen version. A mismatch is refused (409 `hash_mismatch`),
  logged as an error and audited as `ver.hash_mismatch`.
- Publishing takes a per-document advisory lock and supersedes the previous published version in the same transaction.
  A concurrent second publish gets 409 `already_published_concurrently`.
- Restore (`POST /ver/versions/{id}/restore`) copies a superseded, retired or archived version into a new draft. The
  draft records `restoredFromVersionId` and goes through review like any change. It is refused while a draft or review is open.

## Visibility (VER-06)

`VerAccess` decides per version, by permission only:

- published: anyone who can see the document;
- prior versions: draft viewers, editors, reviewers/approvers (`wf.review_approve`), auditors (`audit.view`), and everyone
  else only when the document type's `prior_versions_visible` is on;
- draft and in review: draft viewers, editors, and the version's author and co-authors.

Anything not visible answers 404.

## Contracts for later modules

| Contract | Used by | Notes |
|---|---|---|
| `IVersionQueries` / `IVersionCommands` | M04 editor, M08 workflow | create draft, change info, editors and co-authors |
| `IVersionLifecycle` | M08 workflow, M09 publishing | `SubmitAsync`, `ReturnToDraftAsync`, `ApproveAsync`, `MarkPublishedAsync`, `WithdrawAsync`, `MarkRetiredAsync`, `ArchiveAsync` |
| `IVersionDiff.CompareAsync(a, b, lang)` | M06 translation, M08 review, M15 mapping | clause-aligned by stable key: added, removed, modified (word tokens), moved. Uploaded documents compare as one text block (`mode = document`). Pairs of frozen versions are cached in `ver.diff_cache`. |
| `IClauseReader` | M15, M16 | clauses of any version, with legacy fallback |
| `IPublishedContentProvider` | M03 library, M10 acknowledgments | content of the version in force (then the latest retired or archived one) |
| `IVersionSeeding` | seeders only | walks a draft through the real transitions so the guard applies |

Events (outbox, `Contracts/VersionContracts.cs`): `VersionCreated`, `VersionChangeInfoSet`, `VersionSubmitted`, `VersionReturned`, `VersionApproved`, `VersionRestored`. Publishing, retiring and archiving are announced by Lib's `DocumentStatusChanged`.

## Frontend

`apps/web/src/modules/versions`:

- `VersionsPage`: `/documents/$code/versions`, the timeline with A/B picks plus the compare card.
- `VersionCompare` (`components.tsx`): drop-in compare for other screens. Props: `a`, `b`, `lang`, `view` (`redline` | `side`),
  `changesOnly`, `labels`, plus optional `legend` and a `header(cmp)` render prop. M06 and M08 reuse it as is.
- Panels registered in `routes.ts`:
  - the document page tab `versions`;
  - the editor side tab `change-info`;
  - the editor header item `ver-marks`. It draws change markers from a compare of the base version and the draft, and
    refreshes on the editor's `epms:draft-saved` window event (`DRAFT_SAVED_EVENT` in `authoring/slots.ts`).
