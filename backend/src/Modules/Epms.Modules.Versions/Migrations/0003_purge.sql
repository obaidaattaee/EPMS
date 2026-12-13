-- M13 retention (REV-05): a purged version keeps its row as the tombstone (id, document, label, hashes, dates); its content is deleted by
-- Authoring. purged_at is not in the guarded record of ver.guard_version, so it can be stamped on an archived version.
ALTER TABLE ver.document_version ADD COLUMN purged_at timestamptz;
ALTER TABLE ver.document_version ADD CONSTRAINT document_version_purged_archived CHECK (purged_at IS NULL OR status = 'archived');

-- Lets aut content triggers allow deleting the content of a purged version, and nothing else.
CREATE OR REPLACE FUNCTION ver.version_is_purged(version_id uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT COALESCE((SELECT purged_at IS NOT NULL FROM ver.document_version v WHERE v.id = $1), false)
$$;
GRANT EXECUTE ON FUNCTION ver.version_is_purged(uuid) TO epms_app;
