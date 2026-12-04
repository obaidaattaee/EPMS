-- Identity and access (M01). Users, tenant-editable roles, policies, sessions and IdP mirrors.
-- Role templates (SRS §10) ship with the release as embedded JSON and are not stored per tenant.
CREATE SCHEMA IF NOT EXISTS iam;
GRANT USAGE ON SCHEMA iam TO epms_app;

CREATE TABLE iam."user" (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    handle             text,                         -- stable per-tenant handle (seed/dev identities, Keycloak username hint)
    keycloak_sub       text,
    email              text NOT NULL,
    name_en            text NOT NULL,
    name_ar            text,
    employee_no_enc    bytea,                        -- encrypted with the tenant DEK (not searchable)
    employee_no_key    uuid,
    org_unit_id        uuid,                         -- M02 owns org units; names below are a cache refreshed by Adm.OrgUnitChanged
    org_unit_code      text,
    org_unit_en        text,
    org_unit_ar        text,
    manager_id         uuid REFERENCES iam."user"(id) DEFERRABLE INITIALLY DEFERRED,
    job_title_en       text,
    job_title_ar       text,
    location_id        uuid,
    employment_type    text NOT NULL DEFAULT 'employee' CHECK (employment_type IN ('employee', 'contractor', 'external')),
    status             text NOT NULL DEFAULT 'invited' CHECK (status IN ('invited', 'active', 'suspended', 'deactivated')),
    preferred_language text NOT NULL DEFAULT 'en' CHECK (preferred_language IN ('en', 'ar')),
    calendar_pref      text NOT NULL DEFAULT 'both' CHECK (calendar_pref IN ('gregorian', 'hijri', 'both')),
    theme_pref         text NOT NULL DEFAULT 'system' CHECK (theme_pref IN ('light', 'dark', 'system')),
    auth_source        text NOT NULL DEFAULT 'sso' CHECK (auth_source IN ('sso', 'scim', 'hr', 'local')),
    mfa_enrolled       boolean NOT NULL DEFAULT false,
    last_active_at     timestamptz,
    created_at         timestamptz NOT NULL,
    updated_at         timestamptz NOT NULL,
    deactivated_at     timestamptz,
    version            bigint NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX user_email ON iam."user" (tenant_id, lower(email));
CREATE UNIQUE INDEX user_handle ON iam."user" (tenant_id, handle) WHERE handle IS NOT NULL;
CREATE UNIQUE INDEX user_sub ON iam."user" (tenant_id, keycloak_sub) WHERE keycloak_sub IS NOT NULL;
CREATE INDEX user_list ON iam."user" (tenant_id, name_en, id);
CREATE INDEX user_manager ON iam."user" (tenant_id, manager_id);

CREATE TABLE iam.role (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    key              text NOT NULL,
    name_en          text NOT NULL,
    name_ar          text NOT NULL,
    description_en   text,
    description_ar   text,
    template_key     text,
    template_version int,
    cloned_from      uuid REFERENCES iam.role(id) ON DELETE SET NULL DEFERRABLE INITIALLY DEFERRED,
    sort_order       int NOT NULL DEFAULT 100,
    version          bigint NOT NULL DEFAULT 1,
    created_at       timestamptz NOT NULL,
    updated_at       timestamptz NOT NULL,
    UNIQUE (tenant_id, key)
);

CREATE TABLE iam.role_permission (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    role_id        uuid NOT NULL REFERENCES iam.role(id) ON DELETE CASCADE,
    permission_key text NOT NULL,
    scope          text NOT NULL,
    PRIMARY KEY (role_id, permission_key)
);

CREATE TABLE iam.user_role (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id    uuid NOT NULL REFERENCES iam."user"(id),
    role_id    uuid NOT NULL REFERENCES iam.role(id),       -- no cascade: deleting a role in use is refused (409 role_in_use)
    granted_by text,
    granted_at timestamptz NOT NULL,
    source     text NOT NULL DEFAULT 'manual' CHECK (source IN ('manual', 'seed', 'idp_group', 'jit', 'sso', 'scim', 'hr', 'local', 'import')),
    PRIMARY KEY (user_id, role_id)
);
CREATE INDEX user_role_role ON iam.user_role (tenant_id, role_id);

CREATE TABLE iam.sod_policy (
    tenant_id           uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    block_self_approval boolean NOT NULL DEFAULT true,
    changed_by          text,
    changed_at          timestamptz,
    reason              text,
    version             bigint NOT NULL DEFAULT 1
);

CREATE TABLE iam.security_policy (
    tenant_id               uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    pw_min_length           int NOT NULL DEFAULT 12 CHECK (pw_min_length BETWEEN 8 AND 64),
    pw_history              int NOT NULL DEFAULT 10,
    lockout_attempts        int NOT NULL DEFAULT 5 CHECK (lockout_attempts BETWEEN 3 AND 20),
    lockout_minutes         int NOT NULL DEFAULT 15,
    mfa_required_local      boolean NOT NULL DEFAULT true,
    mfa_required_external   boolean NOT NULL DEFAULT true,
    block_reused_passwords  boolean NOT NULL DEFAULT true,
    notify_new_device       boolean NOT NULL DEFAULT true,
    local_accounts_enabled  boolean NOT NULL DEFAULT true,
    session_timeout_min     int NOT NULL DEFAULT 30 CHECK (session_timeout_min IN (15, 30, 60, 120)),
    max_concurrent_sessions int NOT NULL DEFAULT 3 CHECK (max_concurrent_sessions BETWEEN 1 AND 10),
    ip_allowlist            cidr[] NOT NULL DEFAULT '{}',
    version                 bigint NOT NULL DEFAULT 1,
    updated_by              text,
    updated_at              timestamptz
);

CREATE TABLE iam.session (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id       uuid NOT NULL REFERENCES iam."user"(id),
    auth_method   text NOT NULL,
    idp_alias     text,
    created_at    timestamptz NOT NULL,
    last_seen_at  timestamptz NOT NULL,
    ip            inet,
    user_agent    text,
    device_label  text,
    city          text,
    revoked_at    timestamptz,
    revoked_by    text,
    revoke_reason text
);
CREATE INDEX session_by_user ON iam.session (tenant_id, user_id, created_at DESC);

CREATE TABLE iam.idp_connection (
    id                  uuid PRIMARY KEY,
    tenant_id           uuid NOT NULL REFERENCES kernel.tenant(id),
    kind                text NOT NULL CHECK (kind IN ('saml', 'oidc')),
    display_name        text NOT NULL,
    keycloak_alias      text NOT NULL,
    status              text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'disabled')),
    with_scim           boolean NOT NULL DEFAULT false,
    metadata_url        text,
    cert_expires_at     timestamptz,
    attribute_mapping   jsonb NOT NULL DEFAULT '{}',
    group_role_mappings jsonb NOT NULL DEFAULT '[]',
    created_at          timestamptz NOT NULL,
    updated_at          timestamptz NOT NULL,
    version             bigint NOT NULL DEFAULT 1,
    UNIQUE (tenant_id, keycloak_alias)
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['user', 'role', 'role_permission', 'user_role', 'sod_policy', 'security_policy', 'session', 'idp_connection'] LOOP
        EXECUTE format('ALTER TABLE iam.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE iam.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON iam.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

-- Users are never hard-deleted (audit references): no DELETE grant on iam.user.
GRANT SELECT, INSERT, UPDATE ON iam."user", iam.sod_policy, iam.security_policy, iam.session TO epms_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON iam.role, iam.role_permission, iam.user_role, iam.idp_connection TO epms_app;
