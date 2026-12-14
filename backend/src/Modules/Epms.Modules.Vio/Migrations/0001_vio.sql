-- Violation and concern reporting (M16, VIO-01..04). Confidentiality is the product: case text is encrypted with the tenant key, anonymous
-- cases keep no reporter, the reporter's key is stored only as an Argon2id hash (plus a keyed HMAC to find the row), and on top of the
-- tenant policy every case table has a case-team policy (defence in depth on top of the permission checks).
--
-- Session settings (transaction-local, set by VioScope before any query):
--   app.vio_user   the signed-in user (case-team rows of that user, and the named reporter's own cases)
--   app.vio_cases  comma-separated case ids the user is a team member of (read from the user's own case_member rows first)
--   app.vio_case   the single case bound by a verified reporter key (public follow-up)
--   app.vio_mode   'system' for intake, key verification, aggregate statistics and the seed (never for an interactive read)
CREATE SCHEMA IF NOT EXISTS vio;
GRANT USAGE ON SCHEMA vio TO epms_app;

CREATE OR REPLACE FUNCTION vio.me() RETURNS uuid
LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('app.vio_user', true), '')::uuid $$;

CREATE OR REPLACE FUNCTION vio.system() RETURNS boolean
LANGUAGE sql STABLE AS $$ SELECT coalesce(current_setting('app.vio_mode', true), '') = 'system' $$;

CREATE OR REPLACE FUNCTION vio.bound_case() RETURNS uuid
LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('app.vio_case', true), '')::uuid $$;

CREATE OR REPLACE FUNCTION vio.on_team(c uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT c = ANY (coalesce(string_to_array(nullif(current_setting('app.vio_cases', true), ''), ',')::uuid[], '{}'))
$$;

GRANT EXECUTE ON FUNCTION vio.me(), vio.system(), vio.bound_case(), vio.on_team(uuid) TO epms_app;

-- CASE-nnnn per tenant: the staff reference (URLs, notifications). Anonymous keys are never shown to staff in clear.
CREATE TABLE vio.code_counter (
    tenant_id   uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    last_value  int NOT NULL
);

CREATE TABLE vio.category (
    id        uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES kernel.tenant(id),
    key       text NOT NULL,
    name_en   text NOT NULL CHECK (length(name_en) BETWEEN 1 AND 100),
    name_ar   text NOT NULL CHECK (length(name_ar) BETWEEN 1 AND 100),
    active    boolean NOT NULL DEFAULT true,
    sort      int NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX category_key ON vio.category (tenant_id, key);

CREATE TABLE vio.settings (
    tenant_id              uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    anonymous_enabled      boolean NOT NULL DEFAULT true,
    external_enabled       boolean NOT NULL DEFAULT true,
    reporter_sees_outcome  boolean NOT NULL DEFAULT false,
    intake_user_ids        uuid[] NOT NULL DEFAULT '{}',
    itsm_fields            text[] NOT NULL DEFAULT '{}',
    updated_at             timestamptz NOT NULL,
    updated_by             uuid
);

CREATE TABLE vio."case" (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    ref                text NOT NULL,
    key_hint           text NOT NULL CHECK (length(key_hint) = 2),
    -- The full key, for named cases only (the reporter is known anyway); anonymous keys exist only as a hash in case_key.
    key_clear          text,
    anonymous          boolean NOT NULL,
    reporter_id        uuid,
    category_id        uuid NOT NULL REFERENCES vio.category(id),
    document_id        uuid,
    document_code      text,
    description        bytea NOT NULL,
    status             text NOT NULL CHECK (status IN ('new', 'triage', 'investigating', 'closed_sub', 'closed_unsub')),
    severity           text CHECK (severity IN ('low', 'medium', 'high', 'critical')),
    investigator_id    uuid,
    opened_at          timestamptz NOT NULL,
    closed_at          timestamptz,
    outcome_finding    bytea,
    itsm_ref           text,
    last_activity_at   timestamptz NOT NULL,
    version            bigint NOT NULL DEFAULT 1,
    CHECK (NOT anonymous OR reporter_id IS NULL),
    CHECK (anonymous OR reporter_id IS NOT NULL),
    CHECK (NOT anonymous OR key_clear IS NULL),
    CHECK ((status IN ('closed_sub', 'closed_unsub')) = (closed_at IS NOT NULL))
);
CREATE UNIQUE INDEX case_ref ON vio."case" (tenant_id, ref);
CREATE INDEX case_status ON vio."case" (tenant_id, status, opened_at);
CREATE INDEX case_reporter ON vio."case" (tenant_id, reporter_id) WHERE reporter_id IS NOT NULL;

-- The reporter's key: shown once, stored as Argon2id; `lookup` (HMAC of the normalised key with a tenant secret) finds the row.
CREATE TABLE vio.case_key (
    case_id          uuid PRIMARY KEY REFERENCES vio."case"(id),
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    lookup_key_id    uuid NOT NULL,
    lookup           bytea NOT NULL,
    key_hash         text NOT NULL,
    created_at       timestamptz NOT NULL,
    last_used_at     timestamptz,
    failed_attempts  int NOT NULL DEFAULT 0,
    locked_until     timestamptz
);
CREATE UNIQUE INDEX case_key_lookup ON vio.case_key (tenant_id, lookup);

CREATE TABLE vio.case_member (
    case_id   uuid NOT NULL REFERENCES vio."case"(id),
    user_id   uuid NOT NULL,
    tenant_id uuid NOT NULL REFERENCES kernel.tenant(id),
    role      text NOT NULL CHECK (role IN ('lead', 'member')),
    added_by  uuid,
    added_at  timestamptz NOT NULL,
    PRIMARY KEY (case_id, user_id)
);
CREATE INDEX case_member_user ON vio.case_member (tenant_id, user_id);

CREATE TABLE vio.message (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    case_id         uuid NOT NULL REFERENCES vio."case"(id),
    direction       text NOT NULL CHECK (direction IN ('reporter_to_team', 'team_to_reporter')),
    author_user_id  uuid,
    body            bytea NOT NULL,
    created_at      timestamptz NOT NULL,
    read_at         timestamptz,
    CHECK (direction = 'team_to_reporter' OR author_user_id IS NULL)
);
CREATE INDEX message_case ON vio.message (case_id, created_at);

CREATE TABLE vio.note (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    case_id     uuid NOT NULL REFERENCES vio."case"(id),
    author_id   uuid NOT NULL,
    body        bytea NOT NULL,
    created_at  timestamptz NOT NULL
);
CREATE INDEX note_case ON vio.note (case_id, created_at);

CREATE TABLE vio.evidence (
    id                uuid PRIMARY KEY,
    tenant_id         uuid NOT NULL REFERENCES kernel.tenant(id),
    case_id           uuid NOT NULL REFERENCES vio."case"(id),
    file_id           uuid NOT NULL,
    uploaded_by_side  text NOT NULL CHECK (uploaded_by_side IN ('reporter', 'team')),
    created_at        timestamptz NOT NULL
);
CREATE INDEX evidence_case ON vio.evidence (case_id);

CREATE TABLE vio.status_history (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    case_id      uuid NOT NULL REFERENCES vio."case"(id),
    from_status  text,
    to_status    text NOT NULL,
    by_user      uuid,
    at           timestamptz NOT NULL,
    reason       bytea
);
CREATE INDEX status_history_case ON vio.status_history (case_id, at);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['code_counter', 'category', 'settings', 'case', 'case_key', 'case_member', 'message', 'note', 'evidence', 'status_history'] LOOP
        EXECUTE format('ALTER TABLE vio.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE vio.%I FORCE ROW LEVEL SECURITY', t);
    END LOOP;
    -- Configuration: the tenant only.
    FOREACH t IN ARRAY ARRAY['code_counter', 'category', 'settings'] LOOP
        EXECUTE format('CREATE POLICY tenant_isolation ON vio.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
    -- Inserts only need the tenant (the creator isn't on the team yet); reads, updates and deletes need the case policy below.
    FOREACH t IN ARRAY ARRAY['case', 'case_key', 'case_member', 'message', 'note', 'evidence', 'status_history'] LOOP
        EXECUTE format('CREATE POLICY tenant_insert ON vio.%I FOR INSERT WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

-- A case: its team, the key-bound reporter, the named reporter (My reports), or system work.
CREATE POLICY case_read ON vio."case" FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND (vio.system() OR vio.on_team(id) OR id = vio.bound_case() OR (reporter_id IS NOT NULL AND reporter_id = vio.me())));
CREATE POLICY case_update ON vio."case" FOR UPDATE USING (tenant_id = kernel.current_tenant()
    AND (vio.system() OR vio.on_team(id) OR id = vio.bound_case()));

-- Keys: only key verification (system) and the key-bound session (last use, lockout).
CREATE POLICY key_access ON vio.case_key FOR SELECT USING (tenant_id = kernel.current_tenant() AND (vio.system() OR case_id = vio.bound_case()));
CREATE POLICY key_update ON vio.case_key FOR UPDATE USING (tenant_id = kernel.current_tenant() AND (vio.system() OR case_id = vio.bound_case()));

-- Team rows: a user sees their own memberships (to compute app.vio_cases) and the whole team of cases they are on.
CREATE POLICY member_read ON vio.case_member FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND (vio.system() OR user_id = vio.me() OR vio.on_team(case_id)));
CREATE POLICY member_delete ON vio.case_member FOR DELETE USING (tenant_id = kernel.current_tenant() AND (vio.system() OR vio.on_team(case_id)));
CREATE POLICY member_update ON vio.case_member FOR UPDATE USING (tenant_id = kernel.current_tenant() AND (vio.system() OR vio.on_team(case_id)));

-- Messages: the team and the key-bound reporter.
CREATE POLICY message_read ON vio.message FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND (vio.system() OR vio.on_team(case_id) OR case_id = vio.bound_case()));
CREATE POLICY message_update ON vio.message FOR UPDATE USING (tenant_id = kernel.current_tenant()
    AND (vio.on_team(case_id) OR case_id = vio.bound_case()));

-- Private notes and the status history: the team only — never the reporter's session.
CREATE POLICY note_read ON vio.note FOR SELECT USING (tenant_id = kernel.current_tenant() AND (vio.system() OR vio.on_team(case_id)));
CREATE POLICY history_read ON vio.status_history FOR SELECT USING (tenant_id = kernel.current_tenant() AND (vio.system() OR vio.on_team(case_id)));

-- Evidence: the team sees all; the key-bound reporter only what the reporter side added.
CREATE POLICY evidence_read ON vio.evidence FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND (vio.system() OR vio.on_team(case_id) OR (case_id = vio.bound_case() AND uploaded_by_side = 'reporter')));

GRANT SELECT, INSERT, UPDATE ON vio.code_counter, vio.category, vio.settings, vio."case", vio.case_key TO epms_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON vio.case_member TO epms_app;
GRANT SELECT, INSERT, UPDATE ON vio.message TO epms_app;
-- Notes, evidence links and the history are append-only.
GRANT SELECT, INSERT ON vio.note, vio.evidence, vio.status_history TO epms_app;
