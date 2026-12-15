-- G-M10-1: the disciplinary webhook secret is stored encrypted with the tenant DEK (key id + AES-GCM), never in plain text.
-- SQL can't encrypt with the application's keys, so a plain-text secret is dropped, not converted: an admin re-enters it
-- (pre-production; no tenant has a live HR webhook). Settings with a webhook channel are switched off until then.
ALTER TABLE att.disciplinary_setting ADD COLUMN webhook_secret_enc bytea;
UPDATE att.disciplinary_setting SET enabled = false WHERE channel = 'webhook' AND webhook_secret IS NOT NULL;
ALTER TABLE att.disciplinary_setting DROP COLUMN webhook_secret;
