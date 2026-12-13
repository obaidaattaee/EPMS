# Training & quizzes (M11, schema `trn`)

This module adds a knowledge check, learning aids and training links to a document version:
- the quiz builder (single, multiple and true/false questions, each tied to a clause), with pass mark, attempts, randomisation and a question bank;
- the runner, scored on the server, with attempt limits, a final-failure notice and extra attempts granted with a reason;
- the attestation gate (BR-21): an employee must pass the required quiz before acknowledging;
- quiz statistics: pass rate, average score, % correct per question, people out of attempts;
- a "Summary & FAQ" tab: a summary, key points and an FAQ in English and Arabic, with AI drafts the author accepts or discards;
- LMS course links and completions recorded through an API scope.

SRS: TRN-01…08, BR-21. Contracts (doc 14): it implements `IQuizGate` (M10) and `IKnowledgeCheck` (M09); it exposes `IQuizDraftSink`, `ILearningDraftSink` and `IFaqWriter` for the AI assistant (M14).

## Model

- **Quiz** (`quiz`). One per version, with `pass_mark` (50–100 in steps of 5), `attempts_allowed` (1–10 or null for unlimited), `randomize`, `draw_from_bank`, `draw_count`, `status` (draft | ready) and `frozen`.
  - The quiz can be edited while its version is draft, in review or approved.
  - Publishing the version freezes it (`Pub.VersionPublished` handler). The `quiz_frozen` and `question_frozen` triggers then refuse changes to the quiz, its questions and its options.
- **Question** (`question`, `question_option`). English and Arabic text, `clause_key` (the stable clause key, so it survives renumbering) and `in_bank`. `source` is human or ai.
  - An AI draft (`source = ai`, `accepted_by` null) is not served and keeps the quiz from being ready until the author accepts or discards it.
- **Attempt** (`attempt`). Records the served question ids, the option order, the answers, `correct_ids`, the score and whether it passed, plus `preview` for the editors' try-out.
  - An unsubmitted attempt is reused, so a reload never redraws the questions.
  - Once submitted, an attempt is immutable (`attempt_immutable` trigger).
- **Extra attempt** (`extra_attempt`). Granted by the owner or by a holder of `pub.publish_retire:all`, with a reason of 10–500 characters. Audited.
- **Learning aid** (`learning_aid`). The summary, key points and FAQ items in English and Arabic. `source` is human, ai or promoted_question; AI drafts wait for review.
- **LMS** (`lms_link`, `lms_completion`). A course link per document: https only, LTI 1.3 waits for M20. Completions are unique per link, user and external reference.

## Rules (pure, `Domain/Rules.cs`)

- **Validation.** Each type has its own option rules; a correct answer is required. The text limit is 1,000 characters. When the document is bilingual, Arabic text is required: `missing_translation:ar`.
- **Ready.** No errors, at least one accepted question, and no AI drafts pending.
- **Scoring.** Multiple choice needs the exact set of correct options; single choice and true/false need exactly one chosen option, and it must be correct. The score is rounded half away from zero.
- **Attempts left.** `allowed + grants − used`; null means unlimited.

## API (`/api/v1/trn`)

| Area | Endpoints |
|---|---|
| Builder | `GET /documents/{id}/quiz?version=`, `GET/PUT /versions/{v}/quiz`, `POST …/questions/{q}/accept`, `POST …/questions/{q}/discard`, `POST …/copy-from/{prev}` |
| Statistics | `GET /versions/{v}/quiz/stats`, `POST /versions/{v}/users/{u}/extra-attempt` |
| Runner | `POST /versions/{v}/attempts` (`{preview, language}`), `POST /attempts/{id}/submit` (idempotent by key) |
| Learning | `GET /documents/{id}/learning`, `GET /versions/{v}/learning`, `GET /versions/{v}/learning/edit`, `PUT /versions/{v}/learning`, `POST /learning/{id}/accept`, `POST /learning/{id}/discard` |
| LMS | `GET/POST /documents/{id}/lms-links`, `DELETE /documents/{id}/lms-links/{l}`, `POST /lms/completions` (scope `trn.completions.write`; 201 the first time, 200 on a repeat) |

The answers are never sent with the questions. The review (correct options) is returned only after a pass or in a preview.

## Imports (SDC-24)

| Importer | Permission | Row | Natural key |
|---|---|---|---|
| `trn.questions` | `doc.edit`, plus edit rights on each version in the file (checked when the dry run and the commit are requested) | document, optional version (default: the working version), type, question EN/AR, options EN/AR separated by `\|`, correct option numbers, clause key | document, version and English text; a rerun is unchanged |
| `trn.lms_completions` | `trn.completions.write` | e-mail, document, course address, completion date, score, LMS record ID | course, person and record ID, the same key as the API |

Unknown documents, people and courses, and locked quizzes, are row errors in the dry run.

## Events and notifications

- Publishes `Trn.QuizAttempted`, `Trn.QuizPassed`, `Trn.QuizFailedFinal` and `Trn.LmsCompletionRecorded`.
- When someone runs out of attempts, `quiz.failed_max_attempts` goes to the owner and to holders of `pub.publish_retire:all`, in their own language.

## Screens (`apps/web/src/modules/trn`)

- **Quiz builder** (`/documents/:code/quiz`). On a locked published version it offers to open the newer working version; on a new draft it offers to copy the previous version's questions.
- **Knowledge check modal.** Opened from the acknowledge panel, or as a preview from the builder.
- **Statistics drawer**, the **Summary & FAQ** document tab, the **Learning** editor panel, and the quiz row of the publish wizard (ready or not, required toggle, edit link).
