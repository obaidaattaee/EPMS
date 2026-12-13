-- Attestation and campaigns (M10): attestation requests with read progress, campaigns, the reminder log (idempotency for the daily
-- sweep), disciplinary cases (ATT-13), statement templates and HR-link settings per document type, and interim quiz results (until M11).
CREATE SCHEMA IF NOT EXISTS att;
GRANT USAGE ON SCHEMA att TO epms_app;

CREATE TABLE att.campaign (
    id                uuid PRIMARY KEY,
    tenant_id         uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en           text NOT NULL,
    name_ar           text,
    status            text NOT NULL CHECK (status IN ('draft', 'active', 'completed', 'cancelled')),
    kind              text NOT NULL CHECK (kind IN ('fixed', 'rolling')),
    audience_rule_id  uuid,
    audience          jsonb NOT NULL DEFAULT '[]',
    audience_count    int NOT NULL DEFAULT 0,
    starts_on         date NOT NULL,
    due_on            date,
    rolling_days      int CHECK (rolling_days IS NULL OR rolling_days BETWEEN 1 AND 365),
    created_by        uuid,
    created_at        timestamptz NOT NULL,
    version           bigint NOT NULL DEFAULT 1,
    CHECK ((kind = 'fixed' AND due_on IS NOT NULL) OR (kind = 'rolling' AND rolling_days IS NOT NULL))
);

CREATE TABLE att.campaign_item (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    campaign_id uuid NOT NULL REFERENCES att.campaign(id),
    document_id uuid NOT NULL,
    PRIMARY KEY (campaign_id, document_id)
);

CREATE TABLE att.attestation (
    id                        uuid PRIMARY KEY,
    tenant_id                 uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id                   uuid NOT NULL,
    document_id               uuid NOT NULL,
    version_id                uuid NOT NULL,
    version_label             text NOT NULL,
    publication_id            uuid,
    campaign_id               uuid REFERENCES att.campaign(id),
    status                    text NOT NULL CHECK (status IN ('assigned', 'in_progress', 'completed', 'declined', 'overdue', 'cancelled')),
    assigned_at               timestamptz NOT NULL,
    due_at                    timestamptz NOT NULL,
    source                    text NOT NULL CHECK (source IN ('publication', 'joiner', 'periodic', 'campaign', 'offline')),
    opened_at                 timestamptz,
    read_proof_met_at         timestamptz,
    completed_at              timestamptz,
    late                      boolean NOT NULL DEFAULT false,
    language                  text,
    ip                        inet,
    user_agent                text,
    statement_text            text,
    statement_hash            text,
    quiz_score                int,
    quiz_attempt_id           uuid,
    offline                   boolean NOT NULL DEFAULT false,
    offline_evidence_file_id  uuid,
    offline_recorded_by       uuid,
    offline_note              text,
    decline_reason            text,
    cancel_reason             text CHECK (cancel_reason IS NULL OR cancel_reason IN ('superseded_by_major', 'user_left', 'document_retired', 'left_audience', 'campaign_cancelled')),
    cancelled_at              timestamptz,
    escalation_level          int NOT NULL DEFAULT 0,
    reminders_sent            int NOT NULL DEFAULT 0,
    last_reminded_at          timestamptz,
    -- BR-16: kept at least seven years after completion, whatever the document's retention.
    retain_until              date,
    version                   bigint NOT NULL DEFAULT 1
);
-- One open request per person and version (also the idempotency guard for redelivered events).
CREATE UNIQUE INDEX attestation_open ON att.attestation (user_id, version_id) WHERE status IN ('assigned', 'in_progress', 'overdue');
CREATE INDEX attestation_user ON att.attestation (tenant_id, user_id, status);
CREATE INDEX attestation_document ON att.attestation (tenant_id, document_id, status);
CREATE INDEX attestation_campaign ON att.attestation (campaign_id, status) WHERE campaign_id IS NOT NULL;
CREATE INDEX attestation_due ON att.attestation (tenant_id, due_at) WHERE status IN ('assigned', 'in_progress', 'overdue');

-- SDC-04: a completed or declined attestation is evidence. Nothing changes after that, and rows are never deleted.
CREATE FUNCTION att.attestation_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'attestations are never deleted' USING ERRCODE = '42501';
    END IF;
    IF OLD.status IN ('completed', 'declined') THEN
        RAISE EXCEPTION 'a completed or declined attestation is immutable' USING ERRCODE = '42501';
    END IF;
    IF OLD.status = 'cancelled' AND NEW.status <> 'cancelled' THEN
        RAISE EXCEPTION 'a cancelled attestation cannot reopen' USING ERRCODE = '42501';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER attestation_immutable BEFORE UPDATE OR DELETE ON att.attestation FOR EACH ROW EXECUTE FUNCTION att.attestation_immutable();

CREATE TABLE att.read_progress (
    tenant_id           uuid NOT NULL REFERENCES kernel.tenant(id),
    attestation_id      uuid PRIMARY KEY REFERENCES att.attestation(id),
    max_scroll_pct      int NOT NULL DEFAULT 0 CHECK (max_scroll_pct BETWEEN 0 AND 100),
    active_seconds      int NOT NULL DEFAULT 0,
    attachments_opened  uuid[] NOT NULL DEFAULT '{}',
    last_heartbeat_at   timestamptz
);

CREATE TABLE att.reminder_log (
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    attestation_id  uuid NOT NULL REFERENCES att.attestation(id),
    kind            text NOT NULL CHECK (kind IN ('before_due', 'due', 'overdue_repeat', 'esc_manager', 'esc_head', 'manual', 'bulk', 'campaign')),
    seq             int NOT NULL DEFAULT 0,
    sent_at         timestamptz NOT NULL,
    sent_by         uuid,
    recipient_id    uuid
);
-- Scheduled kinds are sent once each (att:{id}:{kind}:{n}); manual, bulk and campaign reminders may repeat.
CREATE UNIQUE INDEX reminder_log_once ON att.reminder_log (attestation_id, kind, seq) WHERE kind IN ('before_due', 'due', 'overdue_repeat', 'esc_manager', 'esc_head');
CREATE INDEX reminder_log_att ON att.reminder_log (attestation_id);

CREATE TABLE att.disciplinary_setting (
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    type_code       text NOT NULL,
    enabled         boolean NOT NULL DEFAULT false,
    threshold_days  int NOT NULL DEFAULT 30 CHECK (threshold_days BETWEEN 1 AND 365),
    channel         text NOT NULL DEFAULT 'notification' CHECK (channel IN ('notification', 'webhook', 'hr_integration')),
    webhook_url     text,
    webhook_secret  text,
    version         bigint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, type_code)
);

CREATE TABLE att.disciplinary_case (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    attestation_id  uuid NOT NULL REFERENCES att.attestation(id),
    trigger         text NOT NULL CHECK (trigger IN ('overdue_threshold', 'declined')),
    channel         text NOT NULL CHECK (channel IN ('notification', 'webhook', 'hr_integration')),
    status          text NOT NULL CHECK (status IN ('pending', 'sent', 'failed')),
    attempts        int NOT NULL DEFAULT 0,
    last_error      text,
    created_at      timestamptz NOT NULL,
    sent_at         timestamptz
);
CREATE UNIQUE INDEX disciplinary_case_once ON att.disciplinary_case (attestation_id, trigger);

CREATE TABLE att.statement_template (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    type_code  text NOT NULL,
    text_en    text NOT NULL,
    text_ar    text NOT NULL,
    PRIMARY KEY (tenant_id, type_code)
);

-- Interim quiz results until M11 owns quizzes (IQuizGate). One row per pass on a version.
CREATE TABLE att.quiz_result (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id     uuid NOT NULL,
    version_id  uuid NOT NULL,
    score       int NOT NULL CHECK (score BETWEEN 0 AND 100),
    passed      boolean NOT NULL,
    taken_at    timestamptz NOT NULL
);
CREATE INDEX quiz_result_user ON att.quiz_result (user_id, version_id);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['campaign', 'campaign_item', 'attestation', 'read_progress', 'reminder_log', 'disciplinary_setting', 'disciplinary_case',
        'statement_template', 'quiz_result'] LOOP
        EXECUTE format('ALTER TABLE att.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE att.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON att.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON att.%I TO epms_app', t);
    END LOOP;
END $$;
-- Evidence is never deleted by the app; only the operational tables allow DELETE.
GRANT DELETE ON att.campaign_item, att.statement_template, att.read_progress TO epms_app;
