-- Bilingual content (M06): one translation per (version, non-master language) and one sync row per master clause key.
-- A translation's text lives in Authoring (aut.content_variant); this schema tracks whether it still matches its master (LOC-03, BR-19).
CREATE SCHEMA IF NOT EXISTS loc;
GRANT USAGE ON SCHEMA loc TO epms_app;

CREATE TABLE loc.translation (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id        uuid NOT NULL,           -- lib.document (no FK across modules)
    version_id         uuid NOT NULL,           -- ver.document_version
    language           text NOT NULL,
    variant_id         uuid NOT NULL,           -- aut.content_variant
    status             text NOT NULL CHECK (status IN ('in_progress', 'outdated', 'current')),
    required           boolean NOT NULL DEFAULT true,
    marked_current_by  uuid,
    marked_current_at  timestamptz,
    synced_at          timestamptz,             -- last master comparison
    created_at         timestamptz NOT NULL,
    version            bigint NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX translation_version_language ON loc.translation (tenant_id, version_id, language);
CREATE INDEX translation_document ON loc.translation (tenant_id, document_id);

CREATE TABLE loc.clause_sync (
    tenant_id                uuid NOT NULL REFERENCES kernel.tenant(id),
    translation_id           uuid NOT NULL REFERENCES loc.translation(id) ON DELETE CASCADE,
    stable_key               text NOT NULL,
    state                    text NOT NULL CHECK (state IN ('untranslated', 'current', 'outdated', 'ai_pending')),
    master_hash_at_sync      text,              -- SHA-256 of the normalised master text when last in sync
    master_change            text CHECK (master_change IN ('added', 'modified', 'removed')),
    master_text_at_sync      text,              -- the master text it was in sync with (feeds the mini redline)
    translation_hash_at_flag text,              -- the translation text when flagged ("Mark updated" needs an edit since)
    ai_interaction_id        text,
    resolved_by              uuid,
    resolved_at              timestamptz,
    resolution               text CHECK (resolution IN ('updated', 'confirmed', 'ai_accepted')),
    PRIMARY KEY (translation_id, stable_key)
);

ALTER TABLE loc.translation ENABLE ROW LEVEL SECURITY;
ALTER TABLE loc.translation FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON loc.translation USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
ALTER TABLE loc.clause_sync ENABLE ROW LEVEL SECURITY;
ALTER TABLE loc.clause_sync FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON loc.clause_sync USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
GRANT SELECT, INSERT, UPDATE, DELETE ON loc.translation, loc.clause_sync TO epms_app;
