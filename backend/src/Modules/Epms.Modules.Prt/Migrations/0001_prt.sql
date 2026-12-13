-- Employee portal (M12): questions to a document's owner (PRT-04). Favourites and recently viewed stay in lib (M03, LIB-09); the task feed
-- is computed per request from the modules' task sources, so nothing else is stored here.
CREATE SCHEMA IF NOT EXISTS prt;
GRANT USAGE ON SCHEMA prt TO epms_app;

CREATE TABLE prt.owner_question (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id      uuid NOT NULL,
    version_id       uuid NOT NULL,
    clause_key       text,
    clause_number    text,
    asker_id         uuid NOT NULL,
    body             text NOT NULL CHECK (length(body) BETWEEN 5 AND 2000),
    language         text NOT NULL CHECK (language IN ('en', 'ar')),
    status           text NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'answered', 'closed')),
    answer_body      text CHECK (answer_body IS NULL OR length(answer_body) <= 4000),
    answered_by      uuid,
    answered_at      timestamptz,
    promoted_faq_id  uuid,
    created_at       timestamptz NOT NULL,
    CHECK ((status = 'answered') = (answer_body IS NOT NULL AND answered_at IS NOT NULL) OR status = 'closed')
);
CREATE INDEX owner_question_document ON prt.owner_question (tenant_id, document_id, status);
CREATE INDEX owner_question_asker ON prt.owner_question (tenant_id, asker_id, created_at DESC);

ALTER TABLE prt.owner_question ENABLE ROW LEVEL SECURITY;
ALTER TABLE prt.owner_question FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON prt.owner_question USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
-- Questions are kept: they are answered or closed, never deleted.
GRANT SELECT, INSERT, UPDATE ON prt.owner_question TO epms_app;
