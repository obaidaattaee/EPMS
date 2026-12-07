# Publishing & distribution (M09, schema `pub`)

This module takes an Approved version live and keeps track of who it is for:
- publish now or on a schedule, superseding the version in force per language;
- the audience builder (rules over the HR attributes, live count, dynamic or frozen);
- the attestation settings that M10 reads;
- retire with a 10-minute undo, and withdraw;
- the Partner Portal for external people and the optional public link.

SRS: PUB-01…08, BR-01, BR-04, BR-11, BR-14. Contracts (doc 14): `IPublicationReader`, `IAudienceResolver`, `IPublishing`, `IAudienceMembership`.

## Model

- **Audience rule** (`audience_rule`). An ordered list of lines `{mode include|exclude, attr, values, includeDescendants}` and a `dynamic` flag.
  - Attributes: `all` (active internal people), `org_unit`, `role`, `job_title`, `location`, `group`, `employment_type`, `user`.
  - `AudienceEvaluator` is pure: includes are unioned, then excludes are removed. Each line reports its delta (what it added or removed at its position).
  - Restricted documents accept only `user` and `group` lines (422 `restricted_requires_explicit`).
- **Publication** (`publication`, `publication_language`). One row per publish of a version, with its audience rule, timing and attestation settings.
  - The settings are immutable after publish (a trigger refuses updates to them).
  - `publication_version_live` (partial unique index) admits one scheduled or published publication per version, so two parallel publishes leave exactly one (BR-04). The loser gets 409 `already_published_concurrently`.
  - Publishing supersedes the publication in force and its languages, and the previous version (through `IVersionLifecycle.MarkPublishedAsync`).
- **Members** (`audience_member`). The materialised audience, one open row per person, with `reason` (initial, joiner, mover) and `removed_reason` (mover, leaver, retired).
  - Up to 5,000 people are written in the publish transaction. Above that, `MaterialiseJob` writes them in batches (the publication shows `materialising`).
  - Inserts use `unnest` arrays (COPY bypasses RLS defaults).
- **Retirement** (`retirement`). Pending for 10 minutes (`undo_until`). Undo inside the window keeps everything. `RetireCommitJob` commits after it:
  - the version and document become Retired (still searchable for reference);
  - open members are closed with `retired`;
  - `Pub.DocumentRetired` lets M10 cancel open acknowledgments.
- **Public link** (`public_link`). Behind the tenant flag `pub.public`, for Public documents in force only. `GET /api/v1/public/{tenant}/docs/{slug}` answers anonymously; anything else is 404.

## The gate (BR-01)

`PublishGate.Blockers` lists every reason a publish is refused:
- not approved, or no approval record;
- owner, classification or review date missing. The review date counts as present when a review frequency exists: Lib computes it from the effective date on publish (REV-01);
- a scheduled time in the past;
- a silent major version;
- attestation required with an empty audience (BR-14);
- a translation rule that blocks;
- due days or frequency out of range;
- a live publication of the version.

A single "not approved", "silent major" or "audience required" is returned under its own code. Anything else is `publish_blocked` with `errors.blockers`.

Over 500 people, the request must carry `massConfirm` equal to the exact count (422 `mass_confirmation_required`).

## Dynamic audiences

Handlers on the IAM events re-evaluate one person against every live dynamic rule:
- `Iam.UserProvisioned` and `Iam.UserReactivated`: joiner;
- `Iam.UserUpdated`: mover;
- `Adm.OrgMembershipChanged` (static group membership): joiner or mover;
- `Iam.UserDeactivated`: leaver.

Each change emits `Pub.AudienceMembershipChanged`. External people in an audience become `aud:{userId}` ACL entries on the document (`IDocumentLifecycle.SetExternalAudienceAsync`), so the Partner Portal and the document page show them exactly what is assigned.

## Events

| Event | When | Payload |
|---|---|---|
| `Pub.VersionPublished` | a publication goes live | **frozen** (M10, M15, M20): `publicationId, documentId, versionId, languages, changeClass, silent, attestationRequired` |
| `Pub.VersionSuperseded` | the previous publication is replaced | `publicationId, documentId, versionId, supersededByPublicationId` |
| `Pub.PublicationScheduled` | a publish is scheduled | `publicationId, documentId, versionId, effectiveAt` |
| `Pub.AudienceMembershipChanged` | joiner, mover or leaver on a dynamic audience | `publicationId, added, removed, reason` |
| `Pub.DocumentRetired` | the undo window closes | `documentId, publicationId, retirementId, effectiveOn, reason` |
| `Pub.RetireUndone` | undo inside the window | `documentId, retirementId` |
| `Pub.DocumentWithdrawn` | an approved or scheduled version is withdrawn | `documentId, versionId, publicationId, toStatus, reason` |

Read the members of a publication with `IPublicationReader.MembersAsync`, never from the event (the event carries no people).

## Endpoints (`/api/v1/pub`)

- `GET documents/{id}/publish-draft`: the wizard's data (409 `not_approved` without an approved version).
- `POST audience/preview`: the live count, per-rule deltas and per-unit breakdown.
- `POST validate`, then `POST publications` (idempotency key). `GET publications/{id}`, `POST publications/{id}/cancel`, `GET publications/{id}/members`.
- `GET documents/{id}/status`: what the document page shows (publication in force, schedule, pending retirement, allowed actions).
- `POST documents/{id}/retire`, `POST retirements/{id}/undo`, `POST documents/{id}/withdraw`.
- `GET external/documents`: the Partner Portal (external people only).
- `POST|DELETE documents/{id}/public-link`.
- Development only: `POST dev/publications/{id}/go` (go live now) and `POST dev/retirements/{id}/expire` (close the undo window).

Permissions: `pub.publish_retire` for everything that changes state; readers need it, `pub.manage_campaigns`, `pub.audit_view` or `doc.view_drafts:all`.
