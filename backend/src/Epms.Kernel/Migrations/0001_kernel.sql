-- M00 kernel schema. Runs as epms_migrator (owner). epms_app gets DML only; RLS applies to it (fail closed).
-- Convention: expand -> migrate -> contract. Never drop or rename a column in the same release that stops using it.

CREATE SCHEMA IF NOT EXISTS kernel;
GRANT USAGE ON SCHEMA kernel TO epms_app, epms_resolver;

-- Tenants (not RLS-filtered: the resolver needs it before a tenant is known)
CREATE TABLE kernel.tenant (
    id               uuid PRIMARY KEY,
    slug             text NOT NULL UNIQUE,
    name_en          text NOT NULL,
    name_ar          text NOT NULL,
    region           text NOT NULL,
    edition          text NOT NULL CHECK (edition IN ('shared', 'dedicated', 'onprem')),
    status           text NOT NULL CHECK (status IN ('active', 'suspended')),
    time_zone        text NOT NULL,
    default_language text NOT NULL CHECK (default_language IN ('en', 'ar')),
    created_at       timestamptz NOT NULL DEFAULT now()
);
GRANT SELECT ON kernel.tenant TO epms_resolver, epms_app;

-- Helper used by every RLS policy. Missing setting -> NULL -> no rows (fail closed).
CREATE OR REPLACE FUNCTION kernel.current_tenant() RETURNS uuid
LANGUAGE sql STABLE AS $$ SELECT nullif(current_setting('app.tenant_id', true), '')::uuid $$;
GRANT EXECUTE ON FUNCTION kernel.current_tenant() TO epms_app;

-- Feature flags
CREATE TABLE kernel.feature_flag (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    key        text NOT NULL,
    enabled    boolean NOT NULL,
    source     text NOT NULL CHECK (source IN ('plan', 'override')),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, key)
);

-- Audit (append-only, hash-chained per tenant)
CREATE TABLE kernel.audit_event (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    seq         bigint NOT NULL,
    actor_id    text,
    actor_type  text NOT NULL CHECK (actor_type IN ('user', 'system', 'operator', 'api_client')),
    action      text NOT NULL,
    object_type text NOT NULL,
    object_id   text NOT NULL,
    before      jsonb,
    after       jsonb,
    ip          inet,
    user_agent  text,
    trace_id    text,
    at          timestamptz NOT NULL,
    prev_hash   bytea,
    hash        bytea NOT NULL,
    UNIQUE (tenant_id, seq)
);

CREATE OR REPLACE FUNCTION kernel.reject_mutation() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'immutable_record: % on %.% is not allowed', TG_OP, TG_TABLE_SCHEMA, TG_TABLE_NAME
        USING ERRCODE = 'insufficient_privilege';
END $$;

CREATE TRIGGER audit_event_immutable
    BEFORE UPDATE OR DELETE ON kernel.audit_event
    FOR EACH ROW EXECUTE FUNCTION kernel.reject_mutation();
CREATE TRIGGER audit_event_no_truncate
    BEFORE TRUNCATE ON kernel.audit_event
    FOR EACH STATEMENT EXECUTE FUNCTION kernel.reject_mutation();

-- Outbox and inbox
CREATE TABLE kernel.outbox_message (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    type         text NOT NULL,
    payload      jsonb NOT NULL,
    trace_parent text,
    occurred_at  timestamptz NOT NULL,
    processed_at timestamptz,
    attempts     int NOT NULL DEFAULT 0,
    last_error   text
);
CREATE INDEX outbox_pending ON kernel.outbox_message (tenant_id, occurred_at) WHERE processed_at IS NULL;

CREATE TABLE kernel.inbox_dedup (
    handler      text NOT NULL,
    message_id   uuid NOT NULL,
    processed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (handler, message_id)
);

-- Per-tenant data encryption keys (wrapped by the master key from the vault/env)
CREATE TABLE kernel.tenant_key (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    wrapped_key bytea NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now()
);

-- Files
CREATE TABLE kernel.file_object (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    owner_module text NOT NULL,
    owner_ref    text,
    name         text NOT NULL,
    content_type text NOT NULL,
    size         bigint NOT NULL,
    sha256       bytea,
    storage_key  text NOT NULL,
    status       text NOT NULL CHECK (status IN ('pending', 'quarantined', 'clean', 'rejected')),
    reject_reason text,
    dek_ref      uuid REFERENCES kernel.tenant_key(id),
    created_by   text,
    created_at   timestamptz NOT NULL DEFAULT now()
);

-- Imports
CREATE TABLE kernel.import_job (
    id             uuid PRIMARY KEY,
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    importer_key   text NOT NULL,
    source         text NOT NULL CHECK (source IN ('file', 'connector')),
    file_id        uuid REFERENCES kernel.file_object(id),
    mapping        jsonb,
    options        jsonb,
    status         text NOT NULL CHECK (status IN ('uploaded', 'validated', 'dry_run_done', 'committing', 'done', 'failed', 'cancelled')),
    counts         jsonb,
    committed_rows int NOT NULL DEFAULT 0,
    language       text NOT NULL DEFAULT 'en',
    error_file_id  uuid REFERENCES kernel.file_object(id),
    started_by     text,
    started_at     timestamptz NOT NULL DEFAULT now(),
    finished_at    timestamptz
);

CREATE TABLE kernel.import_row_error (
    import_id  uuid NOT NULL REFERENCES kernel.import_job(id),
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    row_no     int NOT NULL,
    "column"   text,
    code       text NOT NULL,
    message_en text NOT NULL,
    message_ar text NOT NULL
);
CREATE INDEX import_row_error_job ON kernel.import_row_error (import_id, row_no);

-- Idempotency keys (24 h TTL, purged by a recurring job)
CREATE TABLE kernel.idempotency_key (
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    key             text NOT NULL,
    request_hash    bytea NOT NULL,
    response_status int,
    response_body   text,
    response_type   text,
    created_at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, key)
);

-- Row-Level Security on every tenant table
DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['feature_flag', 'audit_event', 'outbox_message', 'tenant_key', 'file_object',
                             'import_job', 'import_row_error', 'idempotency_key']
    LOOP
        EXECUTE format('ALTER TABLE kernel.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE kernel.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON kernel.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

-- The migrator owns the tables; FORCE RLS applies to it as well, so seeding sets app.tenant_id explicitly.
GRANT SELECT, INSERT, UPDATE, DELETE ON kernel.feature_flag, kernel.outbox_message, kernel.tenant_key,
    kernel.file_object, kernel.import_job, kernel.import_row_error, kernel.idempotency_key TO epms_app;
GRANT SELECT, INSERT, DELETE ON kernel.inbox_dedup TO epms_app;
GRANT SELECT, INSERT ON kernel.audit_event TO epms_app;
