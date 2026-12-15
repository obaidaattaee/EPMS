-- Reporting and dashboards (M17): a read model fed by integration events and module query contracts (SDC-02: no reads of other schemas),
-- monthly history for trends, the compliance-index weights, saved reports, schedules and export jobs. Every table is tenant-isolated by RLS.
CREATE SCHEMA IF NOT EXISTS rpt;
GRANT USAGE ON SCHEMA rpt TO epms_app;

-- ── Projections (idempotent upserts by natural key; SDC-07) ─────────────────────────────────────────────────────────

-- One row per document (current state), from IDocumentCatalogue, IVersionQueries and IReviewQuery.
CREATE TABLE rpt.fact_document (
    tenant_id           uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id         uuid PRIMARY KEY,
    code                text NOT NULL,
    type_code           text NOT NULL,
    title_en            text,
    title_ar            text,
    classification      text NOT NULL,
    status              text NOT NULL,
    owner_id            uuid NOT NULL,
    department_code     text NOT NULL,
    master_language     text NOT NULL,
    languages           text[] NOT NULL DEFAULT '{}',
    translation_status  text NOT NULL,
    attestation_required boolean NOT NULL DEFAULT false,
    published_at        timestamptz,
    retired_at          timestamptz,
    next_review_date    date,
    is_review_overdue   boolean NOT NULL DEFAULT false,
    days_overdue        int NOT NULL DEFAULT 0,
    updated_at          timestamptz NOT NULL
);
CREATE INDEX fact_document_owner ON rpt.fact_document (tenant_id, owner_id);
CREATE INDEX fact_document_status ON rpt.fact_document (tenant_id, status);

-- One row per attestation request (current status), with the person's unit and manager at projection time (team scope, department grouping).
CREATE TABLE rpt.fact_attestation (
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    attestation_id   uuid PRIMARY KEY,
    user_id          uuid NOT NULL,
    document_id      uuid NOT NULL,
    version_id       uuid NOT NULL,
    status           text NOT NULL,
    assigned_at      timestamptz NOT NULL,
    due_at           timestamptz NOT NULL,
    completed_at     timestamptz,
    department_code  text NOT NULL DEFAULT '',
    manager_id       uuid,
    updated_at       timestamptz NOT NULL
);
CREATE INDEX fact_attestation_user ON rpt.fact_attestation (tenant_id, user_id);
CREATE INDEX fact_attestation_document ON rpt.fact_attestation (tenant_id, document_id);
CREATE INDEX fact_attestation_dept ON rpt.fact_attestation (tenant_id, department_code, assigned_at);

-- Approval instances and decided tasks (M08), with the subject's document and owner resolved once.
CREATE TABLE rpt.fact_workflow_instance (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    instance_id   uuid PRIMARY KEY,
    subject_kind  text NOT NULL,
    subject_id    uuid NOT NULL,
    document_id   uuid,
    owner_id      uuid,
    status        text NOT NULL,
    fast_track    boolean NOT NULL,
    started_at    timestamptz NOT NULL,
    ended_at      timestamptz
);
CREATE INDEX fact_workflow_instance_status ON rpt.fact_workflow_instance (tenant_id, status, started_at);

CREATE TABLE rpt.fact_workflow_step (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    task_id        uuid PRIMARY KEY,
    instance_id    uuid NOT NULL,
    subject_kind   text NOT NULL,
    document_id    uuid,
    owner_id       uuid,
    step_name_en   text NOT NULL,
    step_name_ar   text NOT NULL,
    assignee_id    uuid NOT NULL,
    created_at     timestamptz NOT NULL,
    decided_at     timestamptz NOT NULL,
    due_at         timestamptz,
    hours          numeric(10,2) NOT NULL,
    within_sla     boolean NOT NULL,
    decision       text NOT NULL,
    sod_disabled   boolean NOT NULL DEFAULT false,
    fast_track     boolean NOT NULL DEFAULT false
);
CREATE INDEX fact_workflow_step_decided ON rpt.fact_workflow_step (tenant_id, decided_at);

-- Completed review cycles (Rev.ReviewCompleted).
CREATE TABLE rpt.fact_review_cycle (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    cycle_id      uuid PRIMARY KEY,
    document_id   uuid NOT NULL,
    owner_id      uuid,
    due_date      date,
    completed_at  timestamptz NOT NULL,
    outcome       text NOT NULL,
    days_late     int NOT NULL DEFAULT 0
);

-- Sign-ins (Iam.SessionStarted) for monthly active users and the portal heatmap.
CREATE TABLE rpt.fact_session (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    session_id  uuid PRIMARY KEY,
    user_id     uuid NOT NULL,
    at          timestamptz NOT NULL,
    mobile      boolean NOT NULL DEFAULT false
);
CREATE INDEX fact_session_at ON rpt.fact_session (tenant_id, at);

-- Portal activity per weekday and hour (tenant time zone): sessions, mobile sessions, searches, assistant questions.
CREATE TABLE rpt.fact_activity_hour (
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    day              date NOT NULL,
    hour             smallint NOT NULL CHECK (hour BETWEEN 0 AND 23),
    sessions         int NOT NULL DEFAULT 0,
    mobile_sessions  int NOT NULL DEFAULT 0,
    searches         int NOT NULL DEFAULT 0,
    ai_questions     int NOT NULL DEFAULT 0,
    PRIMARY KEY (tenant_id, day, hour)
);

-- Live activity feed: one row per source event (the event id is the key, so a redelivery adds nothing).
CREATE TABLE rpt.activity_feed (
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    id                    uuid PRIMARY KEY,
    at                    timestamptz NOT NULL,
    actor_id              uuid,
    verb_key              text NOT NULL,
    object_type           text NOT NULL,
    object_id             text NOT NULL,
    object_label_en       text,
    object_label_ar       text,
    icon                  text NOT NULL,
    tone                  text NOT NULL,
    scope_department_code text,
    scope_owner_id        uuid,
    classification        text NOT NULL DEFAULT 'internal'
);
CREATE INDEX activity_feed_at ON rpt.activity_feed (tenant_id, at DESC);

-- Monthly history per metric (and optional key: department, framework…): synthetic back-fill, imports and month-end snapshots.
CREATE TABLE rpt.metric_month (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    metric     text NOT NULL,
    key        text NOT NULL DEFAULT '',
    month      date NOT NULL CHECK (extract(day FROM month) = 1),
    value      numeric(14,2) NOT NULL,
    source     text NOT NULL CHECK (source IN ('seed', 'import', 'snapshot')),
    PRIMARY KEY (tenant_id, metric, key, month)
);

-- ── Settings, saved reports, schedules, exports ────────────────────────────────────────────────────────────────────

CREATE TABLE rpt.index_weights (
    tenant_id    uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    attestation  smallint NOT NULL CHECK (attestation BETWEEN 0 AND 100),
    reviews      smallint NOT NULL CHECK (reviews BETWEEN 0 AND 100),
    coverage     smallint NOT NULL CHECK (coverage BETWEEN 0 AND 100),
    sla          smallint NOT NULL CHECK (sla BETWEEN 0 AND 100),
    updated_at   timestamptz NOT NULL,
    updated_by   uuid,
    CHECK (attestation + reviews + coverage + sla = 100)
);

CREATE TABLE rpt.saved_report (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en      text,
    name_ar      text,
    source       text NOT NULL,
    group_by     text NOT NULL,
    fields       text[] NOT NULL,
    filters      jsonb NOT NULL DEFAULT '{}',
    chart        text NOT NULL CHECK (chart IN ('bar', 'line', 'doughnut', 'table')),
    tone         text NOT NULL DEFAULT 't-navy',
    owner_id     uuid NOT NULL,
    shared_with  text[] NOT NULL DEFAULT '{}',
    created_at   timestamptz NOT NULL,
    updated_at   timestamptz NOT NULL,
    last_run_at  timestamptz,
    CHECK (name_en IS NOT NULL OR name_ar IS NOT NULL),
    CHECK (cardinality(fields) BETWEEN 1 AND 20)
);
CREATE UNIQUE INDEX saved_report_name ON rpt.saved_report (tenant_id, lower(coalesce(name_en, name_ar)));

CREATE TABLE rpt.schedule (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    report_id          uuid REFERENCES rpt.saved_report(id) ON DELETE CASCADE,
    dashboard_section  text,
    cadence            text NOT NULL CHECK (cadence IN ('weekly', 'monthly')),
    weekday            smallint CHECK (weekday BETWEEN 0 AND 6),
    day_of_month       smallint CHECK (day_of_month BETWEEN 1 AND 28),
    at_time            time NOT NULL,
    timezone           text NOT NULL,
    format             text NOT NULL CHECK (format IN ('pdf', 'xlsx', 'csv')),
    recipient_users    uuid[] NOT NULL DEFAULT '{}',
    recipient_groups   uuid[] NOT NULL DEFAULT '{}',
    active             boolean NOT NULL DEFAULT true,
    created_by         uuid NOT NULL,
    created_at         timestamptz NOT NULL,
    next_run_at        timestamptz NOT NULL,
    last_run_at        timestamptz,
    last_status        text,
    CHECK ((report_id IS NULL) <> (dashboard_section IS NULL)),
    CHECK ((cadence = 'weekly') = (weekday IS NOT NULL)),
    CHECK ((cadence = 'monthly') = (day_of_month IS NOT NULL)),
    CHECK (cardinality(recipient_users) + cardinality(recipient_groups) > 0)
);
CREATE INDEX schedule_due ON rpt.schedule (tenant_id, next_run_at) WHERE active;

-- One delivery per (schedule, run window, recipient): the runner is idempotent per window (SDC-07).
CREATE TABLE rpt.schedule_run (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    schedule_id   uuid NOT NULL REFERENCES rpt.schedule(id) ON DELETE CASCADE,
    run_window    text NOT NULL,
    recipient_id  uuid NOT NULL,
    status        text NOT NULL CHECK (status IN ('sent', 'skipped', 'failed')),
    file_id       uuid,
    row_count     int NOT NULL DEFAULT 0,
    language      text NOT NULL,
    at            timestamptz NOT NULL,
    PRIMARY KEY (schedule_id, run_window, recipient_id)
);

CREATE TABLE rpt.export_job (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    requested_by  uuid NOT NULL,
    target        text NOT NULL,
    format        text NOT NULL CHECK (format IN ('pdf', 'xlsx', 'csv')),
    params        jsonb NOT NULL DEFAULT '{}',
    status        text NOT NULL CHECK (status IN ('queued', 'running', 'ready', 'failed')),
    file_id       uuid,
    file_name     text,
    row_count     int,
    error         text,
    created_at    timestamptz NOT NULL,
    completed_at  timestamptz,
    expires_at    timestamptz NOT NULL
);
CREATE INDEX export_job_user ON rpt.export_job (tenant_id, requested_by, created_at DESC);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['fact_document', 'fact_attestation', 'fact_workflow_instance', 'fact_workflow_step', 'fact_review_cycle', 'fact_session',
        'fact_activity_hour', 'activity_feed', 'metric_month', 'index_weights', 'saved_report', 'schedule', 'schedule_run', 'export_job'] LOOP
        EXECUTE format('ALTER TABLE rpt.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE rpt.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON rpt.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON rpt.%I TO epms_app', t);
    END LOOP;
END $$;
