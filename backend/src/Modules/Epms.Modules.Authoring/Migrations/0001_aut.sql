-- Authoring (M04): templates, bilingual content variants with a clause projection, comments, attachments, exports and settings.
-- Content is stored per (version, language) so M06 can add translations; stable clause keys never change (AUT-04).
CREATE SCHEMA IF NOT EXISTS aut;
GRANT USAGE ON SCHEMA aut TO epms_app;

CREATE TABLE aut.template (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    type_code    text NOT NULL,
    name_en      text NOT NULL,
    name_ar      text NOT NULL,
    content_json jsonb NOT NULL,
    version      int NOT NULL DEFAULT 1,
    active       boolean NOT NULL DEFAULT true,
    updated_by   uuid,
    updated_at   timestamptz NOT NULL
);
-- One active template per type; saving creates a new version and archives the previous one.
CREATE UNIQUE INDEX template_active ON aut.template (tenant_id, type_code) WHERE active;

CREATE TABLE aut.template_section (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    template_id uuid NOT NULL REFERENCES aut.template(id) ON DELETE CASCADE,
    key         text NOT NULL,
    title_en    text NOT NULL,
    title_ar    text NOT NULL,
    guidance_en text,
    guidance_ar text,
    mandatory   boolean NOT NULL DEFAULT false,
    sort        int NOT NULL,
    PRIMARY KEY (tenant_id, template_id, key)
);

CREATE TABLE aut.content_variant (
    id             uuid PRIMARY KEY,
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id    uuid NOT NULL,
    version_id     uuid NOT NULL,            -- ver.document_version
    language       text NOT NULL CHECK (language IN ('en', 'ar')),
    is_master      boolean NOT NULL DEFAULT true,
    ydoc_state     bytea,                    -- Yjs update (compacted), owned by the collaboration server
    content_json   jsonb NOT NULL,           -- ProseMirror JSON derived on save
    content_hash   text,                     -- idempotency key of the last save (SDC-07)
    template_id    uuid,
    source_file_id uuid,                     -- AUT-02 authoritative upload
    source_mode    text NOT NULL DEFAULT 'editor' CHECK (source_mode IN ('editor', 'uploaded')),
    source_text    text,
    source_preview_file_id uuid,             -- PDF rendering of an uploaded .docx (Gotenberg)
    word_count     int NOT NULL DEFAULT 0,
    clause_count   int NOT NULL DEFAULT 0,
    saved_at       timestamptz,
    saved_by       uuid,
    event_at       timestamptz,              -- last Aut.ContentSaved (throttled to one a minute)
    etag           bigint NOT NULL DEFAULT 1,
    UNIQUE (tenant_id, version_id, language)
);
CREATE INDEX content_variant_document ON aut.content_variant (tenant_id, document_id);

-- Projection rebuilt from content_json on every save: the basis for diff, mapping, search and translation alignment.
CREATE TABLE aut.clause (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    variant_id  uuid NOT NULL REFERENCES aut.content_variant(id) ON DELETE CASCADE,
    stable_key  text NOT NULL,
    section_key text NOT NULL,
    number      text NOT NULL,
    is_heading  boolean NOT NULL,
    text_plain  text NOT NULL,
    html        text NOT NULL,
    ai_suggested boolean NOT NULL DEFAULT false,
    "order"     int NOT NULL,
    PRIMARY KEY (tenant_id, variant_id, stable_key)
);

CREATE TABLE aut.comment_thread (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    variant_id  uuid NOT NULL REFERENCES aut.content_variant(id) ON DELETE CASCADE,
    clause_key  text,
    quote       text,
    anchor      jsonb,                       -- the comment mark carries the thread id; this keeps the last-known position
    status      text NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'resolved')),
    detached    boolean NOT NULL DEFAULT false,
    created_by  uuid NOT NULL,
    created_at  timestamptz NOT NULL,
    resolved_by uuid,
    resolved_at timestamptz
);
CREATE INDEX comment_thread_variant ON aut.comment_thread (tenant_id, variant_id);

CREATE TABLE aut.comment (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    thread_id  uuid NOT NULL REFERENCES aut.comment_thread(id) ON DELETE CASCADE,
    author_id  uuid NOT NULL,
    body       text NOT NULL,
    created_at timestamptz NOT NULL,
    edited_at  timestamptz
);
CREATE INDEX comment_by_thread ON aut.comment (tenant_id, thread_id);

CREATE TABLE aut.attachment (
    id         uuid PRIMARY KEY,
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    version_id uuid NOT NULL,
    file_id    uuid NOT NULL,
    title_en   text,
    title_ar   text,
    kind       text NOT NULL DEFAULT 'other' CHECK (kind IN ('appendix', 'form', 'diagram', 'checklist', 'other')),
    sort       int NOT NULL DEFAULT 0,
    added_by   uuid,
    added_at   timestamptz NOT NULL,
    UNIQUE (tenant_id, version_id, file_id)
);

CREATE TABLE aut.export_job (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id  uuid NOT NULL,
    version_id   uuid,                       -- null = the published content
    language     text NOT NULL CHECK (language IN ('en', 'ar')),
    format       text NOT NULL CHECK (format IN ('pdf', 'docx')),
    watermark    text NOT NULL CHECK (watermark IN ('draft', 'controlled_copy', 'none')),
    cache_key    text NOT NULL,
    status       text NOT NULL DEFAULT 'queued' CHECK (status IN ('queued', 'running', 'done', 'failed')),
    file_id      uuid,
    error        text,
    requested_by uuid,
    created_at   timestamptz NOT NULL,
    finished_at  timestamptz
);
CREATE INDEX export_job_cache ON aut.export_job (tenant_id, cache_key) WHERE status = 'done';

CREATE TABLE aut.settings (
    tenant_id          uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    max_attachment_mb  int NOT NULL DEFAULT 50 CHECK (max_attachment_mb BETWEEN 1 AND 500),
    autosave_ceiling_s int NOT NULL DEFAULT 30,
    allow_docx_convert boolean NOT NULL DEFAULT true,
    version            bigint NOT NULL DEFAULT 1
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['template', 'template_section', 'content_variant', 'clause', 'comment_thread', 'comment', 'attachment',
        'export_job', 'settings'] LOOP
        EXECUTE format('ALTER TABLE aut.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE aut.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON aut.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON aut.template, aut.template_section, aut.content_variant, aut.clause, aut.comment_thread, aut.comment,
    aut.attachment, aut.export_job, aut.settings TO epms_app;
