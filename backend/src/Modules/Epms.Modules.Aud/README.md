# Epms.Modules.Aud — Audit trail and evidence (M18)

Schema `aud`. Audit rows stay in `kernel.audit_event` (M00: append-only, hash-chained, immutability triggers); this module makes them usable
and provable.

| Area | What |
|---|---|
| Explorer (AUD-03) | `GET /api/v1/audit/events` (filters, keyset cursor over `(at, seq)`, approximate totals capped at 100k), drawer with before/after, device and the hash recomputed; `audit.viewed` / `audit.event_viewed` are recorded and hidden unless "Include audit-access events" |
| Visibility (SDC-05) | `audit.view` scope `all` = every event; `config_events` = config / role / user / SSO / integration / operator / security families plus any operator actor (TEN-09); case events (`violation_case`, `case.*`) only with `audit.cases` (default off). Built into the SQL, never filtered after |
| Exports | `POST /audit/exports` (async, `audit.export`): CSV with BOM, formulas neutralised (kernel `CellSafety`), split at 1M rows; PDF ≤ 5,000 rows via M17 `IExportRenderer` (else `422 too_many_rows_for_pdf`); 90 days; audited `export.audit_*` |
| Integrity (AUD-02) | `aud.verify-incremental` every 10 min from the last verified seq **and hash**; `aud.verify-full` weekly; `POST /audit/verify`. A break is sticky (`Aud.ChainBroken`, notification `audit.chain_broken` to `audit.verify` holders), never cleared by the UI |
| Anchors (NFR-AUD-01) | `aud.anchor` daily 00:15: signed canonical JSON `{tenant,date,seq,hash,prevAnchorHash}` in an S3 Object Lock (COMPLIANCE) bucket, ≥ 7 years; anchors chain through `prevAnchorHash`; `aud.anchor` rows have an immutability trigger |
| Elevated access (IAM-06) | `elevated.request` / `elevated.approve`; approver ≠ requester ≠ grantee (`403 sod_violation`); ≤ 30 days (tenant setting); live only inside its window (checked on every read through the kernel port `IElevatedAccessService` → M03 visibility rule), `aud.expire-elevated` every 5 min |
| Evidence packs (AUD-05, ATT-10, CMP-09) | `POST /evidence/packs` (`evidence.export` all) → job `aud.evidence-build` as the requester; sections through `IEvidenceSectionProvider`; PDF signed PAdES-B-B; ZIP with `manifest.json`, `manifest.sig` (detached CMS), `signer.pem`, CSVs, rendered versions, README; files 90 days then tombstones; any section failure → `failed`, no files |
| Personal evidence (PRT-07) | `POST /evidence/personal` — always the caller's own acknowledgments (no user parameter) |
| Offline check | `backend/tools/Epms.Verify` (`epms-verify pack.zip [--cert] [--anchor]`), see `docs/evidence-verification.md` |

## Permissions (SDC-23)
`audit.view` (scopes `all`, `config_events`), `audit.verify`, `audit.export`, `audit.cases`, `audit.import`, `audit.reads_logged` (kernel
middleware audits every successful GET of a routed API endpoint by the holder as `auditor.read` with `actor_role = auditor`, decided from the
endpoint and its `ReadAuditMetadata`, not the raw path), `evidence.export` (`all` packs; personal evidence needs only
`self.service`), `elevated.request`, `elevated.approve`.

## Importers (SDC-24)
`aud.elevated_access` (history and pending requests; never active grants; `elevated.approve`), `aud.legacy_events` (break-glass `audit.import`,
granted by no template: a previous system's trail appended at the end of the chain with action and object type prefixed `legacy.`, actor type
`system` and no EPMS user id — the legacy actor is a payload label next to `imported_by`; times later than now are refused).

## Signing key (SDC-17)
`IEvidenceSigner`. The dev / on-prem signer keeps one ECDSA P-384 key per tenant, wrapped with the tenant DEK (`aud.signing_key`); production
registers a KMS / OpenBao Transit signer. Rotation: see `docs/runbooks/evidence-signing-key.md`.
