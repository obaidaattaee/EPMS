-- M19 tenant lifecycle on kernel.tenant (expand only).
-- * full status set (TEN-01/08), verified custom domain for host resolution (TEN-07)
-- * the operator plane: app sessions that set app.plane = 'platform' (a separate connection pool, M19 PlatformDb)
-- * kernel.tenant is written only by the operator plane or the migrator (seed); region is immutable (BR-23)

CREATE OR REPLACE FUNCTION kernel.platform_plane() RETURNS boolean
LANGUAGE sql STABLE AS $$ SELECT coalesce(current_setting('app.plane', true), '') = 'platform' $$;
GRANT EXECUTE ON FUNCTION kernel.platform_plane() TO epms_app;

ALTER TABLE kernel.tenant DROP CONSTRAINT IF EXISTS tenant_status_check;
ALTER TABLE kernel.tenant ADD CONSTRAINT tenant_status_check
    CHECK (status IN ('provisioning', 'active', 'trial', 'suspended', 'terminating', 'purged'));
ALTER TABLE kernel.tenant ADD COLUMN IF NOT EXISTS custom_domain text UNIQUE;

-- BR-23: one region per tenant, for good. Only the audited migration job (M23 runbook) sets app.region_migration_id.
CREATE OR REPLACE FUNCTION kernel.tenant_region_immutable() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.region IS DISTINCT FROM OLD.region AND coalesce(current_setting('app.region_migration_id', true), '') = '' THEN
        RAISE EXCEPTION 'region_immutable: the data region of tenant % cannot change (BR-23)', OLD.id USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER tenant_region_immutable BEFORE UPDATE ON kernel.tenant FOR EACH ROW EXECUTE FUNCTION kernel.tenant_region_immutable();

-- The tenant plane can read kernel.tenant but never write it, even though it shares the app role with the operator plane.
CREATE OR REPLACE FUNCTION kernel.tenant_platform_write() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF current_user <> 'epms_migrator' AND NOT kernel.platform_plane()
       AND NOT coalesce((SELECT rolsuper FROM pg_roles WHERE rolname = current_user), false) THEN
        RAISE EXCEPTION 'platform_only: kernel.tenant is written by the operator plane' USING ERRCODE = 'insufficient_privilege';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER tenant_platform_write BEFORE INSERT OR UPDATE OR DELETE ON kernel.tenant
    FOR EACH ROW EXECUTE FUNCTION kernel.tenant_platform_write();

GRANT INSERT, UPDATE ON kernel.tenant TO epms_app;
