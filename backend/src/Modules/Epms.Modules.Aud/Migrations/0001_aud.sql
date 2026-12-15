-- Audit trail and evidence (M18). The audit rows themselves stay in kernel.audit_event (append-only, hash-chained, M00); this schema holds
-- the verification status, the daily WORM anchors, the export log, evidence packs, elevated-access grants (IAM-06), saved explorer views
-- and the per-tenant evidence-signing key. Every table is tenant-isolated by RLS.
CREATE SCHEMA IF NOT EXISTS aud;
GRANT USAGE ON SCHEMA aud TO epms_app;

-- One row per tenant, written by the incremental/full verifier. A break is sticky: the verifier never sets ok back to true once
-- first_broken_seq is set; only an operator incident record (M19) clears it.
CREATE TABLE aud.chain_status (
    tenant_id             uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    verified_through_seq  bigint NOT NULL DEFAULT 0,
    verified_through_hash bytea,
    last_verified_at      timestamptz,
    last_full_at          timestamptz,
    ok                    boolean NOT NULL DEFAULT true,
    first_broken_seq      bigint,
    broken_at             timestamptz,
    event_count           bigint NOT NULL DEFAULT 0,
    CHECK (ok OR first_broken_seq IS NOT NULL)
);

-- Daily anchors: the chain head written as a signed JSON object to an S3 Object Lock (compliance mode) bucket. Anchors chain themselves
-- through prev_anchor_hash. Rows are never updated or deleted.
CREATE TABLE aud.anchor (
    tenant_id         uuid NOT NULL REFERENCES kernel.tenant(id),
    date              date NOT NULL,
    head_seq          bigint NOT NULL,
    head_hash         bytea,
    prev_anchor_hash  bytea,
    anchor_hash       bytea NOT NULL,
    object_key        text NOT NULL,
    object_lock_until timestamptz NOT NULL,
    created_at        timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, date)
);
CREATE TRIGGER anchor_immutable BEFORE UPDATE OR DELETE ON aud.anchor FOR EACH ROW EXECUTE FUNCTION kernel.reject_mutation();

-- Every export (audit CSV/PDF, evidence pack, personal evidence) with its file hashes; files expire after 90 days, the row stays.
CREATE TABLE aud.export_log (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    kind          text NOT NULL CHECK (kind IN ('audit_csv', 'audit_pdf', 'evidence_pack', 'personal_evidence')),
    params        jsonb NOT NULL DEFAULT '{}',
    requested_by  uuid NOT NULL,
    requested_at  timestamptz NOT NULL,
    status        text NOT NULL CHECK (status IN ('queued', 'running', 'done', 'failed', 'expired')),
    file_ids      uuid[] NOT NULL DEFAULT '{}',
    file_names    text[] NOT NULL DEFAULT '{}',
    size_bytes    bigint NOT NULL DEFAULT 0,
    sha256        text,
    signature_ref text,
    row_count     bigint,
    error         text,
    finished_at   timestamptz,
    expires_at    timestamptz NOT NULL
);
CREATE INDEX export_log_requester ON aud.export_log (tenant_id, requested_by, requested_at DESC);

CREATE TABLE aud.evidence_pack (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    name            text NOT NULL,
    scope_type      text NOT NULL CHECK (scope_type IN ('documents', 'framework', 'control', 'campaign', 'org_unit', 'user')),
    scope_refs      text[] NOT NULL,
    period_from     date NOT NULL,
    period_to       date NOT NULL,
    contents        text[] NOT NULL,
    language        text NOT NULL CHECK (language IN ('en', 'ar', 'both')),
    preset          text,
    status          text NOT NULL CHECK (status IN ('queued', 'running', 'done', 'failed', 'expired')),
    progress        int NOT NULL DEFAULT 0 CHECK (progress BETWEEN 0 AND 100),
    error           text,
    pdf_file_id     uuid,
    zip_file_id     uuid,
    pdf_sha256      text,
    zip_sha256      text,
    manifest_sha256 text,
    size_bytes      bigint NOT NULL DEFAULT 0,
    chain_head_seq  bigint,
    requested_by    uuid NOT NULL,
    created_at      timestamptz NOT NULL,
    finished_at     timestamptz,
    expires_at      timestamptz NOT NULL,
    CHECK (period_from <= period_to)
);
CREATE INDEX evidence_pack_created ON aud.evidence_pack (tenant_id, created_at DESC);

CREATE TABLE aud.elevated_access (
    id                     uuid PRIMARY KEY,
    tenant_id              uuid NOT NULL REFERENCES kernel.tenant(id),
    grantee_id             uuid NOT NULL,
    classification_ceiling text NOT NULL CHECK (classification_ceiling IN ('public', 'internal', 'confidential', 'restricted')),
    org_units              text[] NOT NULL DEFAULT '{}',
    document_ids           uuid[] NOT NULL DEFAULT '{}',
    frameworks             uuid[] NOT NULL DEFAULT '{}',
    reason                 text NOT NULL,
    requested_by           uuid NOT NULL,
    approver_id            uuid,
    status                 text NOT NULL CHECK (status IN ('pending', 'approved', 'rejected', 'active', 'expired', 'revoked')),
    duration_days          int NOT NULL CHECK (duration_days BETWEEN 1 AND 366),
    starts_at              timestamptz,
    ends_at                timestamptz,
    requested_at           timestamptz NOT NULL,
    decided_at             timestamptz,
    decision_note          text,
    CHECK (approver_id IS NULL OR approver_id <> requested_by),
    CHECK (cardinality(org_units) + cardinality(document_ids) + cardinality(frameworks) > 0)
);
CREATE INDEX elevated_access_grantee ON aud.elevated_access (tenant_id, grantee_id, status, ends_at);

CREATE TABLE aud.saved_audit_view (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    owner_id   uuid NOT NULL,
    name       text NOT NULL,
    filters    jsonb NOT NULL DEFAULT '{}',
    created_at timestamptz NOT NULL,
    UNIQUE (tenant_id, owner_id, name)
);

-- Per-tenant settings (defaults apply when no row): audit retention (years, never below 7) and the elevated-access maximum.
CREATE TABLE aud.settings (
    tenant_id          uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    retention_years    int NOT NULL DEFAULT 7 CHECK (retention_years >= 7),
    elevated_max_days  int NOT NULL DEFAULT 30 CHECK (elevated_max_days BETWEEN 1 AND 366),
    updated_at         timestamptz NOT NULL DEFAULT now()
);

-- The tenant's evidence-signing key (SDC-17): an X.509 certificate and its private key wrapped with the tenant DEK. In production the
-- signer is the KMS/OpenBao handle (IEvidenceSigner); this row is the dev/on-prem software key. Rotated keys stay for verification.
CREATE TABLE aud.signing_key (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    certificate      bytea NOT NULL,
    wrapped_key      bytea NOT NULL,
    dek_ref          uuid NOT NULL,
    fingerprint      text NOT NULL,
    created_at       timestamptz NOT NULL,
    retired_at       timestamptz
);
CREATE UNIQUE INDEX signing_key_current ON aud.signing_key (tenant_id) WHERE retired_at IS NULL;

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['chain_status', 'anchor', 'export_log', 'evidence_pack', 'elevated_access', 'saved_audit_view', 'settings', 'signing_key'] LOOP
        EXECUTE format('ALTER TABLE aud.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE aud.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON aud.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON aud.chain_status, aud.export_log, aud.evidence_pack, aud.elevated_access, aud.saved_audit_view,
    aud.settings, aud.signing_key TO epms_app;
GRANT SELECT, INSERT ON aud.anchor TO epms_app;
