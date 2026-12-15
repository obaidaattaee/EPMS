# Aud contracts (docs/14)

- `IAuditQuery.SearchAsync(filter, cursor, limit)` — scope-aware search in the caller's audit visibility (M19 operator access log view).
- `IAuditExportCursor.ReadAfterAsync(seq, limit)` — the raw chain in seq order after a cursor (M20 SIEM streaming). System callers only.
- `IEvidencePackService.RequestAsync(request)` → pack id, queued as the current user (M15 control pack button, M10 campaign evidence, M12).
- `IEvidenceSectionProvider` (extension point) — `Key` + `BuildAsync(scope, period, language)` → PDF tables, CSV files, attachments. M18 registers
  adapters over the owning modules' contracts for `versions` (M05 `IVersionQueries`), `approvals` (M08 `IApprovalReader`), `attestations`
  (M10 `IAttestationEvidence`), `exceptions` (M14 `IExceptionQuery`), `mappings` (M15 `IMappingQuery`, `IControlEvidenceProvider`) and
  `audit_extract`; a module registering its own provider with the same key replaces the adapter (the last registration wins).
- `IElevatedAccessService.ActiveGrantsAsync(userId)` — kernel port (`Epms.Kernel.Security`), implemented here; M03 adds live grants to the
  document visibility rule.
- Events: `Aud.ChainVerified {ok, headSeq}`, `Aud.ChainBroken {firstBrokenSeq}`, `Aud.Anchored {date, headHash}`, `Aud.EvidencePackReady {jobId,
  requestedBy}`, `Aud.ElevatedAccessRequested`, `Aud.ElevatedAccessGranted`.
- Notification events (M07): `audit.chain_broken`, `evidence.pack_ready`, `elevated.requested`, `elevated.granted`.
