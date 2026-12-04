-- Sample module (dev only): proves every kernel service end to end. Hidden behind the kernel.sample flag.
CREATE SCHEMA IF NOT EXISTS sample;
GRANT USAGE ON SCHEMA sample TO epms_app;

CREATE TABLE sample.item (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    code        text NOT NULL,
    name        text NOT NULL,
    description text,
    file_id     uuid,
    version     bigint NOT NULL DEFAULT 1,
    created_by  text,
    created_at  timestamptz NOT NULL,
    updated_at  timestamptz NOT NULL,
    UNIQUE (tenant_id, code)
);
CREATE INDEX item_list ON sample.item (tenant_id, created_at DESC, id DESC);

-- Side effect of the ItemCreated handler, used to prove exactly-once handling.
CREATE TABLE sample.item_stats (
    tenant_id     uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    created_count bigint NOT NULL DEFAULT 0
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['item', 'item_stats'] LOOP
        EXECUTE format('ALTER TABLE sample.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE sample.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON sample.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON sample.item, sample.item_stats TO epms_app;
