-- SDC-04 (M05): the content of a version is locked once it leaves the draft state. In review it's read-only (the editor shows a
-- banner and the API refuses saves); approved, published, superseded, retired and archived content can never change. The trigger
-- applies to every role, including the application's own credentials. Comment threads stay writable (BR-05).

CREATE OR REPLACE FUNCTION aut.guard_version_content() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    old_v uuid;
    new_v uuid;
BEGIN
    -- The version each row belongs to, before and after the change (a clause belongs to its variant's version).
    IF TG_TABLE_NAME = 'clause' THEN
        IF TG_OP <> 'INSERT' THEN SELECT version_id INTO old_v FROM aut.content_variant WHERE id = OLD.variant_id; END IF;
        IF TG_OP <> 'DELETE' THEN SELECT version_id INTO new_v FROM aut.content_variant WHERE id = NEW.variant_id; END IF;
    ELSE
        IF TG_OP <> 'INSERT' THEN old_v := OLD.version_id; END IF;
        IF TG_OP <> 'DELETE' THEN new_v := NEW.version_id; END IF;
    END IF;
    IF (old_v IS NOT NULL AND NOT ver.version_is_open(old_v)) OR (new_v IS NOT NULL AND NOT ver.version_is_open(new_v)) THEN
        RAISE EXCEPTION 'immutable_version: the content of version % can''t change (% on aut.%)', COALESCE(old_v, new_v), TG_OP, TG_TABLE_NAME
            USING ERRCODE = 'insufficient_privilege';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER content_variant_guard BEFORE INSERT OR UPDATE OR DELETE ON aut.content_variant
    FOR EACH ROW EXECUTE FUNCTION aut.guard_version_content();
CREATE TRIGGER clause_guard BEFORE INSERT OR UPDATE OR DELETE ON aut.clause
    FOR EACH ROW EXECUTE FUNCTION aut.guard_version_content();
CREATE TRIGGER attachment_guard BEFORE INSERT OR UPDATE OR DELETE ON aut.attachment
    FOR EACH ROW EXECUTE FUNCTION aut.guard_version_content();
