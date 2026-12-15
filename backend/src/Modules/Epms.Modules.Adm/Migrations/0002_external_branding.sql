-- G-M09-2: external-portal branding override. External users (auditors, contractors) can be shown their own logo and accent
-- colour; null means "same as the tenant branding".
ALTER TABLE adm.branding ADD COLUMN external_logo_file_id uuid;
ALTER TABLE adm.branding ADD COLUMN external_primary_color text CHECK (external_primary_color ~ '^#[0-9A-F]{6}$');
