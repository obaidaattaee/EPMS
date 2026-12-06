-- Versions (M05). M04 ships the draft-only skeleton: one draft per document at a time, its provisional label, its co-authors and
-- everyone who saved content (editors feed segregation of duties, BR-02). M05 adds numbering, change info, hash and immutability.
CREATE SCHEMA IF NOT EXISTS ver;
GRANT USAGE ON SCHEMA ver TO epms_app;

CREATE TABLE ver.document_version (
    id                  uuid PRIMARY KEY,
    tenant_id           uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id         uuid NOT NULL,           -- lib.document (no FK across modules)
    status              text NOT NULL DEFAULT 'draft' CHECK (status IN ('draft', 'in_review')),
    provisional_label   text NOT NULL,
    based_on_version_id uuid REFERENCES ver.document_version(id),
    based_on_label      text,
    author_id           uuid NOT NULL,
    co_author_ids       uuid[] NOT NULL DEFAULT '{}',
    editors             uuid[] NOT NULL DEFAULT '{}',
    created_at          timestamptz NOT NULL,
    last_saved_at       timestamptz,
    version             bigint NOT NULL DEFAULT 1
);
-- At most one open draft per document (VER-05): a second "New version" opens the existing one.
CREATE UNIQUE INDEX document_version_one_draft ON ver.document_version (tenant_id, document_id) WHERE status = 'draft';
CREATE INDEX document_version_document ON ver.document_version (tenant_id, document_id);

ALTER TABLE ver.document_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE ver.document_version FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON ver.document_version USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
GRANT SELECT, INSERT, UPDATE, DELETE ON ver.document_version TO epms_app;
