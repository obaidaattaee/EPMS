-- OpenSearch is optional: documents whose search entry couldn't be written wait here and are re-indexed
-- by lib.search-catch-up once search is reachable again.
CREATE TABLE lib.search_backlog (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id uuid NOT NULL,
    queued_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, document_id)
);
ALTER TABLE lib.search_backlog ENABLE ROW LEVEL SECURITY;
ALTER TABLE lib.search_backlog FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON lib.search_backlog USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
GRANT SELECT, INSERT, DELETE ON lib.search_backlog TO epms_app;
