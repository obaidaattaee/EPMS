# Rpt contracts (docs/14)

- `IReportQuery` — `MyAttestationRateAsync(userId)` (M12 "my compliance" ring), `TeamStatusAsync(managerId)` (M10 team page). Not scoped by caller.
- `IReportDataset` — the dataset registry (`Definitions`) and `QueryAsync` in the current user's reporting scope (M20 BI API and feeds, M22).
- `IExportRenderer` — PDF (Gotenberg, branded, Arabic shaping), XLSX (one sheet per table + "Filters"), CSV (BOM). Shared with M18.
- Event `Rpt.ScheduledReportDelivered { scheduleId, reportId, section, recipients }` (M07 delivery log).
- Permission keys: `rpt.view` (scopes all / team / own_docs / own / cases), `rpt.build`, `rpt.schedule`.
