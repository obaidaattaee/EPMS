# Localization module (M06)

Keeps a document's translations aligned with its master, clause by clause. Content (the variants and their clauses) stays in
Authoring; this module owns one `loc.translation` row per (version, non-master language) and one `loc.clause_sync` row per
(translation, stable key). The stable keys come from M04, so moving a clause never breaks the link.

## Statuses

| Clause state   | Meaning |
|----------------|---------|
| `untranslated` | No translation text yet (skeleton row, or a clause the master added later: `master_change = added`). |
| `outdated`     | The master text changed (`modified`) or the clause left the master (`removed`) since the translation was synced. |
| `ai_pending`   | An AI suggestion waits for a human (M14). Counts as flagged. |
| `current`      | In step with the master text recorded at sync. |

Translation status (`StatusCalc`): any flag (`outdated` or `ai_pending`) → `outdated`; otherwise, untranslated rows or no
explicit mark → `in_progress`; otherwise `current`. "Current" needs the explicit **Mark translation current**, which is
refused with 409 `flags_outstanding` (BR-19) while any row is not current. A new flag withdraws the mark. The worst status
across the required languages (`document.languages` minus the master) of the working version is pushed to
`lib.document.translation_status` for the Documents list. A missing variant is `missing`.

## Flagging algorithm

`MasterSync.Apply(translation, masterClauses, translationTexts, now)` is pure and idempotent:

1. Every clause's text is normalised before hashing (`ClauseHash`): Unicode NFC, Arabic tatweel removed, runs of whitespace
   collapsed, trimmed. Then SHA-256. Whitespace edits and moves therefore never flag.
2. For each master clause, by stable key:
   - no sync row → a new row. It is `untranslated` + `added` (or `current` when the master clause is still empty: an empty
     clause needs no translation until it gets text, D-M06-4);
   - the hash equals `master_hash_at_sync` → nothing (a master changed back clears its flag);
   - else → `outdated` + `modified`, keeping `master_text_at_sync` for the mini redline and the translation hash at flag
     time (so **Mark updated** can require an edit).
3. A sync row whose key left the master: if it has translation text → `outdated` + `removed` (the translator removes the
   clause or keeps it); if not → dropped. A removed key that returns is compared again.
4. Resolving (`MasterSync.Resolve`) records the current master hash and text, who resolved and how (`updated`, `confirmed`,
   `ai_accepted`), and clears the flag. Remove drops the row and the translation clause; Keep records `confirmed`.

Sync runs (D-M06-3):

- on `Aut.ContentSaved` (master variant only) and `Aut.ClauseStructureChanged`, through the delayed job
  `loc.sync:{versionId}:{10-second window}` so a burst of saves syncs once;
- on `Ver.VersionCreated`: the new draft copies the translation rows of the version it is based on, flags included;
- on every read of the grid, the overview and the reader language. This is cheap and idempotent by hash, so a missed
  event never leaves a stale grid.

## Reader language (LOC-04)

`ReaderLanguage.Resolve(requested, preferred, master, statuses)`: the requested language, else the reader's preference.
If that language has no variant, the reader gets the master and notice A ("available in English only"). If it exists but is
not current, the reader gets it with banner B, and each outdated clause offers "Updated in English — view" with the master
text. Only the published version is used for readers.

## Publication gate (M09)

`ILocalizationGate.CanPublishAsync(versionId)` evaluates the document type's rule: `all_translations_current` blocks while
any required language is not current; `master_only_with_banner` allows and lists the banner languages. A language that is
not required never blocks.

## Permissions (SDC-23)

Editing the grid needs the version's edit right (`IVersionAccess.CanEditAsync`), on a draft only (409 `version_locked`
otherwise). Approvers, compliance and auditors (`CanReviewAsync`) read the grid. Everyone else gets 403.

## Endpoints (`/api/v1/loc`)

`GET documents/{id}/translations`, `GET|POST versions/{id}/translations`, `GET versions/{id}/translations/{lang}/grid`,
`PUT translations/{id}/clauses/{key}`, `POST translations/{id}/clauses/{key}/mark-updated|confirm|remove`,
`POST translations/{id}/mark-current` (optional If-Match), `GET documents/{id}/reader-language?lang=`,
`GET versions/{id}/publish-gate`.
