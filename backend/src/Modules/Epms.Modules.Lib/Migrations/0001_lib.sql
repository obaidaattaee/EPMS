-- Library and search (M03): the document aggregate, relations, explicit assignments, personal shortcuts and view stats.
-- Status changes only through IDocumentLifecycle; codes come from adm's never-reused allocator (BR-15).
CREATE SCHEMA IF NOT EXISTS lib;
GRANT USAGE ON SCHEMA lib TO epms_app;

CREATE TABLE lib.document (
    id                           uuid PRIMARY KEY,
    tenant_id                    uuid NOT NULL REFERENCES kernel.tenant(id),
    code                         text NOT NULL,
    type_code                    text NOT NULL,
    parent_document_id           uuid REFERENCES lib.document(id),
    title_en                     text,
    title_ar                     text,
    summary_en                   text,
    summary_ar                   text,
    category_id                  uuid NOT NULL,          -- adm.category (no FK across modules)
    owner_id                     uuid NOT NULL,          -- iam.user
    department_code              text NOT NULL,          -- adm.org_unit code
    classification               text NOT NULL CHECK (classification IN ('public', 'internal', 'confidential', 'restricted')),
    master_language              text NOT NULL DEFAULT 'en' CHECK (master_language IN ('en', 'ar')),
    languages                    text[] NOT NULL DEFAULT '{en}',
    status                       text NOT NULL DEFAULT 'draft'
        CHECK (status IN ('draft', 'in_review', 'approved', 'published', 'under_revision', 'retired', 'archived')),
    review_frequency_months      int,
    effective_date               date,
    next_review_date             date,
    attestation_required         boolean NOT NULL DEFAULT false,
    current_published_version_id uuid,
    current_version_label        text,
    translation_status           text NOT NULL DEFAULT 'missing' CHECK (translation_status IN ('current', 'outdated', 'missing')),
    custom                       jsonb NOT NULL DEFAULT '{}',
    tags                         text[] NOT NULL DEFAULT '{}',
    framework_ids                text[] NOT NULL DEFAULT '{}',
    control_ids                  text[] NOT NULL DEFAULT '{}',
    -- Principals explicitly given the document ("user:{id}", "group:{id}"), kept in step with restricted_assignment.
    acl                          text[] NOT NULL DEFAULT '{}',
    -- Reviewers assigned through M08 (scope "asg" of doc.view_drafts); empty until M08.
    reviewer_ids                 uuid[] NOT NULL DEFAULT '{}',
    ever_approved                boolean NOT NULL DEFAULT false,
    owner_inactive               boolean NOT NULL DEFAULT false,
    -- Natural key of a bulk-imported row (lib.documents importer), so a re-run never creates the document twice.
    import_key                   text,
    created_by                   uuid,
    created_at                   timestamptz NOT NULL,
    updated_at                   timestamptz NOT NULL,
    version                      bigint NOT NULL DEFAULT 1,
    CHECK (title_en IS NOT NULL OR title_ar IS NOT NULL),
    UNIQUE (tenant_id, code)
);
CREATE INDEX document_status ON lib.document (tenant_id, status);
CREATE INDEX document_category ON lib.document (tenant_id, category_id);
CREATE INDEX document_department ON lib.document (tenant_id, department_code);
CREATE INDEX document_owner ON lib.document (tenant_id, owner_id);
CREATE INDEX document_parent ON lib.document (tenant_id, parent_document_id);
CREATE INDEX document_acl ON lib.document USING gin (acl);
CREATE UNIQUE INDEX document_import_key ON lib.document (tenant_id, import_key) WHERE import_key IS NOT NULL;

CREATE TABLE lib.document_relation (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    from_id    uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    to_id      uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    kind       text NOT NULL CHECK (kind IN ('supports', 'supersedes', 'references', 'implements')),
    created_by uuid,
    created_at timestamptz NOT NULL,
    CHECK (from_id <> to_id),
    UNIQUE (tenant_id, from_id, to_id, kind)
);
CREATE INDEX document_relation_to ON lib.document_relation (tenant_id, to_id);

-- Explicit assignment: required for Restricted documents (BR-11) and the only way External users see a document.
CREATE TABLE lib.restricted_assignment (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id    uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    principal_type text NOT NULL CHECK (principal_type IN ('user', 'group')),
    principal_id   uuid NOT NULL,
    added_by       uuid,
    added_at       timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, document_id, principal_type, principal_id)
);

CREATE TABLE lib.favourite (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id     uuid NOT NULL,
    document_id uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    created_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, user_id, document_id)
);

CREATE TABLE lib.recent_view (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id     uuid NOT NULL,
    document_id uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    viewed_at   timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, user_id, document_id)
);
CREATE INDEX recent_view_user ON lib.recent_view (tenant_id, user_id, viewed_at DESC);

CREATE TABLE lib.saved_view (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id    uuid NOT NULL,
    screen     text NOT NULL CHECK (screen IN ('library', 'documents', 'search')),
    name       text NOT NULL,
    query      jsonb NOT NULL DEFAULT '{}',
    is_default boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL
);
CREATE UNIQUE INDEX saved_view_name ON lib.saved_view (tenant_id, user_id, screen, lower(name));

CREATE TABLE lib.document_view_stat (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    day         date NOT NULL,
    views       int NOT NULL DEFAULT 0,
    PRIMARY KEY (tenant_id, document_id, day)
);

-- Seed content (dev flag, until M05 ships IPublishedContentProvider): clause text and extracted attachment text.
CREATE TABLE lib.seed_clause (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    stable_key  text NOT NULL,
    number      text NOT NULL,
    heading     boolean NOT NULL DEFAULT false,
    text_en     text,
    text_ar     text,
    sort        int NOT NULL,
    PRIMARY KEY (tenant_id, document_id, stable_key)
);

-- Text extracted from scanned attachments (Kernel.FileScanned → extractor), indexed for search.
CREATE TABLE lib.attachment_text (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id uuid NOT NULL REFERENCES lib.document(id) ON DELETE CASCADE,
    file_id     uuid NOT NULL,
    name        text NOT NULL,
    text        text NOT NULL DEFAULT '',
    extracted_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, document_id, file_id)
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['document', 'document_relation', 'restricted_assignment', 'favourite', 'recent_view', 'saved_view',
        'document_view_stat', 'seed_clause', 'attachment_text'] LOOP
        EXECUTE format('ALTER TABLE lib.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE lib.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON lib.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON lib.document, lib.document_relation, lib.restricted_assignment, lib.favourite, lib.recent_view,
    lib.saved_view, lib.document_view_stat, lib.seed_clause, lib.attachment_text TO epms_app;
