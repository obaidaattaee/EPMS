# M14 public contracts (`Epms.Modules.Exc.Contracts`)

```csharp
public interface IExceptionService { Task<ExceptionSummary> CreateAsync(ExceptionCreate request, CancellationToken ct); }

public interface IExceptionQuery
{
    Task<IReadOnlyList<ExceptionSummary>> ListAsync(ExceptionFilter filter, CancellationToken ct);
    Task<ExceptionSummary?> GetAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<RiskCell>> CountByRiskCellAsync(CancellationToken ct);
    Task<ExceptionKpis> KpisAsync(CancellationToken ct);
}
```

Queries apply the caller's scope (SDC-05). Consumers: M12 (My Tasks, via the `ITaskSource` M14 registers), M08 (Approvals › Exceptions,
via `IApprovalInboxSource`), M17 (exceptions dashboard RP-05), M18 (evidence packs), M20 (webhooks).

## Events and webhook payloads (for M20)

Every event carries the tenant and occurred-at from `IntegrationEvent`. M20 maps them to webhook names as below; the payload is the
event's fields in camelCase, dates as `YYYY-MM-DD`.

| Event | Webhook | Payload |
|---|---|---|
| `Exc.Submitted` | `exception.submitted` | `exceptionId`, `code`, `documentId`, `requesterId`, `riskLevel`, `renewalOf` |
| `Exc.Approved` | `exception.approved` | `exceptionId`, `code`, `documentId`, `startDate`, `expiryDate`, `riskLevel` |
| `Exc.Rejected` | `exception.rejected` | `exceptionId`, `code`, `documentId` |
| `Exc.Expiring` | `exception.expiring` | `exceptionId`, `code`, `documentId`, `expiryDate`, `daysLeft` |
| `Exc.Expired` | `exception.expired` | `exceptionId`, `code`, `documentId`, `expiryDate` |
| `Exc.Closed` | `exception.closed` | `exceptionId`, `code`, `documentId`, `reason` (`remediated`, `closed_early`, `renewed`, `document_retired`, `withdrawn`) |
| `Exc.Revoked` | `exception.revoked` | `exceptionId`, `code`, `documentId`, `reason` |
| `Exc.RenewalRequested` | `exception.renewal_requested` | `exceptionId`, `code`, `renewalId`, `renewalCode` |

Example (`exception.approved`):

```json
{ "exceptionId": "01a27108-…", "code": "EXC-0050", "documentId": "…", "startDate": "2026-12-10", "expiryDate": "2027-06-10", "riskLevel": "high" }
```
