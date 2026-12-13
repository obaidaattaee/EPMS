# Employee portal (M12, schema `prt`)

This module is the everyday entry point for every tenant role:
- **My Tasks** (`/tasks`, the home after sign-in): one list of everything waiting for the user, merged from every module's task source, with a personal hero (date in Gregorian and Hijri, greeting, up to four stats chosen by permission, the compliance ring), my campaigns, the assistant entry point (flag `ai.assistant`) and recent updates;
- the **acknowledgment state per document** for the library's "My acknowledgment" column and the document header's overdue flag;
- **Ask the owner** (PRT-04): a question on a document or a clause, answered by the owner or their delegate, and promoted to the document's FAQ (M11) without naming the asker.

The library list, search, favourites and recently viewed stay in M03 (`/api/v1/lib`); M12 adds the scope rules described below.

SRS: PRT-01…05, LIB-09, AUD-01, NFR-USA-01. Contracts (doc 14): `ITaskSource` / `ITaskFeed` (Kernel), `IAssignedDocuments` (Lib), `IDelegationReader` (Workflow).

## Task feed

- `ITaskSource` lives in the Kernel (`Epms.Kernel.Tasks`), so modules lower in the dependency order can implement it. Today: `attest` (Att), `approve` (Workflow), `publish` (Pub). M13, M14 and M16 add `review`, `exc` and their own.
- `TaskFeed` runs every source **in parallel, each in its own tenant scope** (modules share one database connection per scope), as the system. A source therefore never uses the current user: it receives a `TaskRequest` with the caller's id, effective permissions, language and the time.
- Each source has a time limit (`Portal:TaskSourceTimeoutMs`, default 300 ms). A source that times out or fails is left out and named in `partial`; the response is still `200`. A source that ignores cancellation can't hold the page: the wait itself is bounded, and its scope is released when the call ends.
- **Contract** (checked by `TaskSourceContract` in the integration tests, for every registered source): a known type; rows of that type with a unique key `type:…`, an app route, a known status and a call to action; nothing for a stranger with no permissions; an already-cancelled call throws at once.
- Sorting (`PortalRules.Sort`): overdue first, then by due date, rows with no due date last.

## Hero (`GET /prt/home`)

- Stats in priority order, the first four the user has (`PortalRules.SelectStats`): to acknowledge, to approve, ready to publish, my drafts, overdue, team completion (`att.view_status:team` with direct reports), active campaigns (`att.manage_campaigns`), done this year.
- Ring: completed ÷ the latest request per document assigned to me, rounded half away from zero.
- Greeting by tenant-local hour (morning 05–12, afternoon 12–17, evening otherwise); the first name, or the full name when it starts with a title ("Dr.", "د.").

## Ask the owner

- **Model** (`owner_question`): document, version, optional clause (stable key and number), asker, body (5–2,000), language (read from the text: Arabic letters → `ar`), status open | answered | closed, the answer, who answered and when, and the promoted FAQ id. Rows are never deleted (no DELETE grant). RLS by tenant.
- **Who sees a question:** the asker, the document owner, people the owner delegated to for today (M08 delegations) and holders of `pub.publish_retire`. Anyone else gets `404`.
- **Who answers:** the owner, a delegate, or `pub.publish_retire` (`403` for the asker). **Who promotes:** the owner or `pub.publish_retire`. The catalogue has no question-specific permission, so policy administration is used (D-M12-3).
- Promotion needs English text, and Arabic too when the document has Arabic. It calls `IFaqWriter.PromoteAsync`, which tags the FAQ "From a colleague's question".
- Events: `Prt.QuestionAsked`, `Prt.QuestionAnswered`, `Prt.QuestionPromoted`. Notifications: `question.asked` to the owner (link to the owner inbox), `question.answered` to the asker (link to My questions).

## Library rules added in M12 (in Lib)

- **Applicable to me** = the audience rules **or** a document the user has an attestation request for (`IAssignedDocuments`, implemented by Att).
- **External people** always get "applicable to me", whatever the query says.
- **Read audit** (AUD-01): reading a Confidential or Restricted document writes `doc.read` at most once per person and document per 30 minutes.

## API (`/api/v1/prt`)

| Endpoint | Notes |
|---|---|
| `GET /tasks?type=` | items, tabs (all + types with rows), partial |
| `GET /tasks/count` | sidebar badge |
| `GET /home` | hero, ring, my campaigns, partial |
| `GET /me/acknowledgment-states` | latest request per document: done, todo, overdue, declined |
| `POST /documents/{id}/questions` | `{clauseKey?, body}` |
| `GET /questions?role=asker|owner&status=&document=` | |
| `GET /questions/{id}`, `POST /questions/{id}/answer`, `POST /questions/{id}/promote` | |

## Screens

`/tasks`, the document page's quick actions and Ask the owner modal (side panel `prt-quick`), the owner inbox `/documents/questions` (header button `prt-owner-questions` on the owner's documents, and the notification link), My questions on `/requests?section=questions`, and the library's My acknowledgment column.
