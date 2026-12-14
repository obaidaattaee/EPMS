-- Exceptions and waivers (M14): time-bound deviations from published documents (EXC-01..07), risk-routed through M08 workflows,
-- expiry reminders sent once each (SDC-07), renewals as new records, routing rules and settings. No task tables here: approvals are M08's.
CREATE SCHEMA IF NOT EXISTS exc;
GRANT USAGE ON SCHEMA exc TO epms_app;

-- EXC-nnnn per tenant, never reused (a rolled-back request gives its number back, a committed one never does).
CREATE TABLE exc.code_counter (
    tenant_id   uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    last_value  int NOT NULL
);

CREATE TABLE exc.exception (
    id                     uuid PRIMARY KEY,
    tenant_id              uuid NOT NULL REFERENCES kernel.tenant(id),
    code                   text NOT NULL,
    document_id            uuid NOT NULL,
    document_code          text NOT NULL,
    document_version_id    uuid,
    document_type_code     text NOT NULL,
    document_owner_id      uuid NOT NULL,
    title_en               text,
    title_ar               text,
    justification          text NOT NULL CHECK (length(justification) BETWEEN 1 AND 4000),
    scope_text             text CHECK (scope_text IS NULL OR length(scope_text) <= 1000),
    scope_units            uuid[] NOT NULL DEFAULT '{}',
    scope_users            uuid[] NOT NULL DEFAULT '{}',
    scope_systems          text[] NOT NULL DEFAULT '{}',
    likelihood             smallint NOT NULL CHECK (likelihood BETWEEN 1 AND 5),
    impact                 smallint NOT NULL CHECK (impact BETWEEN 1 AND 5),
    risk_score             smallint GENERATED ALWAYS AS (likelihood * impact) STORED,
    risk_level             text GENERATED ALWAYS AS (CASE WHEN likelihood * impact >= 17 THEN 'critical' WHEN likelihood * impact >= 10 THEN 'high'
                                                          WHEN likelihood * impact >= 5 THEN 'medium' ELSE 'low' END) STORED,
    compensating_controls  text[] NOT NULL DEFAULT '{}',
    start_date             date NOT NULL,
    requested_months       smallint NOT NULL CHECK (requested_months BETWEEN 1 AND 36),
    expiry_date            date NOT NULL,
    status                 text NOT NULL CHECK (status IN ('draft', 'pending', 'approved', 'rejected', 'expired', 'closed', 'revoked')),
    requester_id           uuid NOT NULL,
    requester_unit_code    text,
    workflow_instance_id   uuid,
    workflow_template_id   uuid,
    sod_adjusted           boolean NOT NULL DEFAULT false,
    renewal_of             uuid REFERENCES exc.exception(id),
    closed_reason          text,
    close_note             text CHECK (close_note IS NULL OR length(close_note) <= 2000),
    revoked_reason         text CHECK (revoked_reason IS NULL OR length(revoked_reason) <= 2000),
    approver_evidence      text,
    imported               boolean NOT NULL DEFAULT false,
    created_at             timestamptz NOT NULL,
    submitted_at           timestamptz,
    decided_at             timestamptz,
    ended_at               timestamptz,
    version                bigint NOT NULL DEFAULT 1,
    CHECK (title_en IS NOT NULL OR title_ar IS NOT NULL),
    CHECK (expiry_date > start_date),
    CHECK ((status = 'closed') = (closed_reason IS NOT NULL)),
    CHECK ((status = 'revoked') = (revoked_reason IS NOT NULL))
);
CREATE UNIQUE INDEX exception_code ON exc.exception (tenant_id, code);
CREATE INDEX exception_status ON exc.exception (tenant_id, status, expiry_date);
CREATE INDEX exception_document ON exc.exception (tenant_id, document_id);
CREATE INDEX exception_requester ON exc.exception (tenant_id, requester_id, created_at DESC);
-- One open renewal per exception.
CREATE UNIQUE INDEX exception_one_renewal ON exc.exception (tenant_id, renewal_of) WHERE renewal_of IS NOT NULL AND status IN ('draft', 'pending');

-- SDC-04: terminal states never change (Rejected, Closed, Revoked).
CREATE OR REPLACE FUNCTION exc.guard_exception() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status IN ('rejected', 'closed', 'revoked') AND (NEW.status, NEW.closed_reason, NEW.revoked_reason, NEW.decided_at, NEW.ended_at)
        IS DISTINCT FROM (OLD.status, OLD.closed_reason, OLD.revoked_reason, OLD.decided_at, OLD.ended_at) THEN
        RAISE EXCEPTION 'immutable_exception: % is %', OLD.code, OLD.status USING ERRCODE = 'insufficient_privilege';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER exception_guard BEFORE UPDATE ON exc.exception FOR EACH ROW EXECUTE FUNCTION exc.guard_exception();

CREATE TABLE exc.exception_clause (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    exception_id   uuid NOT NULL REFERENCES exc.exception(id),
    stable_key     text NOT NULL,
    clause_number  text NOT NULL,
    ord            int NOT NULL,
    PRIMARY KEY (exception_id, stable_key)
);

CREATE TABLE exc.exception_attachment (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    exception_id   uuid NOT NULL REFERENCES exc.exception(id),
    file_id        uuid NOT NULL,
    added_by       uuid NOT NULL,
    added_at       timestamptz NOT NULL,
    PRIMARY KEY (exception_id, file_id)
);

CREATE TABLE exc.exception_event (
    id             uuid PRIMARY KEY,
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    exception_id   uuid NOT NULL REFERENCES exc.exception(id),
    type           text NOT NULL,
    actor_id       uuid,
    at             timestamptz NOT NULL,
    data           jsonb NOT NULL DEFAULT '{}'
);
CREATE INDEX exception_event_exception ON exc.exception_event (exception_id, at);

-- Expiry reminders: one per exception per offset (SDC-07).
CREATE TABLE exc.reminder_log (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    exception_id   uuid NOT NULL REFERENCES exc.exception(id),
    days_before    int NOT NULL,
    sent_at        timestamptz NOT NULL,
    PRIMARY KEY (exception_id, days_before)
);

-- The most specific rule wins: type + risk, then risk only; ties by priority (lower first).
CREATE TABLE exc.routing_rule (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    document_type_code    text,
    risk_level            text NOT NULL CHECK (risk_level IN ('low', 'medium', 'high', 'critical')),
    workflow_template_id  uuid NOT NULL,
    priority              int NOT NULL,
    updated_at            timestamptz NOT NULL
);
CREATE UNIQUE INDEX routing_rule_unique ON exc.routing_rule (tenant_id, coalesce(document_type_code, ''), risk_level);

CREATE TABLE exc.settings (
    tenant_id              uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    max_months             int NOT NULL CHECK (max_months BETWEEN 1 AND 36),
    expiry_reminder_days   int[] NOT NULL,
    allow_renewal          boolean NOT NULL,
    updated_at             timestamptz NOT NULL,
    updated_by             uuid
);

-- KPI sparkline history (M17 reads these): active exceptions at each month end.
CREATE TABLE exc.monthly_snapshot (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    month       date NOT NULL,
    active      int NOT NULL,
    pending     int NOT NULL,
    expired     int NOT NULL,
    PRIMARY KEY (tenant_id, month)
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['code_counter', 'exception', 'exception_clause', 'exception_attachment', 'exception_event', 'reminder_log', 'routing_rule',
        'settings', 'monthly_snapshot'] LOOP
        EXECUTE format('ALTER TABLE exc.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE exc.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON exc.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE ON exc.code_counter, exc.exception, exc.settings, exc.monthly_snapshot TO epms_app;
GRANT SELECT, INSERT, DELETE ON exc.exception_clause, exc.exception_attachment, exc.routing_rule TO epms_app;
GRANT UPDATE ON exc.routing_rule TO epms_app;
-- The timeline and the reminder log are append-only.
GRANT SELECT, INSERT ON exc.exception_event, exc.reminder_log TO epms_app;
