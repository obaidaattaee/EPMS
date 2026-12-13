-- Review and lifecycle (M13): review schedules and cycles (REV-01..04), reminders sent once each (SDC-07), ownership transfers (REV-06,
-- BR-12), retention rules, legal holds and the retention log (REV-05, NFR-RET-01).
CREATE SCHEMA IF NOT EXISTS rev;
GRANT USAGE ON SCHEMA rev TO epms_app;

CREATE TABLE rev.review_schedule (
    tenant_id         uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id       uuid NOT NULL,
    frequency_months  int NOT NULL CHECK (frequency_months BETWEEN 1 AND 120),
    frequency_source  text NOT NULL CHECK (frequency_source IN ('type_default', 'override')),
    override_reason   text,
    anchor_date       date NOT NULL,
    next_review_date  date NOT NULL,
    updated_at        timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, document_id)
);
CREATE INDEX review_schedule_next ON rev.review_schedule (tenant_id, next_review_date);

CREATE TABLE rev.review_cycle (
    id                   uuid PRIMARY KEY,
    tenant_id            uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id          uuid NOT NULL,
    due_date             date NOT NULL,
    status               text NOT NULL CHECK (status IN ('open', 'completed', 'cancelled')),
    -- none, d{n} (n days before the date, from the tenant's rule), due, escalated. Only moves forward.
    stage                text NOT NULL CHECK (stage IN ('none', 'due', 'escalated') OR stage ~ '^d[0-9]+$'),
    stage_rank           int NOT NULL DEFAULT 0,
    owner_id_at_open     uuid NOT NULL,
    escalated_to         uuid[] NOT NULL DEFAULT '{}',
    opened_at            timestamptz NOT NULL,
    completed_at         timestamptz,
    outcome              text CHECK (outcome IN ('no_change', 'minor', 'major', 'retire')),
    pending_outcome      text CHECK (pending_outcome IN ('minor', 'major', 'retire')),
    notes                text CHECK (notes IS NULL OR length(notes) <= 2000),
    decided_by           uuid,
    decided_at           timestamptz,
    revision_version_id  uuid,
    retirement_id        uuid,
    stage_before_retire  text,
    version              bigint NOT NULL DEFAULT 1,
    CHECK ((status = 'completed') = (outcome IS NOT NULL AND completed_at IS NOT NULL))
);
-- One open cycle per document (§5).
CREATE UNIQUE INDEX review_cycle_one_open ON rev.review_cycle (tenant_id, document_id) WHERE status = 'open';
CREATE INDEX review_cycle_due ON rev.review_cycle (tenant_id, status, due_date);
CREATE INDEX review_cycle_document ON rev.review_cycle (tenant_id, document_id, due_date DESC);

-- SDC-04: a completed outcome never changes.
CREATE OR REPLACE FUNCTION rev.guard_cycle() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status = 'completed' AND (NEW.status, NEW.outcome, NEW.notes, NEW.decided_by, NEW.decided_at, NEW.completed_at)
        IS DISTINCT FROM (OLD.status, OLD.outcome, OLD.notes, OLD.decided_by, OLD.decided_at, OLD.completed_at) THEN
        RAISE EXCEPTION 'immutable_review_outcome: cycle % is completed', OLD.id USING ERRCODE = 'insufficient_privilege';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER review_cycle_guard BEFORE UPDATE ON rev.review_cycle FOR EACH ROW EXECUTE FUNCTION rev.guard_cycle();

CREATE TABLE rev.reminder_log (
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    idempotency_key  text NOT NULL,
    cycle_id         uuid NOT NULL REFERENCES rev.review_cycle(id),
    stage            text NOT NULL,
    recipient_id     uuid NOT NULL,
    kind             text NOT NULL CHECK (kind IN ('reminder', 'escalation', 'manual')),
    on_day           date NOT NULL,
    sent_at          timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, idempotency_key)
);
CREATE INDEX reminder_log_cycle ON rev.reminder_log (tenant_id, cycle_id);
CREATE INDEX reminder_log_manual ON rev.reminder_log (tenant_id, recipient_id, sent_at) WHERE kind = 'manual';

CREATE TABLE rev.ownership_transfer (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id   uuid NOT NULL,
    from_user     uuid NOT NULL,
    to_user       uuid,
    reason        text NOT NULL CHECK (reason IN ('leaver', 'mover', 'manual')),
    due_by        date NOT NULL,
    status        text NOT NULL CHECK (status IN ('pending', 'done', 'failed')),
    created_at    timestamptz NOT NULL,
    executed_at   timestamptz,
    last_alert_on date,
    error         text
);
CREATE INDEX ownership_transfer_status ON rev.ownership_transfer (tenant_id, status, due_by);
CREATE INDEX ownership_transfer_document ON rev.ownership_transfer (tenant_id, document_id);

-- Per document type: archive period and whether owners may override the review frequency (M02 has no such fields; D-M13-3).
CREATE TABLE rev.type_rule (
    tenant_id              uuid NOT NULL REFERENCES kernel.tenant(id),
    type_code              text NOT NULL,
    archive_after_months   int NOT NULL CHECK (archive_after_months BETWEEN 1 AND 1200),
    owner_override         boolean NOT NULL,
    updated_at             timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, type_code)
);

CREATE TABLE rev.retention_policy_snapshot (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    type_code             text NOT NULL,
    archive_after_months  int NOT NULL,
    purge_after_months    int NOT NULL,
    effective_from        timestamptz NOT NULL
);
CREATE INDEX retention_policy_snapshot_type ON rev.retention_policy_snapshot (tenant_id, type_code, effective_from DESC);

CREATE TABLE rev.legal_hold (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en       text NOT NULL CHECK (length(name_en) BETWEEN 3 AND 200),
    name_ar       text CHECK (name_ar IS NULL OR length(name_ar) <= 200),
    matter_ref    text CHECK (matter_ref IS NULL OR length(matter_ref) <= 100),
    scope_type    text NOT NULL CHECK (scope_type IN ('document', 'document_type', 'org_unit', 'tenant')),
    scope_ref     text,
    reason        text NOT NULL CHECK (length(reason) BETWEEN 10 AND 2000),
    placed_by     uuid NOT NULL,
    placed_at     timestamptz NOT NULL,
    released_by   uuid,
    released_at   timestamptz,
    release_reason text,
    CHECK ((scope_type = 'tenant') = (scope_ref IS NULL)),
    CHECK ((released_at IS NULL) = (released_by IS NULL))
);
CREATE INDEX legal_hold_active ON rev.legal_hold (tenant_id) WHERE released_at IS NULL;

CREATE TABLE rev.retention_action (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    job_run_id    uuid NOT NULL,
    version_id    uuid NOT NULL,
    document_id   uuid NOT NULL,
    document_code text NOT NULL,
    version_label text,
    action        text NOT NULL CHECK (action IN ('archive', 'purge', 'skipped_hold')),
    hold_ids      uuid[] NOT NULL DEFAULT '{}',
    snapshot_id   uuid,
    at            timestamptz NOT NULL
);
CREATE INDEX retention_action_document ON rev.retention_action (tenant_id, document_id, at DESC);
CREATE INDEX retention_action_at ON rev.retention_action (tenant_id, at DESC);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['review_schedule', 'review_cycle', 'reminder_log', 'ownership_transfer', 'type_rule', 'retention_policy_snapshot',
        'legal_hold', 'retention_action'] LOOP
        EXECUTE format('ALTER TABLE rev.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE rev.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON rev.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE ON rev.review_schedule, rev.review_cycle, rev.ownership_transfer, rev.type_rule, rev.legal_hold TO epms_app;
-- Logs and snapshots are append-only.
GRANT SELECT, INSERT ON rev.reminder_log, rev.retention_policy_snapshot, rev.retention_action TO epms_app;
