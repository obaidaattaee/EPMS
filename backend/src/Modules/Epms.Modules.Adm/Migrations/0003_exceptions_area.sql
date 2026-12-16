-- G-M14-4 (ADM-10): exception settings and the exception routing table show in the configuration history ("exceptions" area).
ALTER TABLE adm.config_version DROP CONSTRAINT IF EXISTS config_version_area_check;
ALTER TABLE adm.config_version ADD CONSTRAINT config_version_area_check
    CHECK (area IN ('org', 'doc_types', 'metadata', 'taxonomy', 'calendar', 'reminders', 'branding', 'security', 'workflow', 'ai', 'exceptions'));
