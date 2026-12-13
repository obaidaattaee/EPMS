-- Training and quizzes (M11): one knowledge check per document version with its questions and options, attempts (immutable once
-- submitted), extra attempts granted by the owner, learning aids (summary, highlights, FAQ) and LMS links with completions.
CREATE SCHEMA IF NOT EXISTS trn;
GRANT USAGE ON SCHEMA trn TO epms_app;

CREATE TABLE trn.quiz (
    id                uuid PRIMARY KEY,
    tenant_id         uuid NOT NULL REFERENCES kernel.tenant(id),
    version_id        uuid NOT NULL,
    document_id       uuid NOT NULL,
    pass_mark         int NOT NULL DEFAULT 80 CHECK (pass_mark BETWEEN 50 AND 100 AND pass_mark % 5 = 0),
    attempts_allowed  int CHECK (attempts_allowed IS NULL OR attempts_allowed BETWEEN 1 AND 10),
    randomize         boolean NOT NULL DEFAULT true,
    draw_from_bank    boolean NOT NULL DEFAULT false,
    draw_count        int CHECK (draw_count IS NULL OR draw_count >= 1),
    status            text NOT NULL DEFAULT 'draft' CHECK (status IN ('draft', 'ready')),
    frozen            boolean NOT NULL DEFAULT false,
    updated_by        uuid,
    updated_at        timestamptz NOT NULL,
    version           bigint NOT NULL DEFAULT 1,
    UNIQUE (tenant_id, version_id)
);

CREATE TABLE trn.question (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    quiz_id      uuid NOT NULL REFERENCES trn.quiz(id),
    "order"      int NOT NULL,
    type         text NOT NULL CHECK (type IN ('single', 'multi', 'tf')),
    text_en      text NOT NULL,
    text_ar      text,
    clause_key   text,
    in_bank      boolean NOT NULL DEFAULT true,
    source       text NOT NULL DEFAULT 'human' CHECK (source IN ('human', 'ai')),
    ai_model     text,
    accepted_by  uuid,
    accepted_at  timestamptz
);
CREATE INDEX question_quiz ON trn.question (quiz_id, "order");

CREATE TABLE trn.question_option (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    question_id  uuid NOT NULL REFERENCES trn.question(id) ON DELETE CASCADE,
    "order"      int NOT NULL,
    text_en      text NOT NULL,
    text_ar      text,
    is_correct   boolean NOT NULL DEFAULT false
);
CREATE INDEX option_question ON trn.question_option (question_id, "order");

-- A published version's quiz is frozen (B5): settings, questions and options can't change any more.
CREATE FUNCTION trn.quiz_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' AND OLD.frozen THEN
        RAISE EXCEPTION 'the quiz of a published version is frozen' USING ERRCODE = '42501';
    END IF;
    RETURN COALESCE(NEW, OLD);
END $$;
CREATE TRIGGER quiz_frozen BEFORE UPDATE OR DELETE ON trn.quiz FOR EACH ROW EXECUTE FUNCTION trn.quiz_frozen();

CREATE FUNCTION trn.question_frozen() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE q uuid;
BEGIN
    IF TG_TABLE_NAME = 'question' THEN
        q := COALESCE(NEW.quiz_id, OLD.quiz_id);
    ELSE
        SELECT quiz_id INTO q FROM trn.question WHERE id = COALESCE(NEW.question_id, OLD.question_id);
    END IF;
    IF EXISTS (SELECT 1 FROM trn.quiz WHERE id = q AND frozen) THEN
        RAISE EXCEPTION 'the quiz of a published version is frozen' USING ERRCODE = '42501';
    END IF;
    RETURN COALESCE(NEW, OLD);
END $$;
CREATE TRIGGER question_frozen BEFORE INSERT OR UPDATE OR DELETE ON trn.question FOR EACH ROW EXECUTE FUNCTION trn.question_frozen();
CREATE TRIGGER option_frozen BEFORE INSERT OR UPDATE OR DELETE ON trn.question_option FOR EACH ROW EXECUTE FUNCTION trn.question_frozen();

CREATE TABLE trn.attempt (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    quiz_id         uuid NOT NULL REFERENCES trn.quiz(id),
    version_id      uuid NOT NULL,
    document_id     uuid NOT NULL,
    user_id         uuid NOT NULL,
    attestation_id  uuid,
    preview         boolean NOT NULL DEFAULT false,
    started_at      timestamptz NOT NULL,
    submitted_at    timestamptz,
    question_ids    uuid[] NOT NULL,
    option_order    jsonb NOT NULL DEFAULT '{}',
    answers         jsonb,
    correct_ids     uuid[],
    score           int CHECK (score IS NULL OR score BETWEEN 0 AND 100),
    passed          boolean,
    language        text NOT NULL CHECK (language IN ('en', 'ar')),
    CHECK ((submitted_at IS NULL) = (score IS NULL) AND (score IS NULL) = (passed IS NULL))
);
CREATE INDEX attempt_user_version ON trn.attempt (user_id, version_id) WHERE NOT preview;
CREATE INDEX attempt_version ON trn.attempt (version_id) WHERE submitted_at IS NOT NULL AND NOT preview;

-- Attempts are evidence: never deleted, and a submitted attempt never changes.
CREATE FUNCTION trn.attempt_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'quiz attempts are never deleted' USING ERRCODE = '42501';
    END IF;
    IF OLD.submitted_at IS NOT NULL THEN
        RAISE EXCEPTION 'a submitted quiz attempt is immutable' USING ERRCODE = '42501';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER attempt_immutable BEFORE UPDATE OR DELETE ON trn.attempt FOR EACH ROW EXECUTE FUNCTION trn.attempt_immutable();

CREATE TABLE trn.extra_attempt (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    version_id  uuid NOT NULL,
    user_id     uuid NOT NULL,
    granted_by  uuid NOT NULL,
    reason      text NOT NULL,
    granted_at  timestamptz NOT NULL
);
CREATE INDEX extra_attempt_user ON trn.extra_attempt (user_id, version_id);

CREATE TABLE trn.learning_aid (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    version_id   uuid NOT NULL,
    kind         text NOT NULL CHECK (kind IN ('summary', 'highlights', 'faq_item')),
    "order"      int NOT NULL DEFAULT 0,
    q_en         text,
    q_ar         text,
    text_en      text NOT NULL,
    text_ar      text,
    source       text NOT NULL DEFAULT 'human' CHECK (source IN ('human', 'ai', 'promoted_question')),
    ai_model     text,
    accepted_by  uuid,
    accepted_at  timestamptz,
    source_ref   text,
    CHECK (kind <> 'faq_item' OR q_en IS NOT NULL)
);
CREATE INDEX learning_aid_version ON trn.learning_aid (version_id, kind, "order");

CREATE TABLE trn.lms_link (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id           uuid NOT NULL,
    title_en              text NOT NULL,
    title_ar              text,
    url                   text NOT NULL CHECK (url LIKE 'https://%'),
    kind                  text NOT NULL DEFAULT 'url' CHECK (kind IN ('url', 'lti13')),
    lti_registration_id   uuid,
    required_before_ack   boolean NOT NULL DEFAULT false,
    created_at            timestamptz NOT NULL
);
CREATE INDEX lms_link_document ON trn.lms_link (document_id);

CREATE TABLE trn.lms_completion (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    lms_link_id   uuid NOT NULL REFERENCES trn.lms_link(id),
    user_id       uuid NOT NULL,
    completed_at  timestamptz NOT NULL,
    score         int CHECK (score IS NULL OR score BETWEEN 0 AND 100),
    source        text NOT NULL DEFAULT 'api',
    external_ref  text NOT NULL,
    UNIQUE (lms_link_id, user_id, external_ref)
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['quiz', 'question', 'question_option', 'attempt', 'extra_attempt', 'learning_aid', 'lms_link', 'lms_completion'] LOOP
        EXECUTE format('ALTER TABLE trn.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE trn.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON trn.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON trn.%I TO epms_app', t);
    END LOOP;
END $$;
-- Builders delete questions, options and learning aids of unfrozen quizzes; attempts, quizzes and completions are never deleted.
GRANT DELETE ON trn.question, trn.question_option, trn.learning_aid, trn.lms_link TO epms_app;
