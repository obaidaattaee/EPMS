-- Workflow and approval (M08): templates with immutable versions, instances, step runs, tasks, comments, delegations, admin actions and SLA marks.
CREATE SCHEMA IF NOT EXISTS wf;
GRANT USAGE ON SCHEMA wf TO epms_app;

-- Task numbers shown as WT-<n>; seeded mockup tasks use numbers below 2300.
CREATE SEQUENCE wf.task_number START 2300;
GRANT USAGE, SELECT ON SEQUENCE wf.task_number TO epms_app;

CREATE TABLE wf.template (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    key                   text NOT NULL,
    name_en               text NOT NULL,
    name_ar               text NOT NULL,
    subject_kind          text NOT NULL CHECK (subject_kind IN ('document_version', 'exception')),
    status                text NOT NULL CHECK (status IN ('draft', 'active', 'retired')),
    current_version       int NOT NULL DEFAULT 0,
    priority              int NOT NULL DEFAULT 100,
    draft_graph           jsonb NOT NULL,
    draft_selector        jsonb NOT NULL,
    draft_restart_from    text NOT NULL CHECK (draft_restart_from IN ('first', 'returning_step')),
    draft_fast_track      boolean NOT NULL DEFAULT false,
    draft_fast_track_exec jsonb,
    draft_dirty           boolean NOT NULL DEFAULT false,
    updated_at            timestamptz NOT NULL,
    updated_by            uuid
);
CREATE UNIQUE INDEX template_key ON wf.template (tenant_id, key);

CREATE TABLE wf.template_version (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    template_id     uuid NOT NULL REFERENCES wf.template(id),
    version         int NOT NULL,
    name_en         text NOT NULL,
    name_ar         text NOT NULL,
    graph           jsonb NOT NULL,
    selector        jsonb NOT NULL,
    restart_from    text NOT NULL CHECK (restart_from IN ('first', 'returning_step')),
    fast_track      boolean NOT NULL DEFAULT false,
    fast_track_exec jsonb,
    published_at    timestamptz NOT NULL,
    published_by    uuid
);
CREATE UNIQUE INDEX template_version_no ON wf.template_version (template_id, version);

-- WF-11: a published version never changes (in-flight instances keep the graph they started on).
CREATE FUNCTION wf.template_version_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'wf.template_version is immutable' USING ERRCODE = '42501';
END $$;
CREATE TRIGGER template_version_immutable BEFORE UPDATE OR DELETE ON wf.template_version
    FOR EACH ROW EXECUTE FUNCTION wf.template_version_immutable();

CREATE TABLE wf.instance (
    id                       uuid PRIMARY KEY,
    tenant_id                uuid NOT NULL REFERENCES kernel.tenant(id),
    template_version_id      uuid NOT NULL REFERENCES wf.template_version(id),
    subject_kind             text NOT NULL CHECK (subject_kind IN ('document_version', 'exception')),
    subject_id               uuid NOT NULL,
    subject_hash             text NOT NULL,
    status                   text NOT NULL CHECK (status IN ('running', 'approved', 'rejected', 'returned', 'cancelled', 'info_requested')),
    fast_track               boolean NOT NULL DEFAULT false,
    fast_track_justification text,
    planned_effective_date   date,
    started_by               uuid NOT NULL,
    started_at               timestamptz NOT NULL,
    ended_at                 timestamptz,
    end_reason               text,
    conflicted_users         uuid[] NOT NULL DEFAULT '{}',
    restarted_from_node      text,
    previous_instance_id     uuid REFERENCES wf.instance(id)
);
-- One open instance per subject.
CREATE UNIQUE INDEX instance_open_subject ON wf.instance (tenant_id, subject_kind, subject_id) WHERE status IN ('running', 'info_requested');
CREATE INDEX instance_subject ON wf.instance (tenant_id, subject_kind, subject_id, started_at DESC);

CREATE TABLE wf.step_run (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    instance_id  uuid NOT NULL REFERENCES wf.instance(id),
    seq          int NOT NULL,
    node_id      text NOT NULL,
    kind         text NOT NULL CHECK (kind IN ('step', 'parallel', 'condition')),
    name_en      text NOT NULL,
    name_ar      text NOT NULL,
    rule         text NOT NULL CHECK (rule IN ('all', 'any', 'quorum')),
    quorum_n     int,
    units        jsonb NOT NULL,
    status       text NOT NULL CHECK (status IN ('pending', 'active', 'completed', 'rejected', 'returned', 'skipped', 'cancelled', 'paused')),
    outcome      boolean,
    started_at   timestamptz,
    due_at       timestamptz,
    completed_at timestamptz,
    paused_at    timestamptz
);
CREATE UNIQUE INDEX step_run_seq ON wf.step_run (instance_id, seq);

CREATE TABLE wf.task (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    number           bigint NOT NULL,
    instance_id      uuid NOT NULL REFERENCES wf.instance(id),
    step_run_id      uuid NOT NULL REFERENCES wf.step_run(id),
    unit_node_id     text NOT NULL,
    assignee_id      uuid NOT NULL,
    assignee_source  text NOT NULL,
    delegated_from   uuid,
    status           text NOT NULL CHECK (status IN ('open', 'decided', 'reassigned', 'cancelled', 'skipped')),
    created_at       timestamptz NOT NULL,
    due_at           timestamptz,
    decision         text CHECK (decision IN ('approve', 'reject', 'return', 'info')),
    comment          text,
    decided_at       timestamptz,
    decided_by       uuid,
    decided_role     text,
    version_hash     text,
    sod_disabled     boolean NOT NULL DEFAULT false,
    reminders_sent   int NOT NULL DEFAULT 0,
    escalation_level int NOT NULL DEFAULT 0,
    end_reason       text,
    CONSTRAINT decided_complete CHECK (decision IS NULL OR (decided_at IS NOT NULL AND decided_by IS NOT NULL AND version_hash IS NOT NULL))
);
CREATE UNIQUE INDEX task_number_unique ON wf.task (tenant_id, number);
CREATE INDEX task_assignee_open ON wf.task (tenant_id, assignee_id) WHERE status = 'open';
CREATE INDEX task_open_due ON wf.task (tenant_id, due_at) WHERE status = 'open';
CREATE INDEX task_instance ON wf.task (instance_id);

-- WF-06: a decided task is an immutable approval record.
CREATE FUNCTION wf.task_decision_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' AND OLD.decision IS NOT NULL THEN
        RAISE EXCEPTION 'decided wf.task rows are immutable' USING ERRCODE = '42501';
    END IF;
    IF TG_OP = 'UPDATE' AND OLD.decision IS NOT NULL THEN
        RAISE EXCEPTION 'decided wf.task rows are immutable' USING ERRCODE = '42501';
    END IF;
    RETURN COALESCE(NEW, OLD);
END $$;
CREATE TRIGGER task_decision_immutable BEFORE UPDATE OR DELETE ON wf.task
    FOR EACH ROW EXECUTE FUNCTION wf.task_decision_immutable();

CREATE TABLE wf.comment (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    instance_id uuid NOT NULL REFERENCES wf.instance(id),
    clause_key  text,
    author_id   uuid NOT NULL,
    body        text NOT NULL,
    mentions    uuid[] NOT NULL DEFAULT '{}',
    created_at  timestamptz NOT NULL
);
CREATE INDEX comment_instance ON wf.comment (instance_id, created_at);

CREATE TABLE wf.delegation (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    from_user    uuid NOT NULL,
    to_user      uuid NOT NULL,
    starts_on    date NOT NULL,
    ends_on      date NOT NULL,
    template_ids uuid[],
    note         text,
    created_by   uuid NOT NULL,
    created_at   timestamptz NOT NULL,
    CHECK (ends_on >= starts_on),
    CHECK (from_user <> to_user)
);
CREATE INDEX delegation_from ON wf.delegation (tenant_id, from_user, starts_on);

CREATE TABLE wf.admin_action (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    instance_id uuid NOT NULL REFERENCES wf.instance(id),
    task_id     uuid,
    action      text NOT NULL CHECK (action IN ('reassign', 'cancel')),
    reason      text NOT NULL,
    actor_id    uuid,
    at          timestamptz NOT NULL
);

CREATE TABLE wf.sla_mark (
    tenant_id uuid NOT NULL REFERENCES kernel.tenant(id),
    task_id   uuid NOT NULL REFERENCES wf.task(id),
    milestone text NOT NULL,
    at        timestamptz NOT NULL,
    PRIMARY KEY (task_id, milestone)
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['template', 'template_version', 'instance', 'step_run', 'task', 'comment', 'delegation', 'admin_action', 'sla_mark'] LOOP
        EXECUTE format('ALTER TABLE wf.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE wf.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON wf.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON wf.%I TO epms_app', t);
    END LOOP;
END $$;
