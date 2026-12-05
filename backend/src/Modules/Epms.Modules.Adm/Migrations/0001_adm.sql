-- Organization and configuration (M02). Org structure, document setup, time rules, branding and the
-- configuration history every write here snapshots into (ADM-10).
CREATE SCHEMA IF NOT EXISTS adm;
GRANT USAGE ON SCHEMA adm TO epms_app;

-- ── Organisation ──────────────────────────────────────────────────────────────────────────────────────────
CREATE TABLE adm.org_unit (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    code         text NOT NULL CHECK (code ~ '^[A-Z0-9]{2,10}$'),
    name_en      text NOT NULL,
    name_ar      text NOT NULL,
    parent_id    uuid REFERENCES adm.org_unit(id) DEFERRABLE INITIALLY DEFERRED,
    head_user_id uuid,                                  -- iam.user id (no FK across modules)
    head_vacant  boolean NOT NULL DEFAULT false,        -- the head left (Iam.UserDeactivated)
    source       text NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'hr', 'import')),
    active       boolean NOT NULL DEFAULT true,
    sort         int NOT NULL DEFAULT 100,
    version      bigint NOT NULL DEFAULT 1,
    created_at   timestamptz NOT NULL,
    updated_at   timestamptz NOT NULL,
    UNIQUE (tenant_id, code)
);
CREATE INDEX org_unit_parent ON adm.org_unit (tenant_id, parent_id);

CREATE TABLE adm.location (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en    text NOT NULL,
    name_ar    text NOT NULL,
    city       text,
    country    text,
    time_zone  text,
    source     text NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'hr', 'import')),
    active     boolean NOT NULL DEFAULT true,
    version    bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE UNIQUE INDEX location_name ON adm.location (tenant_id, lower(name_en));

CREATE TABLE adm.job_title (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en    text NOT NULL,
    name_ar    text NOT NULL,
    source     text NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'hr', 'import')),
    active     boolean NOT NULL DEFAULT true,
    version    bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE UNIQUE INDEX job_title_name ON adm.job_title (tenant_id, lower(name_en));

CREATE TABLE adm."group" (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en    text NOT NULL,
    name_ar    text NOT NULL,
    kind       text NOT NULL DEFAULT 'static' CHECK (kind IN ('static', 'dynamic')),
    rule       jsonb,                                   -- dynamic: { orgUnitCodes, locationIds, jobTitles, employmentTypes }
    source     text NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'hr', 'import')),
    active     boolean NOT NULL DEFAULT true,
    version    bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE UNIQUE INDEX group_name ON adm."group" (tenant_id, lower(name_en));

CREATE TABLE adm.group_member (
    tenant_id uuid NOT NULL REFERENCES kernel.tenant(id),
    group_id  uuid NOT NULL REFERENCES adm."group"(id) ON DELETE CASCADE,
    user_id   uuid NOT NULL,
    added_by  text,
    added_at  timestamptz NOT NULL,
    PRIMARY KEY (group_id, user_id)
);
CREATE INDEX group_member_user ON adm.group_member (tenant_id, user_id);

-- ── Document setup ────────────────────────────────────────────────────────────────────────────────────────
CREATE TABLE adm.document_type (
    id                         uuid PRIMARY KEY,
    tenant_id                  uuid NOT NULL REFERENCES kernel.tenant(id),
    code                       text NOT NULL CHECK (code ~ '^[A-Z]{2,4}$'),
    name_en                    text NOT NULL,
    name_ar                    text NOT NULL,
    icon                       text NOT NULL DEFAULT 'file-text',
    id_pattern                 text NOT NULL DEFAULT '{TYPE}-{DEPT}-{####}',
    parent_type_codes          text[] NOT NULL DEFAULT '{}',
    content_template_id        text,
    workflow_template_id       text,
    workflow_template_minor_id text,
    review_months              int NOT NULL DEFAULT 12 CHECK (review_months BETWEEN 1 AND 60),
    retention_years            int NOT NULL DEFAULT 7 CHECK (retention_years BETWEEN 0 AND 100),
    publish_rule               text NOT NULL DEFAULT 'master_only_with_banner' CHECK (publish_rule IN ('all_translations_current', 'master_only_with_banner')),
    prior_versions_visible     boolean NOT NULL DEFAULT false,
    hr_disciplinary_link       boolean NOT NULL DEFAULT false,
    attestation_default        boolean NOT NULL DEFAULT true,
    sort                       int NOT NULL DEFAULT 100,
    active                     boolean NOT NULL DEFAULT true,
    version                    bigint NOT NULL DEFAULT 1,
    created_at                 timestamptz NOT NULL,
    updated_at                 timestamptz NOT NULL,
    UNIQUE (tenant_id, code)
);

-- BR-15: numbers come from a row-locked counter and every issued code is recorded in a committed allocation table, so a
-- code can leave gaps (a rolled-back creation) but is never issued twice.
CREATE TABLE adm.id_counter (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    type_code  text NOT NULL,
    scope_key  text NOT NULL,                           -- department code, plus the year when the pattern has {YYYY}
    last_value bigint NOT NULL DEFAULT 0 CHECK (last_value >= 0),
    PRIMARY KEY (tenant_id, type_code, scope_key)
);

CREATE TABLE adm.id_allocation (
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    code         text NOT NULL,
    type_code    text NOT NULL,
    scope_key    text NOT NULL,
    number       bigint NOT NULL,
    allocated_by text,
    allocated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, code)
);

CREATE TABLE adm.metadata_field (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    key                   text NOT NULL CHECK (key ~ '^[a-z][a-z0-9_]{1,62}$'),
    label_en              text NOT NULL,
    label_ar              text NOT NULL,
    help_en               text,
    help_ar               text,
    type                  text NOT NULL CHECK (type IN ('text', 'number', 'date', 'single_select', 'multi_select', 'user', 'org_unit')),
    options               jsonb NOT NULL DEFAULT '[]',  -- [{ value, en, ar }]
    required              boolean NOT NULL DEFAULT false,
    applies_to_type_codes text[] NOT NULL DEFAULT '{}', -- empty = every type
    sort                  int NOT NULL DEFAULT 100,
    active                boolean NOT NULL DEFAULT true,
    version               bigint NOT NULL DEFAULT 1,
    created_at            timestamptz NOT NULL,
    updated_at            timestamptz NOT NULL,
    UNIQUE (tenant_id, key)
);

CREATE TABLE adm.category (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    key        text NOT NULL CHECK (key ~ '^[a-z][a-z0-9_-]{0,39}$'),
    name_en    text NOT NULL,
    name_ar    text NOT NULL,
    icon       text NOT NULL DEFAULT 'folder',
    tone       text NOT NULL DEFAULT 't-navy',
    sort       int NOT NULL DEFAULT 100,
    active     boolean NOT NULL DEFAULT true,
    version    bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (tenant_id, key)
);

CREATE TABLE adm.tag (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    value      text NOT NULL CHECK (value ~ '^[a-z0-9]+(-[a-z0-9]+)*$'),
    created_by text,
    created_at timestamptz NOT NULL
);
CREATE UNIQUE INDEX tag_value ON adm.tag (tenant_id, lower(value));

CREATE TABLE adm.classification (
    tenant_id           uuid NOT NULL REFERENCES kernel.tenant(id),
    key                 text NOT NULL CHECK (key IN ('public', 'internal', 'confidential', 'restricted')),
    label_en            text NOT NULL,
    label_ar            text NOT NULL,
    description_en      text NOT NULL,
    description_ar      text NOT NULL,
    public_url_allowed  boolean NOT NULL DEFAULT false,
    watermark           boolean NOT NULL DEFAULT false,
    read_logged         boolean NOT NULL DEFAULT false,
    no_email_content    boolean NOT NULL DEFAULT false,
    explicit_assignment boolean NOT NULL DEFAULT false,
    sort                int NOT NULL,
    version             bigint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, key),
    -- BR-11 / NTF-04: restricted documents always need explicit assignment and never travel in e-mail.
    CHECK (key <> 'restricted' OR (explicit_assignment AND no_email_content))
);

-- ── Time rules ────────────────────────────────────────────────────────────────────────────────────────────
CREATE TABLE adm.calendar (
    tenant_id    uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    time_zone    text NOT NULL DEFAULT 'Asia/Riyadh',
    working_days int NOT NULL DEFAULT 31 CHECK (working_days BETWEEN 1 AND 127), -- bit 0 = Sunday … bit 6 = Saturday
    display      text NOT NULL DEFAULT 'both' CHECK (display IN ('both', 'gregorian', 'hijri')),
    version      bigint NOT NULL DEFAULT 1,
    updated_by   text,
    updated_at   timestamptz
);

CREATE TABLE adm.holiday (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    name_en         text NOT NULL,
    name_ar         text NOT NULL,
    date_from       date NOT NULL,
    date_to         date NOT NULL,
    recurring_hijri boolean NOT NULL DEFAULT false,      -- repeats every Hijri year on the same Hijri date
    year            int NOT NULL,
    created_at      timestamptz NOT NULL,
    CHECK (date_to >= date_from AND date_to - date_from <= 30)
);
CREATE INDEX holiday_year ON adm.holiday (tenant_id, year);

CREATE TABLE adm.reminder_policy (
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    kind               text NOT NULL CHECK (kind IN ('attestation', 'review', 'approval_sla', 'exception_expiry', 'ownership_transfer')),
    steps              jsonb NOT NULL DEFAULT '[]',      -- [{ offsetDays, anchor, action, target }]
    repeat_every_days  int CHECK (repeat_every_days BETWEEN 1 AND 60),
    default_due_days   int CHECK (default_due_days BETWEEN 1 AND 365),
    count_working_days boolean NOT NULL DEFAULT false,
    max_months         int CHECK (max_months BETWEEN 1 AND 60),
    version            bigint NOT NULL DEFAULT 1,
    updated_by         text,
    updated_at         timestamptz,
    PRIMARY KEY (tenant_id, kind)
);

-- ── Branding and history ──────────────────────────────────────────────────────────────────────────────────
CREATE TABLE adm.branding (
    tenant_id         uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    logo_file_id      uuid,
    primary_color     text NOT NULL DEFAULT '#00684A' CHECK (primary_color ~ '^#[0-9A-F]{6}$'),
    font_latin        text NOT NULL DEFAULT 'Figtree',
    font_arabic       text NOT NULL DEFAULT 'Almarai',
    watermark_text_en text,
    watermark_text_ar text,
    export_footer_en  text,
    export_footer_ar  text,
    version           bigint NOT NULL DEFAULT 1,
    updated_by        text,
    updated_at        timestamptz
);

CREATE TABLE adm.config_version (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    area            text NOT NULL CHECK (area IN ('org', 'doc_types', 'metadata', 'taxonomy', 'calendar', 'reminders', 'branding', 'security', 'workflow', 'ai')),
    object_key      text NOT NULL,
    version_no      int NOT NULL,
    snapshot        jsonb,                              -- null = the object was deleted in this version
    restorable      boolean NOT NULL DEFAULT true,
    changed_by      text,
    changed_by_name text,
    changed_at      timestamptz NOT NULL,
    summary_en      text NOT NULL,
    summary_ar      text NOT NULL,
    rollback_of     uuid REFERENCES adm.config_version(id),
    UNIQUE (tenant_id, area, object_key, version_no)
);
CREATE INDEX config_version_recent ON adm.config_version (tenant_id, changed_at DESC, id DESC);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['org_unit', 'location', 'job_title', 'group', 'group_member', 'document_type', 'id_counter', 'id_allocation',
        'metadata_field', 'category', 'tag', 'classification', 'calendar', 'holiday', 'reminder_policy', 'branding', 'config_version'] LOOP
        EXECUTE format('ALTER TABLE adm.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE adm.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON adm.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON adm.org_unit, adm.location, adm.job_title, adm."group", adm.group_member, adm.document_type,
    adm.metadata_field, adm.category, adm.tag, adm.holiday TO epms_app;
GRANT SELECT, INSERT, UPDATE ON adm.id_counter, adm.classification, adm.calendar, adm.reminder_policy, adm.branding TO epms_app;
-- History and allocations are append-only.
GRANT SELECT, INSERT ON adm.id_allocation, adm.config_version TO epms_app;
