-- Versions (M05): numbering, change info, content hash, the full state machine and database-enforced immutability (SDC-04).

ALTER TABLE ver.document_version DROP CONSTRAINT IF EXISTS document_version_status_check;
ALTER TABLE ver.document_version ADD CONSTRAINT document_version_status_check
    CHECK (status IN ('draft', 'in_review', 'approved', 'published', 'superseded', 'retired', 'archived'));

ALTER TABLE ver.document_version
    ADD COLUMN major                          int,
    ADD COLUMN minor                          int,
    ADD COLUMN label                          text,            -- "3.1", reserved at submit
    ADD COLUMN change_class                   text CHECK (change_class IN ('major', 'minor')),
    ADD COLUMN change_summary_en              text CHECK (char_length(change_summary_en) <= 2000),
    ADD COLUMN change_summary_ar              text CHECK (char_length(change_summary_ar) <= 2000),
    ADD COLUMN what_changed_en                text CHECK (char_length(what_changed_en) <= 2000),
    ADD COLUMN what_changed_ar                text CHECK (char_length(what_changed_ar) <= 2000),
    ADD COLUMN what_changed_ai_interaction_id text,
    ADD COLUMN what_changed_confirmed_by      uuid,
    ADD COLUMN restored_from_version_id       uuid REFERENCES ver.document_version(id),
    ADD COLUMN content_hash                   bytea,
    ADD COLUMN hash_algo                      text,
    ADD COLUMN approval_record_id             uuid,            -- M08
    ADD COLUMN submit_count                   int NOT NULL DEFAULT 0,
    ADD COLUMN submitted_at                   timestamptz,
    ADD COLUMN approved_at                    timestamptz,
    ADD COLUMN published_at                   timestamptz,
    ADD COLUMN effective_date                 date,
    ADD COLUMN superseded_at                  timestamptz,
    ADD COLUMN retired_at                     timestamptz,
    ADD COLUMN archived_at                    timestamptz;

-- A number belongs to one version once it left the draft state (never reused after approval).
CREATE UNIQUE INDEX document_version_number ON ver.document_version (tenant_id, document_id, major, minor) WHERE status <> 'draft';
-- Exactly one version in force per document (VER-04, BR-04). Two concurrent publishes: the second hits this index.
CREATE UNIQUE INDEX document_version_one_published ON ver.document_version (tenant_id, document_id) WHERE status = 'published';
-- One open revision per document: a draft or a version in review (a second "New version" opens it).
DROP INDEX IF EXISTS ver.document_version_one_draft;
CREATE UNIQUE INDEX document_version_one_open ON ver.document_version (tenant_id, document_id) WHERE status IN ('draft', 'in_review');

-- Allowed status changes (SRS §6.3). The application checks them first and answers 409 invalid_version_transition; the trigger
-- is the backstop for anyone holding the application's credentials.
CREATE OR REPLACE FUNCTION ver.transition_allowed(from_status text, to_status text) RETURNS boolean
LANGUAGE sql IMMUTABLE AS $$
    SELECT (from_status, to_status) IN (
        ('draft', 'in_review'), ('in_review', 'draft'), ('in_review', 'approved'),
        ('approved', 'published'), ('approved', 'draft'),
        ('published', 'superseded'), ('published', 'retired'),
        ('superseded', 'archived'), ('retired', 'archived'))
$$;

-- SDC-04: once a version is approved, only its status (along allowed transitions), the lifecycle timestamps and, while approved,
-- the effective date may change. Everything else raises immutable_version, whoever runs the UPDATE.
CREATE OR REPLACE FUNCTION ver.guard_version() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.status <> 'draft' THEN
            RAISE EXCEPTION 'immutable_version: version % is %, it can''t be deleted', OLD.id, OLD.status USING ERRCODE = 'insufficient_privilege';
        END IF;
        RETURN OLD;
    END IF;
    IF NEW.status IS DISTINCT FROM OLD.status AND NOT ver.transition_allowed(OLD.status, NEW.status) THEN
        RAISE EXCEPTION 'invalid_version_transition: % → %', OLD.status, NEW.status USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status IN ('approved', 'published', 'superseded', 'retired', 'archived') THEN
        IF NEW.effective_date IS DISTINCT FROM OLD.effective_date AND OLD.status <> 'approved' THEN
            RAISE EXCEPTION 'immutable_version: the effective date of version % is fixed', OLD.id USING ERRCODE = 'insufficient_privilege';
        END IF;
        IF (NEW.id, NEW.tenant_id, NEW.document_id, NEW.provisional_label, NEW.based_on_version_id, NEW.based_on_label, NEW.author_id,
            NEW.co_author_ids, NEW.editors, NEW.created_at, NEW.last_saved_at, NEW.major, NEW.minor, NEW.label, NEW.change_class,
            NEW.change_summary_en, NEW.change_summary_ar, NEW.what_changed_en, NEW.what_changed_ar, NEW.what_changed_ai_interaction_id,
            NEW.what_changed_confirmed_by, NEW.restored_from_version_id, NEW.content_hash, NEW.hash_algo, NEW.approval_record_id,
            NEW.submit_count, NEW.submitted_at, NEW.approved_at)
           IS DISTINCT FROM
           (OLD.id, OLD.tenant_id, OLD.document_id, OLD.provisional_label, OLD.based_on_version_id, OLD.based_on_label, OLD.author_id,
            OLD.co_author_ids, OLD.editors, OLD.created_at, OLD.last_saved_at, OLD.major, OLD.minor, OLD.label, OLD.change_class,
            OLD.change_summary_en, OLD.change_summary_ar, OLD.what_changed_en, OLD.what_changed_ar, OLD.what_changed_ai_interaction_id,
            OLD.what_changed_confirmed_by, OLD.restored_from_version_id, OLD.content_hash, OLD.hash_algo, OLD.approval_record_id,
            OLD.submit_count, OLD.submitted_at, OLD.approved_at)
           -- Withdrawing an approved version (approved → draft) reopens it, so its approval data may be cleared.
           AND NOT (OLD.status = 'approved' AND NEW.status = 'draft') THEN
            RAISE EXCEPTION 'immutable_version: version % is %, its content and record can''t change', OLD.id, OLD.status
                USING ERRCODE = 'insufficient_privilege';
        END IF;
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER document_version_guard
    BEFORE UPDATE OR DELETE ON ver.document_version
    FOR EACH ROW EXECUTE FUNCTION ver.guard_version();
CREATE TRIGGER document_version_no_truncate
    BEFORE TRUNCATE ON ver.document_version
    FOR EACH STATEMENT EXECUTE FUNCTION kernel.reject_mutation();

-- Lets other schemas' triggers (aut content) ask whether a version is still editable without a grant on the whole table.
CREATE OR REPLACE FUNCTION ver.version_is_open(version_id uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT COALESCE((SELECT status = 'draft' FROM ver.document_version v WHERE v.id = $1), true)
$$;
GRANT EXECUTE ON FUNCTION ver.version_is_open(uuid) TO epms_app;

-- Cached clause diffs between two immutable versions (VER-03); drafts are never cached.
CREATE TABLE ver.diff_cache (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    a_id       uuid NOT NULL,
    b_id       uuid NOT NULL,
    language   text NOT NULL,
    payload    jsonb NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, a_id, b_id, language)
);
ALTER TABLE ver.diff_cache ENABLE ROW LEVEL SECURITY;
ALTER TABLE ver.diff_cache FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON ver.diff_cache USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
GRANT SELECT, INSERT, DELETE ON ver.diff_cache TO epms_app;
