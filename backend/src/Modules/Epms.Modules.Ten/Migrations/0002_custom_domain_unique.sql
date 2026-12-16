-- TEN-07: a custom domain belongs to one tenant, compared case-insensitively (values are stored IDN-normalised and lower case).
CREATE UNIQUE INDEX IF NOT EXISTS tenant_profile_custom_domain_ci ON ten.tenant_profile (lower(custom_domain)) WHERE custom_domain IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS kernel_tenant_custom_domain_ci ON kernel.tenant (lower(custom_domain)) WHERE custom_domain IS NOT NULL;
