# Notifications (M07, schema `ntf`)

Fan-out of platform events to e-mail and in-app channels. The module covers the user's inbox and preferences, bilingual templates, the delivery log and the sender domain.
SRS: NTF-01…08, INT-03. Contracts: `INotifier`, `INotificationChannel`, `IDeepLinkBuilder`, `INotificationObjectSource` (doc 14).

## How an event travels

1. A module calls `INotifier.RaiseAsync(evt)` inside its own unit of work. This writes `ntf.event_raised` to the caller's outbox, so a rollback raises nothing (SDC-05).
2. The outbox worker runs `NotificationFanOut` inside a UoW. Audiences above 500 are split into `FanOutChunkJob`s (500 recipients each, own transaction, same dedup key), and title visibility is checked once per chunk in a batch. Then, per recipient:
   - it checks the dedup key (`event_key + object + recipient + dedup_key`, unique) and skips inactive users;
   - it picks the language: the user's preference, then the tenant default;
   - it resolves the title through the object source, which redacts it when the recipient may not see the object (NTF-04);
   - it applies preferences per category and channel. Mandatory categories (attestation, approval, system) are always immediate on every enabled channel.
3. The in-app channel writes the inbox row. Immediate e-mail creates a `delivery` row, and digest e-mail joins the user's open `digest_batch` for the next 08:00 on a working day.
4. `SendDeliveriesJob` is queued through `IUnitOfWork.AfterCommit`, so it never sees uncommitted rows. It retries transient failures with exponential back-off (30 s, 60 s, 120 s, …) up to `MaxAttempts` (5), then marks the delivery `failed` and publishes `Ntf.Failed`.
5. `DigestJob` runs hourly and sends the batches that are due. Each batch is claimed atomically, and one message lists all its items.
6. Provider webhooks (`POST /hooks/ntf/{provider}`) carry `X-Epms-Signature: sha256=<hmac>` and mark deliveries `delivered`, `bounced` or `complained`. The delivery log shows a banner when bounces exceed 2 % over 7 days.

Messages carry titles and links only, never document content (SDC-13). The sentinel integration test raises every catalogue event with a secret marker and checks that no stored or sent field contains it.

## Event catalogue

The events are registered in code (`NotificationEventCatalog`). Later modules may `Register` more at startup.
Every event also gets these placeholders: `user.first_name`, `user.name`, `tenant.name`, `deep_link`.

| Event key | Category | Mandatory | Extra placeholders | Raised by |
|---|---|---|---|---|
| attestation.assigned | attestation | yes | document.title, document.id, due_date | M10 |
| attestation.reminder | attestation | yes | document.*, due_date, days_left | M10 |
| attestation.overdue_escalation | attestation | yes | document.*, employee.name, days_overdue | M10 |
| campaign.launched | attestation | yes | campaign.name, due_date, document_count | M11 |
| quiz.failed_max_attempts | attestation | yes | document.*, employee.name | M12 |
| workflow.task.assigned | approval | yes | document.*, version, step, due_date | M08 |
| workflow.task.reminder | approval | yes | document.*, version, step, due_date | M08 |
| workflow.task.escalated | approval | yes | document.*, version, step, assignee.name | M08 |
| workflow.decision_recorded | approval | yes | document.*, version, decision, actor.name | M08 |
| workflow.info_requested | approval | yes | document.*, version, actor.name | M08 |
| workflow.returned | approval | yes | document.*, version, actor.name | M08 |
| workflow.approved | approval | yes | document.*, version | M08 (added in M08) |
| workflow.unassignable | approval | yes | document.*, version, step | M08 (added in M08) |
| document.published | publication | no | document.*, version | M09 |
| document.retired | publication | no | document.*, version | M09 |
| review.due | review | no | document.*, due_date | M13 |
| review.overdue | review | no | document.*, days_overdue | M13 |
| exception.submitted | exception | no | document.*, exception.id, requester.name | M14 |
| exception.decided | exception | no | document.*, exception.id, decision | M14 |
| exception.expiring | exception | no | document.*, exception.id, expires_on | M14 |
| exception.expired | exception | no | document.*, exception.id | M14 |
| mention.created | mention | no | document.*, actor.name, clause.number | M04 (wired in M07) |
| owner.transferred | system | yes | document.*, previous_owner.name | M03 |

## Channels

| Key | State | Notes |
|---|---|---|
| email | on | Postmark or SMTP through `IEmailTransport`. Development uses Mailpit (`localhost:1025`, UI on `:8025`). |
| inapp | on | Writes `ntf.notification` and powers the bell and the inbox. |
| sms | off | Registered but disabled; it reports `channel_disabled`. |
| teams, slack | M20 | |
| push | M21 | |

A new channel implements `INotificationChannel` and must pass the `NotificationChannelContract` kit in `tests/Epms.Modules.Notifications.Tests`.

## API (`/api/v1/ntf`)

| Area | Endpoints | Notes |
|---|---|---|
| Inbox | `GET inbox`, `GET inbox/unread-count`, `POST inbox/{id}/read`, `POST inbox/read-all` | Own items only; any other id returns 404. |
| Preferences | `GET preferences`, `PUT preferences` | Errors: `mandatory_category`, `channel_disabled`. |
| Templates | `GET templates`, `GET/PUT templates/{event}/{channel}`, `POST …/preview`, `POST …/test?lang=` | Permission `config.documents`. Saves are versioned and audited. |
| Delivery log | `GET deliveries?status&event&channel&from&to&format=csv` | Permission `config.documents` or `config.org`. E-mails are masked. |
| Sender domain | `GET/PUT sender-domain`, `POST sender-domain/verify` | Permission `config.org`. |
| Dev only | `POST dev/raise`, `POST dev/digest` | Development environment only. |

## Configuration (`Notifications` section)

| Key | Meaning |
|---|---|
| `WebUrl` | Base of deep links, with `{tenant}` replaced. |
| `Provider` | `smtp` or `postmark`. |
| `MaxAttempts` | Send attempts before a delivery fails (default 5). |
| `SmtpHost`, `SmtpPort`, `SmtpUser`, `SmtpPassword` | SMTP settings. |
| `PostmarkToken` | Postmark settings. |
| `WebhookSecrets:{provider}` | HMAC secret per provider. |
| `VerifiedDomains` | Configured-domains verifier: a substitute for live DNS lookups until a DNS provider is wired. |

Secrets come from the environment or the secret store and are never committed.
