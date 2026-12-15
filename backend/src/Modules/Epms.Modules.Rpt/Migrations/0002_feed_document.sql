-- Feed items name the document they are about, so Confidential / Restricted items can always be checked against IDocumentVisibility
-- (fail closed: an audited-classification item without a document is never shown).
ALTER TABLE rpt.activity_feed ADD COLUMN document_id uuid;
UPDATE rpt.activity_feed SET document_id = object_id::uuid WHERE object_type = 'document' AND object_id ~ '^[0-9a-fA-F-]{36}$';
