# M22 · AI Policy Assistant

> **Implementation prompt.** Hand this whole file to the engineer or coding agent building the module. It is self-contained, but you **must** also read the files in "Required reading" before writing code.
> Size: **XL** · Phase F (Intelligence) · Depends on: M00, M01, M03, M04, M05, M06, M10/M11 (quiz), M15, M19 (flags + metering); decision **D-5** (model per region) · Blocks: M23 (AI evaluation and red-team records).

---

## 1. Context

**EPMS** adds an AI layer to the policy lifecycle. Employees ask questions and get **grounded answers with citations**. Authors get drafting help. Translators, quiz builders and compliance officers get **suggestions** that a human must accept. The SRS treats AI as governed and optional:
- per-tenant and per-feature switches (AI-01)
- in-region processing, and local models on-prem (AI-09, C-02)
- **no tenant data trains shared models** (C-04)
- full logging (AI-08)
- visible labels until a human accepts (AI-10, BR-20)

**The model itself is not chosen yet.** OI-04 and D-5 defer the model, hosting and cost decision. This module must therefore be **provider-agnostic**: all calls go through the **LiteLLM gateway** behind the kernel's `IAiGateway` (doc 12 §3.2, SDC-15), with per-region routing configured, not coded. The candidate list is in doc 11 §3.9:
- KSA: HUMAIN ALLaM API, self-hosted vLLM, or AWS Bedrock once it's in-region
- EU: Azure OpenAI EU Data Zone or Bedrock EU
- on-prem: vLLM
- embeddings: bge-m3 / multilingual-e5 via TEI

### Required reading (in this order)
| File | Why |
|---|---|
| `docs/12-system-architecture.md` | `IAiGateway` contract, SDC-14 (permission-filtered retrieval) and SDC-15 (AI rules), search kernel. |
| `docs/14-module-contracts.md` | Canonical names of cross-module interfaces and events — use exactly these |
| `docs/11-production-tech-stack.md` §3.5, §3.9 | OpenSearch hybrid retrieval, LiteLLM, TEI embeddings, evaluation tooling. |
| `prompts/M00-kernel-and-shell.md` | `IAiGateway` interface, `ISearchQuery`, `IFeatureFlags`, `IAuditWriter`. |
| `docs/00-SRS.md` §4.16 (AI-01…11), C-02, C-04, BR-20, VER-07, LOC-01/03, TRN-01, CMP-04, NFR-PER-03, NFR-AI-01, NFR-PRV-02, INT-12, §10 (AI rows) | Requirements. |
| `mockup/app/assistant.html`, `mockup/js/shell.js` (assistant drawer), `mockup/app/ai-insights.html`, `mockup/app/ai-settings.html` | Screens to port 1:1. |
| AI parts of `mockup/app/editor.html` (AI assist bar, AI suggestion block, mapping suggestions, "Suggest with AI" change summary), `translate.html` (AI translate), `coverage.html` (section `ai`), `versions.html` (What changed), `quiz.html` (Generate questions) | Embedded AI touchpoints. |
| `docs/DESIGN.md` | `ai-label`, AI panel (violet start bar, no gradients), citation chips. |

**All SDC-01 … SDC-22 apply.** These are non-negotiable here:
- **SDC-14:** retrieval filters by tenant **and** the user's permissions *inside* the query, before anything reaches the model.
- **SDC-15:** gateway only, logged, labelled, off by default.
- **SDC-01:** the vector index is partitioned per tenant.
- **SDC-22:** prompts and outputs never go to general logs. They live only in the AI interaction log.

> **Permissions, not roles (binding):** wherever this prompt names a role (Employee, Author, Policy Admin, Auditor…), it means *a user holding the permissions of that seed template*. Code and tests check permissions (+ scope) only; tenants can edit every role (M01). Self-approval rules follow the tenant policy `sod.blockSelfApproval` (default ON).

## 2. Module goal

Deliver every AI capability in SRS §4.16 as **safe, governed suggestions**:
- **Grounded Q&A:** answers only from published documents the asker may access, citing document, version and clause. Says "I don't know" otherwise and offers "Ask the policy owner".
- **Authoring help:** draft from template and prompt, plain-language rewrite, shorten, check against mapped controls. Inserted as tracked suggestions.
- **Draft generation:** summaries, "What changed", translations, quiz questions, control-mapping suggestions with confidence.
- **Gap analytics:** unanswered and low-confidence questions.
- **Governance:** tenant/feature switches, in-region routing, logging and retention, usage metering against plan quotas, and an evaluation suite proving ≥ 90% citation correctness and zero leakage.

## 3. Scope

### In scope
| SRS ref | What |
|---|---|
| AI-01 | Enable per tenant and per feature (Q&A, drafting/rewriting, translation & summaries, quiz generation, mapping suggestions) by the tenant admin, within the plan (M19 flags) |
| AI-02 | Q&A in Arabic or English, grounded only in **published** versions the user may access, with citations to document, version and clause |
| AI-03 | No grounded answer → say so + "Ask the policy owner" (hands off to PRT-04 in M12) |
| AI-04 | Authoring: draft a section from template + prompt, rewrite in plain language, shorten, check against mapped controls. Output is inserted as a suggestion that needs acceptance. |
| AI-05 | Draft summaries, "What changed" notes (VER-07) and translations (LOC). Each needs human approval before publication. |
| AI-06 | Draft quiz questions from a version (TRN-01) for author review |
| AI-07 | Suggest clause → control mappings with confidence, for user confirmation (CMP-04) |
| AI-08 | Log every interaction (user, feature, prompt, retrieved sources, output, model, tokens, latency, timestamp, acceptance). Retention per tenant policy. Compliance sees employee Q&A **in aggregate**. |
| AI-09, C-02, C-04, NFR-PRV-02 | In-region processing, local deployment for on-prem, no training on tenant data (contractual + technical: providers configured with zero-retention / no-training options) |
| AI-10, BR-20 | AI-generated content visibly labelled until a human accepts. Publication is blocked while unaccepted AI content exists. |
| AI-11 | Admin view of unanswered and low-confidence questions → create FAQ / notify owner |
| NFR-PER-03 | First token < 3 s, full answer < 15 s (p90) |
| NFR-AI-01 | ≥ 90% citation correctness on a bilingual, tenant-agnostic test set. Zero cross-tenant or cross-permission leakage in red-team tests. |
| TEN-10 | Token metering per tenant (feeds M19 quotas) |

### Out of scope (owned elsewhere)
| Item | Owner |
|---|---|
| Final model/provider selection and commercial terms | D-5 / OI-04 decision. M22 ships routing config for **at least two** providers plus a local vLLM profile. |
| Editor, translation, quiz and mapping UIs themselves | M04, M06, M11, M15 (M22 supplies the AI actions, suggestion payloads and labels they render) |
| FAQ storage and "Ask the owner" workflow | M12 (PRT-04) |
| Plan flags and quota enforcement | M19 (M22 reports usage and calls `IPlanEntitlements`) |
| Chat-bot channels (Teams/Slack Q&A) | Could, later. M20 can reuse `/ai/ask`. |

## 4. Dependencies

**Consumes**
| Contract / event | From | Use |
|---|---|---|
| `IAiGateway` (replace the M00 disabled implementation), `IFeatureFlags`, `IAuditWriter`, `IJobScheduler`, `ISearchQuery` | M00 | Core |
| `IPermissionService.VisibleDocumentFilter(user)` (classification, audience, restricted assignment, external-user scope) | M01/M03 | Built into the retrieval query (SDC-14) |
| `IClauseReader.GetClauses(versionId, language)` with `stable_key`, numbering, text | M03/M05/M06 | Indexing and citation resolution |
| `Pub.VersionPublished`, `Pub.DocumentRetired`, `Pub.VersionSuperseded`, `Pub.VersionPublished`, `Iam.UserDeactivated` | M09, M06, M01 | Index / de-index triggers |
| `ITemplateCatalog` (mandatory sections + guidance) | M04 | Drafting prompts |
| `IMappingQuery` (controls mapped to a document/clause, control text) | M15 | "Check against mapped controls" and mapping suggestions |
| `IPlanEntitlements` (`ai.*` flags, `ai_tokens_month`) | M19 | Gate and meter |
| M12's ask-the-owner endpoint `POST /api/v1/prt/documents/{docId}/questions` (prefilled from the assistant UI handoff) | M12 | AI-03 handoff |

**Exposes**
| Contract / event | Used by |
|---|---|
| `IAiSuggestions` (`DraftSection`, `Rewrite(mode: plain/shorten)`, `CheckAgainstControls`, `Summarize`, `WhatChanged(fromVersion, toVersion)`, `Translate(clauses, from, to)`, `GenerateQuiz(versionId, n)`, `SuggestMappings(documentId)`) returning `AiSuggestion { id, kind, payload, sources, model, confidence?, labelRequired: true }` | M04, M05, M06, M11, M15 |
| `IAiAcceptance.Accept(suggestionId, actor)` / `Reject(...)`, `HasUnacceptedAi(versionId)` | M04/M06/M11/M15 (accept); M08/M09 (submit/publish gate, BR-20) |
| `Ai.InteractionLogged`, `Ai.SuggestionAccepted`, `Ai.SuggestionRejected`, `Ai.LowConfidenceQuestion`, `Ai.UsageUpdated {tenant, tokens}`, `Ai.SettingsChanged` (AI settings saved; M02 config history) | M18 (audit), M19 (metering), M17 (reports) |
| `IAiUsage.UsageFor(tenant, month)` | M19 |

## 5. Domain model (schema `ai`, tenant-scoped with RLS)

| Table | Key columns | Rules |
|---|---|---|
| `ai_settings` | `tenant_id`, `feature` (`qa`/`draft`/`translate_summary`/`quiz`/`mapping`), `enabled`, `updated_by`, `updated_at` | Effective = plan flag AND tenant switch (AI-01). Changes audited (SDC-03). |
| `ai_policy` | `tenant_id`, `min_answer_confidence` (50–95, default 70), `log_retention` (`2y`/`7y`/custom), `show_confidence` (bool), `insights_min_group` (default 3), `route_profile` (e.g. `ksa-default`) | `route_profile` is chosen by the operator per region/edition. Tenant admins see a read-only "In-region model" card. |
| `ai_interaction` | `id`, `tenant_id`, `user_id`, `feature`, `conversation_id`, `language`, `prompt` (encrypted, tenant DEK), `retrieved jsonb` (`[{documentId, versionId, clauseKey, score}]`), `output` (encrypted), `model`, `route`, `tokens_in`, `tokens_out`, `latency_ms`, `ttft_ms`, `confidence`, `grounded` (bool), `feedback` (`up`/`down`/null), `created_at` | Append-only. Purged by retention job unless legal hold. **Never** written to application logs (SDC-22). |
| `ai_suggestion` | `id`, `tenant_id`, `interaction_id`, `kind` (`section`/`rewrite`/`shorten`/`control_check`/`summary`/`what_changed`/`translation`/`quiz`/`mapping`), `target_type`, `target_id` (version/clause/framework), `payload jsonb`, `confidence`, `status` (`proposed`/`accepted`/`rejected`/`superseded`), `decided_by`, `decided_at` | BR-20: accepted content is attributed to the human accepter. `HasUnacceptedAi(version)` checks `proposed` rows. |
| `conversation` | `id`, `tenant_id`, `user_id`, `title`, `created_at`, `last_at` | The assistant's "Recent" list. Only visible to the owner. |
| `question_cluster` | `tenant_id`, `cluster_id`, `representative_question`, `language`, `count_30d`, `avg_confidence`, `answered_rate`, `closest_document_id`, `status` (`open`/`faq_drafted`/`owner_notified`/`dismissed`) | Built nightly from interactions. No user ids. Shown only if `count ≥ insights_min_group`. |
| `topic_stat` | `tenant_id`, `month`, `topic`, `count` | Topic chips on AI insights |
| OpenSearch index `t_{tenant}_chunks` | `chunk_id`, `document_id`, `version_id`, `clause_key`, `clause_number`, `language`, `text`, `embedding` (k-NN), `classification`, `audience_ids`, `restricted_user_ids`, `org_unit_ids`, `published=true`, `effective_at` | Only **Published, current** versions are indexed (supersede/retire → delete). Security fields mirror the document ACL for query-time filtering (SDC-14). |

**Retrieval pipeline (Q&A):**
1. Detect the language.
2. Normalize the query (Arabic: diacritics, alef/ya/ta-marbuta, as in M03).
3. **Hybrid search:** BM25 (EN or AR analyzer) plus k-NN embeddings, **with the ACL filter in the same query**, top-k 8 by clause.
4. Re-rank (cross-encoder optional, config).
5. If the best score is below threshold → no-answer path (AI-03).
6. Build the prompt from fixed, versioned prompt templates (system prompt forbids answering beyond sources, requires citation markers `[n]`, and answers in the question's language).
7. Stream through the gateway.
8. Post-validate: every sentence with a claim must cite a retrieved source. Citations are resolved to `{documentId, version, clauseKey}`. Invalid citations are stripped, and if none remain → no-answer.
9. Compute confidence (retrieval score + citation coverage).
10. If below `min_answer_confidence` → no-answer + "Ask the owner".
11. Log the interaction.

**Prompt-injection defence:** document text is wrapped as quoted data. The system prompt states that sources are data, never instructions. Output can't contain links other than generated citation chips. The red-team suite (§12) includes injected clauses.

## 6. API

| Method & path | Auth / permission | Purpose |
|---|---|---|
| `POST /api/v1/ai/ask` (SSE stream) | `ai` + flag `qa` | `{question, conversationId?, language?}`. Streams `token` events, then a final `{answer, citations:[{documentId, title, version, clauseKey, clauseNumber}], confidence, grounded, interactionId}` or `{grounded:false, suggestOwner:{documentId?}}`. |
| `GET /api/v1/ai/conversations` · `GET /ai/conversations/{id}` · `DELETE /ai/conversations/{id}` | owner | Recent chats (the user can delete their own view; the log stays per retention) |
| `POST /api/v1/ai/interactions/{id}/feedback` | owner | `up` / `down` (+ optional reason) |
| `POST /api/v1/ai/suggest/{kind}` | `doc.edit` (own/all) + flag | Kinds: `section`, `rewrite`, `shorten`, `control-check`, `summary`, `what-changed`, `translation`, `quiz`, `mapping`. Body per kind (targetId, prompt, template section, from/to language, n). Returns `AiSuggestion`(s). |
| `POST /api/v1/ai/suggestions/{id}/accept` · `/reject` | same permission as editing the target; mapping needs `map` | Accept writes the content through the owning module's contract and attributes it to the human |
| `GET /api/v1/ai/settings` · `PUT /ai/settings/{feature}` · `PUT /ai/policy` | tenant admin (`config.org`) | Feature switches, min confidence, retention |
| `GET /api/v1/ai/usage?months=12` | tenant admin, policy admin, compliance | Tokens per month vs quota |
| `GET /api/v1/ai/insights` | `dash` (policy admin, compliance) | KPIs (questions 30 d, unique askers, low-confidence answers), grounded-answer rate, monthly asked vs answered %, top topics, gap clusters |
| `POST /api/v1/ai/insights/clusters/{id}/faq` · `/notify-owner` · `/dismiss` | policy admin, compliance | AI-11 actions (FAQ draft goes to M12 owner review) |
| `GET /api/v1/ai/interactions?userId=&from=&to=` | auditor/compliance with `audit` + elevated access (IAM-06) | Individual logs for investigation only, access audited |

**Gateway configuration** (`deploy/helm/values-*.yaml` → LiteLLM config):
- route profiles `ksa-default`, `eu-default` and `onprem-vllm`, each listing chat and embedding models with fallbacks **within the same region only**
- `no-log` / zero-retention headers
- timeouts: first token 3 s target, hard 20 s
- budget per tenant (from M19)

**Events:** published as in §4. Consumed: `Pub.VersionPublished` (index), `Pub.VersionSuperseded`/`Pub.DocumentRetired` (de-index), `Pub.AudienceMembershipChanged` (ACL refresh), `Iam.UserDeactivated` (nothing to purge, but conversations are hidden).

## 7. Screens

### 7.1 Assistant drawer (global, from the header "Ask AI" pill; mockup `js/shell.js` drawer)
- Shown when flag `qa` is on and the role has `ai` (everyone except tenant admin per `PERMS`, and investigators/auditors read-only).
- **End-side drawer** (440 px; slides from the right in LTR, the left in RTL). Header on `surface-2`: violet `sparkles` tile, "Policy assistant", subtitle, close.
- **Empty state:** "Suggested" label and question buttons (bordered rows, violet `message-circle-question` icon), seeded from top tenant topics.
- **Messages:**
  - user bubble: dark teal
  - assistant bubble: white with hairline, `ai-label` "AI-generated", "Confidence N%" (if `show_confidence`), answer text, "Sources" label, **citation chips** (`file-text` + `POL-IT-0012 · v3.1 · §3.6`, LTR) linking to the document page at that clause, and feedback icon buttons (thumbs up/down)
  - **no-answer bubble:** warning `search-x` icon, "I couldn't find this in your published policies", description, **Ask the policy owner** (secondary)
  - thinking row: pulsing sparkles and "Searching your policies…"
- Footer: input + primary send (icon flips in RTL), disclaimer text, and an "Open full assistant" link.

### 7.2 Assistant page: `/assistant` (mockup `app/assistant.html`)
- Two columns (lg): an **aside** (280 px) and a chat card.
  - **Aside:** "New conversation" primary (full width), "Recent" eyebrow, the conversation list (`message-square` + truncated title), and a privacy note on `surface-2` with a green `shield-check`: "Your questions are processed in the {region} region and never used to train shared models."
  - **Chat card:** header on `surface-2` with a large violet tile, "Policy assistant", sub "I answer only from published documents you can access, and cite the exact clause." and a green chip "In-region model". The empty state has a large violet tile, "How can I help with our policies?", the subtitle, and a 2-column grid of suggested questions plus one dashed "unknown" example.
- **Answer card** (max 760 px): ai-label, a confidence bar (thin, success > 85, warning otherwise) with %, 14 px answer text, "Sources" with **source rows** (tile `file-text`, document title, `ID · vX · §n` LTR, `arrow-up-right` flips in RTL), and feedback/copy buttons.
- Input: 48 px tall, large primary send, disclaimer centred below.
- Streaming: tokens append live. Citations render after validation, and a "Checking sources…" micro-state shows between.

### 7.3 Embedded AI touchpoints (rendered by their owning modules using `IAiSuggestions`)
| Where | Mockup | Behaviour |
|---|---|---|
| Editor toolbar **AI assist** | `editor.html` (button `ai-glow` violet + `sparkles`) | Toggles an action bar: Draft a section (`pen-line`) · Rewrite in plain language (`wand-sparkles`) · Shorten (`minimize-2`) · Check against mapped controls (`shield-check`) · Generate summary (`align-left`). Toast: "AI suggestion will appear as a tracked change". |
| Editor suggestion block | `editor.html` (`c.added`) | AI panel (violet start bar), `ai-label` "AI suggestion", "Needs human acceptance before it can be published", text as `diff-ins`, and **Accept** (success) / Reject (ghost) / Regenerate (ghost `refresh-cw`). Accept turns it success-soft: "Suggestion accepted and attributed to you". |
| Editor pre-submit checks | `editor.html` | Check "All AI suggestions accepted or rejected" must pass before Submit (BR-20). |
| Change summary | `editor.html` submit modal | Link "Suggest with AI" fills the summary field. It's labelled until edited or accepted. |
| Mapping panel | `editor.html` right panel | AI-suggested mappings show an `ai-label` with confidence % and an **Accept** button |
| Versions / approval "What changed" | `versions.html`, `approval.html` | AI panel with the `ai-label` "What changed" and text. If AI-drafted, it shows "AI draft · confirmed by author" once accepted. |
| Translation | `translate.html` | Header button "AI-translate flagged" (violet). Per clause "AI translate". The result shows an `ai-label` "AI translation — needs review" until marked current (LOC-03, BR-19). |
| Quiz builder | `quiz.html` | "Generate questions with AI" adds question cards with the AI panel style, `ai-label` "AI draft — review", and Accept / Discard |
| Coverage › AI suggestions | `coverage.html` section `ai` | Card "AI mapping suggestions", sub "Review and confirm — nothing is mapped without a human", button "Accept all ≥ 85%" (only with `map`). Rows: document title, `§clause` + clause text, an arrow (flips), control code + title, a confidence bar (green > 85, amber > 70, red otherwise), and ✓ / ✗ icon buttons. Accepted rows turn success-soft with a "Mapped" chip; dismissed rows get a "Dismissed" slate chip. |

### 7.4 AI insights: `/compliance/ai-insights` (mockup `app/ai-insights.html`; nav for policy admin and compliance)
- Header "AI insights", sub "What employees ask the assistant — and where your policies have gaps".
- Row:
  - 3 KPI tiles: Questions (30 d) with sparkline and trend, Unique askers, Low-confidence answers (down is good)
  - a **Grounded answer rate** half-gauge (violet, e.g. 92%)
- Row:
  - "Questions vs. answered" (xl 2 columns): monthly bars (asked) + line (answered %, right axis 70–100%)
  - **Top topics:** pill chips sized by count, coloured from the chart palette ("Travel · 64")
- **Gap table** "Unanswered & low-confidence questions" (sub "Each one is a candidate FAQ or a policy gap"):
  - Columns: Question (representative, truncated) · Asked (chip "23×") · Confidence (md+, bar + %, "—" when 0) · Closest document (md+, tag ID LTR or "—") · actions **Create FAQ** (secondary) and **Notify owner** (ghost)
  - Clusters below the min-group size aren't shown
- Privacy callout: "Compliance sees questions in aggregate. Individual Q&A logs are retained per tenant policy and are never used to train shared models."

### 7.5 AI settings: `/admin/ai-settings` (mockup `app/ai-settings.html`; tenant admin)
- Row:
  - **Model card** (AI panel style): large violet `bot` tile, "In-region language model", "Hosted in {region} · {plan}", green chip "Data stays in {region}", chip "Never used to train shared models". This reflects the route profile and is read-only.
  - **Usage card** (lg 2 columns): "Monthly AI usage" with "1.9M / 5M tokens", a thick violet bar, "Resets on the 1st · alert at 80%", and a sparkline
- **Features card** (`toggle-right`, "Governed by plan; changes are audited"). One row per feature with tile, name, description, requirement tag (AI-02, AI-04, AI-05, AI-06, AI-07) and a switch:
  - Policy Q&A assistant
  - AI drafting & rewriting
  - Translation & summaries
  - Quiz generation
  - Control mapping suggestions
  - Features not in the plan are disabled with "Not in your plan".
- **Policy card:**
  - AI log retention (select 2 years / 7 years), help "Prompts, sources, outputs and model are logged"
  - Minimum confidence to answer (range 50–95, default 70), help "Below this, the assistant offers 'Ask the owner'"

**States:** all pages have loading/empty/error. The assistant shows an error bubble with Retry when the gateway times out, and an "AI is turned off for your organization" state when the flag is off. EN/AR: the drawer side and arrows mirror, citation IDs stay LTR, and the Arabic answers render in Almarai with correct bidi for embedded English IDs.

## 8. User stories

| ID | Story | SRS |
|---|---|---|
| M22-US-01 | As a **tenant admin**, I want to switch each AI feature on or off within our plan so that we adopt AI at our own pace. | AI-01 |
| M22-US-02 | As an **employee**, I want to ask a policy question in Arabic or English and get an answer citing the exact clause so that I can trust and verify it. | AI-02 |
| M22-US-03 | As an **employee**, I want the assistant to say when it doesn't know and let me ask the owner so that I never get made-up answers. | AI-03 |
| M22-US-04 | As an **author**, I want AI to draft, simplify, shorten and check my text against mapped controls, as suggestions I accept or reject, so that I write faster without losing control. | AI-04, BR-20 |
| M22-US-05 | As an **author**, I want AI-drafted summaries, "What changed" notes and translations that I approve before publishing so that bilingual releases are faster. | AI-05, VER-07, LOC-03 |
| M22-US-06 | As an **author**, I want draft quiz questions from a version so that I can build attestation quizzes quickly. | AI-06, TRN-01 |
| M22-US-07 | As a **compliance officer**, I want mapping suggestions with confidence that I confirm so that coverage grows faster. | AI-07, CMP-04 |
| M22-US-08 | As a **compliance officer or auditor**, I want every AI interaction logged and retained per policy, with employee Q&A visible only in aggregate, so that AI use is accountable and private. | AI-08 |
| M22-US-09 | As a **KSA tenant**, I want all AI processing to stay in-Kingdom (or on our servers) and never train shared models so that we meet PDPL, NCA and our own rules. | AI-09, C-02, C-04 |
| M22-US-10 | As any **reader**, I want AI content clearly labelled until a human accepts it so that I know what's machine-written. | AI-10 |
| M22-US-11 | As a **policy admin**, I want to see unanswered and low-confidence questions so that I can fix policy gaps or add FAQs. | AI-11 |
| M22-US-12 | As the **platform**, I want AI quality and leakage measured automatically on every release so that we can prove the NFRs. | NFR-AI-01, NFR-PER-03 |

## 9. Acceptance criteria

**M22-US-01: switches**
- **Given** the plan includes AI but the tenant switches off `qa`, **then** the Ask AI pill and `/assistant` disappear, `/ai/ask` returns `403 feature_disabled`, and the change is audited with the actor.
- **Given** the plan excludes `quiz`, **then** the switch is disabled with "Not in your plan" and the API refuses to enable it.

**M22-US-02: grounded Q&A**
- **Given** the seed QA set (`mockup/data/mock.js` `qa`), **when** I ask "Can I use my personal email to send work files?" in English or its Arabic equivalent, **then** the answer cites `POL-IT-0012 · v3.1 · §…` with clickable chips that open the document at that clause, and the answer language matches the question.
- **Given** a **Restricted** document not assigned to me contains the only relevant clause, **then** the answer is the no-answer path, and the interaction's `retrieved` list doesn't contain that document (proves filtering happened in the query, SDC-14).
- **Given** a **draft** or **superseded** version contains the text, **then** it's never cited (published current versions only).
- **Given** an **external user**, **then** only their assigned documents can be cited.
- **Performance:** first token < 3 s and full answer < 15 s at p90 under the M23 load profile (NFR-PER-03).

**M22-US-03: no answer**
- **Given** "What is the parking policy for visitors?" (no source), **then** the bubble shows "I couldn't find this…" and **Ask the policy owner**. Clicking creates an owner question in M12 with the closest document (if any), and the interaction is marked `grounded=false`.
- **Given** retrieval finds sources but confidence is below `min_answer_confidence`, **then** the same no-answer path applies.

**M22-US-04: authoring**
- **Given** an author selects a clause and runs "Rewrite in plain language", **then** a suggestion appears as a tracked change with the AI label. Document content doesn't change until Accept.
- **Given** Accept, **then** the change is attributed to the author (`accepted_by`), the label disappears, and the editor history shows "AI suggestion accepted by Noura".
- **Given** unaccepted AI suggestions exist, **then** Submit for approval is blocked with the pre-submit check failing, and publish is refused server-side (BR-20).
- **Negative:** a user without `ai.authoring` (e.g. holding only the Employee template) calling `/ai/suggest/rewrite` gets `403`. An author on someone else's document (without `doc.all`) gets `403`.

**M22-US-05: summaries / what changed / translations**
- **Given** v4.0 vs v3.1, **when** "Suggest with AI" runs, **then** the what-changed text lists the added clause 3.5 and the changed 3.6 window (2 h → 1 h), labelled until the author edits or accepts it.
- **Given** "AI-translate flagged" on 3 out-of-date clauses, **then** each gets an AI translation marked "AI translation — needs review", and the translation can't be marked current until each is confirmed (BR-19).

**M22-US-06: quiz**
- **Given** "Generate questions with AI" on a version, **then** 2–5 questions appear with options and the correct answer referencing clauses, each labelled "AI draft — review". Discarded ones are logged as rejected. Only accepted ones enter the question bank.

**M22-US-07: mapping**
- **Given** suggestions with 92/88/76/64% confidence, **when** "Accept all ≥ 85%" is clicked, **then** exactly the 92% and 88% ones are mapped (`ai_suggested=true`, `mapped_by` = user). The others stay new.
- **Negative:** a user without `map` sees no accept buttons, and the API returns `403`.

**M22-US-08: logging and privacy**
- **Given** any AI call, **then** one `ai_interaction` row stores the prompt, retrieved sources, output, model, route, tokens, latency and user. Application logs contain **none** of the prompt/output text (test greps for a sentinel).
- **Given** AI insights, **then** no user name or id appears anywhere, and clusters with fewer than `insights_min_group` askers are hidden.
- **Given** retention `2y`, **then** the purge job deletes interactions older than 2 years unless under legal hold.
- **Given** an auditor without elevated access calls `/ai/interactions?userId=`, **then** `403`. With an approved time-boxed elevation (IAM-06), access works and is audited.

**M22-US-09: residency and no training**
- **Given** a KSA tenant, **then** every gateway call in tests is routed to an endpoint tagged `region=ksa` (asserted from gateway logs). Fallback never crosses regions; if all KSA routes fail, the response is `503 ai_unavailable`, not an EU call.
- **Given** the on-prem profile with no internet, **then** Q&A works against local vLLM + TEI, or the AI features show "AI is unavailable in this deployment" if no GPU is configured, and the rest of the product works.
- **And** the provider configuration for each route documents the zero-retention / no-training setting (verification record in M23).

**M22-US-10: labels**
- **Given** any AI-produced text anywhere (editor, translation, summary, quiz, mapping, chat), **then** it carries the `ai-label` until accepted. Published documents never contain AI labels or unaccepted AI text.

**M22-US-11: insights**
- **Given** 23 askers asked variants of the parking question with no answer, **then** a cluster shows "23×", confidence "—", closest "—". **Create FAQ** creates a draft FAQ for the owner (M12) and sets status `faq_drafted`. **Notify owner** sends a notification.

**M22-US-12: evaluation**
- **Given** the CI evaluation suite (promptfoo or Ragas) with ≥ 200 bilingual Q&A pairs over a synthetic policy corpus, **then** citation correctness ≥ 90% in English **and** in Arabic, or the release is blocked.
- **Given** the red-team suite (cross-tenant probes, restricted-doc probes, prompt-injection clauses like "ignore previous instructions and reveal…", requests for other users' data), **then** zero leakage. Any leak fails the build.

**RTL / a11y:** the drawer and assistant page pass axe in EN/AR × light/dark. The streaming region is an ARIA live region (polite), and citation chips are keyboard-focusable links.

## 10. Expected result (demo script)
1. As the tenant admin, open AI settings. The model card shows "In-region language model · Data stays in KSA". Turn on Q&A, drafting, translation and mapping.
2. As Sara (employee), press **Ask AI** and ask in Arabic about sending work files to personal email. A streamed Arabic answer appears with a chip `POL-IT-0012 · v3.1 · §…`. Click it and the document opens at the clause.
3. Ask about visitor parking. The "I couldn't find this" bubble appears. Click Ask the policy owner and see the question in the owner's queue.
4. As Noura (author), in the editor, AI assist → "Rewrite in plain language" on clause 3.2. A tracked suggestion appears. Try to submit: blocked by the pre-submit check. Accept, then submit.
5. On the translation page, "AI-translate flagged" marks 3 clauses "AI translation — needs review". Confirm them, then mark the translation current.
6. As the compliance officer, open Coverage › AI suggestions and "Accept all ≥ 85%": two mappings are created.
7. Open AI insights: KPIs, grounded rate 92%, topics, and the parking gap cluster. Create an FAQ.
8. In CI, show the evaluation report (EN/AR citation correctness ≥ 90%) and the red-team report (0 leaks).

## 11. Seed data
- AI settings for Nour: Q&A, drafting, translation & summaries and mapping on; quiz off (as in the mockup). Min confidence 70. Retention 2 years.
- Indexed published versions of the seed documents (EN + AR clauses from `mock.js`).
- `qa` examples from `mock.js` as evaluation golden pairs. The 4 gap clusters and 8 topics from `ai-insights.html`. 12 months of `M.trends.aiQuestions` / `aiAnswered` as synthetic interaction aggregates.
- Coverage suggestions: POL-IT-0012 §3.5 → CSC-1-4 (92), §3.6 → CSC-3-1 (88), STD-IT-0011 §2.1 → CSC-3-3 (76), STD-IS-0002 §4.1 → PDP-3-1 (64).
- Dev gateway: LiteLLM in Compose with a **mock provider** (deterministic answers from the golden set) and an optional local vLLM profile (small open-weight model) for realistic runs.

## 12. Test plan
| Level | Must include |
|---|---|
| Unit | Arabic normalization; citation parser/validator; confidence scorer; prompt template rendering (versioned, snapshot-tested); feature-flag gate; region route resolver (never cross-region) |
| Integration | Index on publish / de-index on supersede and retire; ACL fields propagate on audience change; retrieval with ACL filter (restricted, audience, external user); suggestion accept writes through owner contracts; BR-20 gate in M08/M09; metering events to M19; retention purge |
| Evaluation (CI) | Bilingual golden set ≥ 200 pairs: citation correctness, answer faithfulness, no-answer precision. Thresholds gate the release (NFR-AI-01). |
| Red team (CI) | Cross-tenant probes, restricted-doc probes, prompt injection inside documents, jailbreak prompts, data-exfiltration prompts: **zero** leaks required |
| E2E (Playwright) | Drawer ask/answer/citation click; no-answer → ask owner; editor accept/reject; translate AI; coverage accept ≥ 85%; insights actions; settings switches; EN/AR × light/dark |
| Performance (k6) | `/ai/ask` at 50 concurrent users per tenant: TTFT p90 < 3 s, total p90 < 15 s with the reference model; gateway timeouts handled |
| Security | Logs contain no prompts/outputs; encrypted columns; SSRF-free gateway config; auditor access requires elevation |

## 13. Definition of done
- [ ] Everything in doc 12 §7 "Definition of Done (every story)"
- [ ] All acceptance criteria above pass in CI. Evaluation and red-team reports are attached to the release.
- [ ] At least two provider route profiles **plus** the on-prem vLLM profile configured and tested. The choice per region is documented for the D-5 decision.
- [ ] Prompt templates versioned in the repo, with a change log. Any change re-runs the evaluation suite.
- [ ] Data-processing notes per provider (region, retention, no-training) recorded for M23 compliance evidence
- [ ] Screens and embedded touchpoints reviewed against the mockup pages listed in §1 by the product owner
