-- Frameworks and control mapping (M15): tenant-owned frameworks (no regulatory text ships with EPMS, OI-05), domains, bilingual controls,
-- document/clause → control mappings (CMP-04), cross-framework equivalences (CMP-05), import jobs (CMP-02), version change logs (CMP-07),
-- AI mapping suggestions written by M22 (AI-07) and daily coverage snapshots for M17 trends.
CREATE SCHEMA IF NOT EXISTS cmp;
GRANT USAGE ON SCHEMA cmp TO epms_app;

CREATE TABLE cmp.framework (
    id                     uuid PRIMARY KEY,
    tenant_id              uuid NOT NULL REFERENCES kernel.tenant(id),
    -- The family key shared by every version of one framework; documents carry it in lib.document.framework_ids.
    key                    text NOT NULL,
    short                  text NOT NULL CHECK (length(short) BETWEEN 1 AND 20),
    name_en                text,
    name_ar                text,
    authority_en           text,
    authority_ar           text,
    version                text NOT NULL CHECK (length(version) BETWEEN 1 AND 20),
    kind                   text NOT NULL CHECK (kind IN ('regulatory', 'internal')),
    color                  text NOT NULL,
    active                 boolean NOT NULL DEFAULT true,
    predecessor_id         uuid REFERENCES cmp.framework(id),
    superseded_by_id       uuid REFERENCES cmp.framework(id),
    imported_from_file_id  uuid,
    import_job_id          uuid,
    last_pct               int,
    created_by             uuid,
    created_at             timestamptz NOT NULL,
    row_version            bigint NOT NULL DEFAULT 1,
    CHECK (name_en IS NOT NULL OR name_ar IS NOT NULL),
    UNIQUE (tenant_id, short, version)
);
CREATE INDEX ix_framework_key ON cmp.framework (tenant_id, key);

CREATE TABLE cmp.domain (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    framework_id  uuid NOT NULL REFERENCES cmp.framework(id) ON DELETE CASCADE,
    code          text NOT NULL,
    name_en       text,
    name_ar       text,
    sort          int NOT NULL DEFAULT 0,
    UNIQUE (framework_id, code)
);

CREATE TABLE cmp.control (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    framework_id  uuid NOT NULL REFERENCES cmp.framework(id) ON DELETE CASCADE,
    domain_id     uuid NOT NULL REFERENCES cmp.domain(id),
    code          text NOT NULL CHECK (length(code) BETWEEN 1 AND 40),
    title_en      text,
    title_ar      text,
    text_en       text,
    text_ar       text,
    sort          int NOT NULL DEFAULT 0,
    status        text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'removed_in_new_version')),
    row_version   bigint NOT NULL DEFAULT 1,
    CHECK (title_en IS NOT NULL OR title_ar IS NOT NULL),
    UNIQUE (framework_id, code)
);
CREATE INDEX ix_control_code ON cmp.control (tenant_id, code);

CREATE TABLE cmp.mapping (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    control_id         uuid NOT NULL REFERENCES cmp.control(id) ON DELETE CASCADE,
    document_id        uuid NOT NULL,
    clause_stable_key  text,
    clause_number      text,
    coverage           text NOT NULL CHECK (coverage IN ('full', 'partial')),
    mapped_by          uuid NOT NULL,
    mapped_at          timestamptz NOT NULL,
    ai_suggested       boolean NOT NULL DEFAULT false,
    suggestion_id      uuid,
    note               text CHECK (note IS NULL OR length(note) <= 1000),
    external_refs      text[] NOT NULL DEFAULT '{}'
);
-- One mapping per control, document and clause (a NULL clause is the document-level mapping).
CREATE UNIQUE INDEX ux_mapping ON cmp.mapping (control_id, document_id, coalesce(clause_stable_key, ''));
CREATE INDEX ix_mapping_document ON cmp.mapping (tenant_id, document_id);

CREATE TABLE cmp.equivalence (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    control_a   uuid NOT NULL REFERENCES cmp.control(id) ON DELETE CASCADE,
    control_b   uuid NOT NULL REFERENCES cmp.control(id) ON DELETE CASCADE,
    basis_en    text,
    basis_ar    text,
    created_by  uuid NOT NULL,
    created_at  timestamptz NOT NULL,
    CHECK (control_a <> control_b)
);
-- Symmetric: one row per unordered pair.
CREATE UNIQUE INDEX ux_equivalence ON cmp.equivalence (least(control_a, control_b), greatest(control_a, control_b));

CREATE TABLE cmp.import_job (
    id                   uuid PRIMARY KEY,
    tenant_id            uuid NOT NULL REFERENCES kernel.tenant(id),
    file_id              uuid NOT NULL,
    file_name            text NOT NULL,
    format               text NOT NULL CHECK (format IN ('xlsx', 'csv', 'oscal')),
    headers              text[] NOT NULL DEFAULT '{}',
    column_map           jsonb,
    status               text NOT NULL CHECK (status IN ('uploaded', 'mapped', 'validated', 'saved', 'failed')),
    report               jsonb,
    target_framework_id  uuid REFERENCES cmp.framework(id),
    result_framework_id  uuid REFERENCES cmp.framework(id),
    created_by           uuid NOT NULL,
    created_at           timestamptz NOT NULL
);

CREATE TABLE cmp.framework_change (
    id                     uuid PRIMARY KEY,
    tenant_id              uuid NOT NULL REFERENCES kernel.tenant(id),
    framework_id           uuid NOT NULL REFERENCES cmp.framework(id) ON DELETE CASCADE,
    predecessor_id         uuid NOT NULL REFERENCES cmp.framework(id),
    change                 text NOT NULL CHECK (change IN ('added', 'changed', 'removed')),
    control_code           text NOT NULL,
    title_en               text,
    title_ar               text,
    diff                   jsonb NOT NULL DEFAULT '{}',
    impacted_document_ids  uuid[] NOT NULL DEFAULT '{}',
    created_at             timestamptz NOT NULL
);
CREATE INDEX ix_change_framework ON cmp.framework_change (framework_id);

CREATE TABLE cmp.mapping_suggestion (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id        uuid NOT NULL,
    clause_stable_key  text,
    clause_number      text,
    excerpt_en         text,
    excerpt_ar         text,
    control_id         uuid NOT NULL REFERENCES cmp.control(id) ON DELETE CASCADE,
    confidence         numeric(5,2) NOT NULL CHECK (confidence BETWEEN 0 AND 100),
    model              text NOT NULL,
    status             text NOT NULL DEFAULT 'new' CHECK (status IN ('new', 'accepted', 'dismissed')),
    decided_by         uuid,
    decided_at         timestamptz,
    mapping_id         uuid,
    created_at         timestamptz NOT NULL
);
CREATE INDEX ix_suggestion_status ON cmp.mapping_suggestion (tenant_id, status);

CREATE TABLE cmp.coverage_snapshot (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    framework_id  uuid NOT NULL REFERENCES cmp.framework(id) ON DELETE CASCADE,
    date          date NOT NULL,
    controls      int NOT NULL,
    mapped        int NOT NULL,
    "full"        int NOT NULL,
    partial       int NOT NULL,
    by_domain     jsonb NOT NULL DEFAULT '[]',
    PRIMARY KEY (tenant_id, framework_id, date)
);

CREATE TABLE cmp.settings (
    tenant_id                      uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    count_equivalence_as_coverage  boolean NOT NULL DEFAULT true
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['framework', 'domain', 'control', 'mapping', 'equivalence', 'import_job', 'framework_change', 'mapping_suggestion',
        'coverage_snapshot', 'settings'] LOOP
        EXECUTE format('ALTER TABLE cmp.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE cmp.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON cmp.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE ON cmp.framework, cmp.import_job, cmp.mapping_suggestion, cmp.settings TO epms_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON cmp.domain, cmp.control, cmp.mapping, cmp.equivalence, cmp.coverage_snapshot TO epms_app;
-- The change log is append-only.
GRANT SELECT, INSERT ON cmp.framework_change TO epms_app;
