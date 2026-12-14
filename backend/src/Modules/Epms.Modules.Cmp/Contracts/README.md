# Cmp contracts (M15 · Frameworks and mapping)

What other modules may use from `Epms.Modules.Cmp.Contracts`. Everything is tenant-scoped through the caller's request (RLS); none of these
calls checks the caller's permissions, so the consuming module guards its own endpoint.

## Queries

| Interface | For | Notes |
|---|---|---|
| `IFrameworkQuery` | M17 dashboards, M18 evidence packs | Current (not superseded) frameworks; `activeOnly` leaves inactive ones out, as the heatmap and readiness tiles do. |
| `IControlQuery` | M18, M19 search | Look up by id or code (codes are unique per framework, case-insensitive). |
| `IMappingQuery` | M04 editor, M08 approvals, M18 | `ForDocumentAsync`, `ForControlAsync`, `ForClauseAsync` (by clause stable key); `ImpactAsync` is the "control mapping impact" shown on the approval screen (a control whose level changes once the draft is published). |
| `ICoverageQuery` | M17 (framework readiness, RP dashboards) | Same numbers as the Coverage page: a control counts when a **published** document maps it (approved-unpublished is "pending", drafts don't count); equivalence lends coverage one hop when the tenant setting allows it; inactive frameworks are excluded. `TrendAsync` reads the daily `coverage_snapshot` rows. |

## `IMappingSuggestionSink` (for M22 · AI)

```csharp
Task<int> AddAsync(IReadOnlyList<SuggestionInput> suggestions, CancellationToken ct);
```

- One `SuggestionInput` per clause → control proposal: document id, clause stable key and number (null = whole document), the excerpt in EN/AR,
  the control by id **or** code, confidence 0–100 and the model name.
- Unknown controls and out-of-range confidence are skipped; an identical open suggestion (same document, control and clause) is not added twice.
  The return value is the number added.
- Suggestions are never applied automatically (BR-20): a person accepts or dismisses each one, or uses "Accept all ≥ n%", which skips documents
  the person may not map. A manual mapping identical to an open suggestion settles it as accepted.
- The `ai.mapping` feature flag hides the section and refuses the suggestion endpoints (`403 feature_disabled`); the sink itself still stores
  what it is given, so M22 should check the flag before calling it.

## `IControlEvidenceProvider` (for M18 · Evidence packs)

```csharp
Task<ControlEvidence?> BuildAsync(Guid controlId, DateOnly? asOf, CancellationToken ct);
```

- Returns the control (EN and AR), its framework and domain, and per mapped document: code, titles, version, status, approved date, next review,
  attestation completion, coverage, clause and external GRC refs — the same rows as the control page and its PDF/CSV download.
- `asOf` is reserved for point-in-time packs; today it returns the current state.
- `null` when the control doesn't exist in the tenant.

## Integration events (outbox)

| Event | When |
|---|---|
| `Cmp.FrameworkCreated` | A framework is added by hand. |
| `Cmp.FrameworkImported` | An import is saved; for a new version it carries the predecessor and the added/changed/removed counts with the impacted documents. |
| `Cmp.FrameworkActivated` | A framework is activated or deactivated (mappings are kept). |
| `Cmp.MappingAdded` / `Cmp.MappingRemoved` | A mapping is added (by hand, import or an accepted suggestion) or removed. |
| `Cmp.CoverageChanged` | A framework's readiness % changed after a mapping change, a publication (`Pub.VersionPublished`), a withdrawal or a retirement and its undo. |
