-- M19 tenancy, plans and the operator plane (schema ten).
-- Two planes share the app role:
--   * tenant plane: app.tenant_id set, RLS limits every tenant-owned row to that tenant (tenant_isolation)
--   * operator plane: a separate connection pool that sets app.plane = 'platform' (kernel.platform_plane()), metadata only (SDC-01)
-- Platform-only tables (plans are readable by tenants) are invisible to the tenant plane.

CREATE SCHEMA IF NOT EXISTS ten;
GRANT USAGE ON SCHEMA ten TO epms_app;

-- Plans: versioned; a change is a new row, tenants keep theirs until moved (TEN-04).
CREATE TABLE ten.plan (
    id              uuid PRIMARY KEY,
    code            text NOT NULL CHECK (code ~ '^[a-z][a-z0-9_-]{1,30}$'),
    version         int NOT NULL CHECK (version >= 1),
    name_en         text NOT NULL,
    name_ar         text NOT NULL,
    description_en  text NOT NULL DEFAULT '',
    description_ar  text NOT NULL DEFAULT '',
    user_limit      int CHECK (user_limit IS NULL OR user_limit > 0),
    storage_gb      int CHECK (storage_gb IS NULL OR storage_gb > 0),
    ai_tokens_month bigint CHECK (ai_tokens_month IS NULL OR ai_tokens_month >= 0),
    max_frameworks  int CHECK (max_frameworks IS NULL OR max_frameworks >= 0),
    is_active       boolean NOT NULL DEFAULT true,
    created_by      text,
    created_at      timestamptz NOT NULL DEFAULT now(),
    UNIQUE (code, version)
);
CREATE UNIQUE INDEX plan_one_active ON ten.plan (code) WHERE is_active;

CREATE TABLE ten.plan_feature (
    plan_id     uuid NOT NULL REFERENCES ten.plan(id),
    feature_key text NOT NULL,
    enabled     boolean NOT NULL,
    PRIMARY KEY (plan_id, feature_key)
);

-- Platform operators (separate realm). Permissions are platform keys, never tenant role names (SDC-23).
CREATE TABLE ten.operator (
    id           uuid PRIMARY KEY,
    handle       text NOT NULL UNIQUE,
    email        text NOT NULL UNIQUE,
    name         text NOT NULL,
    keycloak_sub text UNIQUE,
    permissions  text[] NOT NULL DEFAULT '{}',
    status       text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'disabled')),
    created_at   timestamptz NOT NULL DEFAULT now()
);

-- kernel.tenant extension (1:1): commercial and lifecycle metadata.
CREATE TABLE ten.tenant_profile (
    tenant_id             uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    legal_entity          text NOT NULL,
    primary_contact_email text NOT NULL,
    plan_id               uuid NOT NULL REFERENCES ten.plan(id),
    subdomain             text NOT NULL UNIQUE CHECK (subdomain ~ '^[a-z0-9-]{3,30}$'),
    custom_domain         text UNIQUE,
    custom_domain_status  text CHECK (custom_domain_status IN ('pending_dns', 'issuing', 'active', 'failed')),
    custom_domain_token   text,
    custom_domain_error   text,
    kms_key_ref           text,
    dedicated_database    text,
    search_prefix         text,
    trial_ends_at         timestamptz,
    renews_at             date,
    created_by_operator   text,
    languages             text[] NOT NULL DEFAULT '{en,ar}',
    calendar              text NOT NULL DEFAULT 'gregorian',
    created_at            timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE ten.provisioning_step (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    step       text NOT NULL CHECK (step IN ('kms', 'database', 'identity', 'search', 'invitation')),
    status     text NOT NULL CHECK (status IN ('pending', 'done', 'failed')),
    error      text,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, step)
);

CREATE TABLE ten.tenant_feature_override (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    feature_key text NOT NULL,
    enabled     boolean NOT NULL,
    reason      text NOT NULL,
    set_by      text NOT NULL,
    set_at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, feature_key)
);

-- TEN-10: one row per tenant and day (idempotent daily job).
CREATE TABLE ten.usage_snapshot (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    day           date NOT NULL,
    active_users  int NOT NULL DEFAULT 0,
    documents     int NOT NULL DEFAULT 0,
    storage_bytes bigint NOT NULL DEFAULT 0,
    ai_tokens     bigint NOT NULL DEFAULT 0,
    PRIMARY KEY (tenant_id, day)
);

-- TEN-05: one open alert per kind and threshold (SDC-07).
CREATE TABLE ten.quota_alert (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    kind       text NOT NULL CHECK (kind IN ('users', 'storage', 'ai_tokens', 'documents')),
    threshold  int NOT NULL CHECK (threshold IN (80, 100)),
    pct        int NOT NULL,
    raised_at  timestamptz NOT NULL DEFAULT now(),
    cleared_at timestamptz
);
CREATE UNIQUE INDEX quota_alert_open ON ten.quota_alert (tenant_id, kind, threshold) WHERE cleared_at IS NULL;

-- TEN-09: a grant is an approved request with now() between starts_at and ends_at.
CREATE TABLE ten.operator_access_request (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    operator_id     uuid NOT NULL,
    operator_handle text NOT NULL,
    operator_name   text NOT NULL,
    reason          text NOT NULL CHECK (length(reason) BETWEEN 10 AND 500),
    ticket_ref      text,
    window_hours    int NOT NULL CHECK (window_hours IN (2, 4, 8)),
    status          text NOT NULL CHECK (status IN ('pending', 'approved', 'denied', 'expired', 'revoked')),
    requested_at    timestamptz NOT NULL DEFAULT now(),
    decided_by      text,
    decided_at      timestamptz,
    starts_at       timestamptz,
    ends_at         timestamptz,
    revoked_at      timestamptz,
    CHECK (status <> 'approved' OR (starts_at IS NOT NULL AND ends_at IS NOT NULL AND ends_at > starts_at))
);
CREATE INDEX operator_access_request_tenant ON ten.operator_access_request (tenant_id, status);

CREATE TABLE ten.tenant_onboarding_step (
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    step         text NOT NULL CHECK (step IN ('admin', 'languages', 'branding', 'sso', 'org_data', 'frameworks')),
    status       text NOT NULL CHECK (status IN ('pending', 'done', 'skipped')),
    completed_by text,
    completed_at timestamptz,
    skip_reason  text,
    PRIMARY KEY (tenant_id, step)
);

-- TEN-08: export -> retention -> purge -> certificate. Files live in the platform store (they outlive the tenant).
CREATE TABLE ten.termination (
    tenant_id          uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    requested_by       text NOT NULL,
    requested_at       timestamptz NOT NULL DEFAULT now(),
    confirmed_name     text NOT NULL,
    status             text NOT NULL CHECK (status IN ('exporting', 'retention', 'purging', 'purged', 'blocked', 'failed')),
    retention_days     int NOT NULL DEFAULT 30 CHECK (retention_days >= 0),
    export_key         text,
    export_sha256      text,
    export_bytes       bigint,
    purge_after        timestamptz,
    purged_at          timestamptz,
    purged_rows        bigint,
    certificate_key    text,
    legal_hold         boolean NOT NULL DEFAULT false,
    error              text
);

-- BR-23: record only; two distinct operators (requester, approver). Execution follows the M23 runbook.
CREATE TABLE ten.region_migration_request (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    from_region  text NOT NULL,
    to_region    text NOT NULL,
    reason       text NOT NULL,
    requested_by text NOT NULL,
    requested_at timestamptz NOT NULL DEFAULT now(),
    approved_by  text,
    approved_at  timestamptz,
    status       text NOT NULL CHECK (status IN ('requested', 'approved')),
    CHECK (approved_by IS NULL OR approved_by <> requested_by)
);

-- Platform audit: tenant-less, hash-chained, append-only (SDC-03). tenant_id names the tenant an action was about, if any.
CREATE TABLE ten.platform_audit_event (
    id          uuid PRIMARY KEY,
    seq         bigint NOT NULL UNIQUE,
    tenant_id   uuid,
    actor_id    text NOT NULL,
    actor_type  text NOT NULL CHECK (actor_type IN ('operator', 'system')),
    action      text NOT NULL,
    object_type text NOT NULL,
    object_id   text NOT NULL,
    before      jsonb,
    after       jsonb,
    ip          inet,
    at          timestamptz NOT NULL,
    prev_hash   bytea,
    hash        bytea NOT NULL
);
CREATE INDEX platform_audit_event_tenant ON ten.platform_audit_event (tenant_id, seq);
CREATE TRIGGER platform_audit_immutable BEFORE UPDATE OR DELETE ON ten.platform_audit_event
    FOR EACH ROW EXECUTE FUNCTION kernel.reject_mutation();
CREATE TRIGGER platform_audit_no_truncate BEFORE TRUNCATE ON ten.platform_audit_event
    FOR EACH STATEMENT EXECUTE FUNCTION kernel.reject_mutation();

-- Health (NFR-OBS-01 operator view): daily service status and incidents.
CREATE TABLE ten.service_day (
    service    text NOT NULL,
    day        date NOT NULL,
    status     text NOT NULL CHECK (status IN ('up', 'degraded', 'down')),
    p95_ms     int,
    uptime_pct numeric(6, 3),
    PRIMARY KEY (service, day)
);

CREATE TABLE ten.incident (
    id               uuid PRIMARY KEY,
    service          text NOT NULL,
    severity         text NOT NULL CHECK (severity IN ('degraded', 'outage', 'maintenance')),
    title_en         text NOT NULL,
    title_ar         text NOT NULL,
    started_at       timestamptz NOT NULL,
    duration_minutes int NOT NULL CHECK (duration_minutes >= 0),
    created_by       text NOT NULL,
    created_at       timestamptz NOT NULL DEFAULT now()
);

-- ── Row-level security ────────────────────────────────────────────────────────────────────────────────────────
-- Shared tenant tables: the tenant sees its own rows; the operator plane sees all of them (metadata and TEN-09 workflow only).
DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['tenant_profile', 'provisioning_step', 'tenant_feature_override', 'usage_snapshot', 'quota_alert',
                             'operator_access_request', 'tenant_onboarding_step']
    LOOP
        EXECUTE format('ALTER TABLE ten.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE ten.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON ten.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('CREATE POLICY platform_plane ON ten.%I USING (kernel.platform_plane()) WITH CHECK (kernel.platform_plane())', t);
    END LOOP;
    -- Platform-only tables.
    FOREACH t IN ARRAY ARRAY['operator', 'termination', 'region_migration_request', 'platform_audit_event', 'service_day', 'incident']
    LOOP
        EXECUTE format('ALTER TABLE ten.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE ten.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY platform_plane ON ten.%I USING (kernel.platform_plane()) WITH CHECK (kernel.platform_plane())', t);
    END LOOP;
    -- Plans: readable by every tenant (subscription page), written by the operator plane only.
    FOREACH t IN ARRAY ARRAY['plan', 'plan_feature']
    LOOP
        EXECUTE format('ALTER TABLE ten.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE ten.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY read_all ON ten.%I FOR SELECT USING (true)', t);
        EXECUTE format('CREATE POLICY platform_write ON ten.%I FOR INSERT WITH CHECK (kernel.platform_plane())', t);
        EXECUTE format('CREATE POLICY platform_update ON ten.%I FOR UPDATE USING (kernel.platform_plane()) WITH CHECK (kernel.platform_plane())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE ON ten.plan, ten.plan_feature, ten.operator, ten.tenant_profile, ten.provisioning_step,
    ten.usage_snapshot, ten.quota_alert, ten.operator_access_request, ten.tenant_onboarding_step, ten.termination,
    ten.region_migration_request, ten.service_day, ten.incident TO epms_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ten.tenant_feature_override TO epms_app;
GRANT SELECT, INSERT ON ten.platform_audit_event TO epms_app;

-- ── TEN-08 purge ──────────────────────────────────────────────────────────────────────────────────────────────
-- Deletes every row of the tenant in every table that has a tenant_id column, except the platform records that must outlive it
-- (profile, termination with the certificate, platform audit, region requests, provisioning record) and kernel.tenant itself (marked purged).
-- Runs as the owner: RLS is lifted (NO FORCE) and triggers are off (replica mode, or DISABLE TRIGGER USER as a fallback) for the duration of
-- the transaction, so immutability guards and module policies can't keep rows behind. The function itself checks the preconditions:
-- operator plane, tenant terminating, export taken, retention passed, no legal hold.
CREATE OR REPLACE FUNCTION ten.purge_tenant(target uuid) RETURNS bigint
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    r record;
    total bigint := 0;
    n bigint;
    replica boolean := true;
    pending text[] := '{}';
    progress boolean;
    keep constant text[] := ARRAY['ten.tenant_profile', 'ten.termination', 'ten.platform_audit_event', 'ten.region_migration_request',
                                  'ten.provisioning_step'];
BEGIN
    IF NOT kernel.platform_plane() THEN
        RAISE EXCEPTION 'purge_not_allowed: operator plane only' USING ERRCODE = 'insufficient_privilege';
    END IF;
    PERFORM set_config('app.plane', 'platform', true);
    IF NOT EXISTS (SELECT 1 FROM kernel.tenant WHERE id = target AND status = 'terminating') THEN
        RAISE EXCEPTION 'purge_not_allowed: tenant % is not terminating', target USING ERRCODE = 'check_violation';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM ten.termination t WHERE t.tenant_id = target AND NOT t.legal_hold AND t.export_sha256 IS NOT NULL
                   AND t.purge_after IS NOT NULL AND t.purge_after <= now()) THEN
        RAISE EXCEPTION 'purge_not_allowed: export, retention window or legal hold' USING ERRCODE = 'check_violation';
    END IF;

    BEGIN
        SET LOCAL session_replication_role = replica;
    EXCEPTION WHEN insufficient_privilege THEN
        replica := false;
    END;

    FOR r IN
        SELECT format('%I.%I', n.nspname, c.relname) AS qname, n.nspname || '.' || c.relname AS name
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
        WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'hangfire%' AND n.nspname NOT LIKE 'pg_%'
    LOOP
        CONTINUE WHEN r.name = ANY (keep);
        EXECUTE format('ALTER TABLE %s NO FORCE ROW LEVEL SECURITY', r.qname);
        IF NOT replica THEN EXECUTE format('ALTER TABLE %s DISABLE TRIGGER USER', r.qname); END IF;
        pending := pending || r.qname;
    END LOOP;

    -- With triggers in replica mode foreign keys don't fire, so one pass is enough; otherwise repeat until every table is empty.
    LOOP
        progress := false;
        FOR i IN 1 .. coalesce(array_length(pending, 1), 0) LOOP
            CONTINUE WHEN pending[i] IS NULL;
            BEGIN
                EXECUTE format('DELETE FROM %s WHERE tenant_id = $1', pending[i]) USING target;
                GET DIAGNOSTICS n = ROW_COUNT;
                total := total + n;
                pending[i] := NULL;
                progress := true;
            EXCEPTION WHEN foreign_key_violation THEN
                NULL; -- a referencing table still has rows; next pass
            END;
        END LOOP;
        EXIT WHEN NOT progress OR coalesce(array_length(array_remove(pending, NULL), 1), 0) = 0;
    END LOOP;
    IF coalesce(array_length(array_remove(pending, NULL), 1), 0) > 0 THEN
        RAISE EXCEPTION 'purge_incomplete: %', array_remove(pending, NULL);
    END IF;

    FOR r IN
        SELECT format('%I.%I', n.nspname, c.relname) AS qname, n.nspname || '.' || c.relname AS name
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
        WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'hangfire%' AND n.nspname NOT LIKE 'pg_%'
    LOOP
        CONTINUE WHEN r.name = ANY (keep);
        EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY', r.qname);
        IF NOT replica THEN EXECUTE format('ALTER TABLE %s ENABLE TRIGGER USER', r.qname); END IF;
    END LOOP;

    IF replica THEN SET LOCAL session_replication_role = origin; END IF;
    UPDATE kernel.tenant SET status = 'purged', custom_domain = NULL WHERE id = target;
    RETURN total;
END $$;
REVOKE ALL ON FUNCTION ten.purge_tenant(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION ten.purge_tenant(uuid) TO epms_app;
