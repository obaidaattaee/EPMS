-- M13 retention (REV-05): the content of a purged version may be deleted (and only deleted); everything else stays locked (SDC-04).
CREATE OR REPLACE FUNCTION aut.guard_version_content() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    old_v uuid;
    new_v uuid;
BEGIN
    IF TG_TABLE_NAME = 'clause' THEN
        IF TG_OP <> 'INSERT' THEN SELECT version_id INTO old_v FROM aut.content_variant WHERE id = OLD.variant_id; END IF;
        IF TG_OP <> 'DELETE' THEN SELECT version_id INTO new_v FROM aut.content_variant WHERE id = NEW.variant_id; END IF;
    ELSE
        IF TG_OP <> 'INSERT' THEN old_v := OLD.version_id; END IF;
        IF TG_OP <> 'DELETE' THEN new_v := NEW.version_id; END IF;
    END IF;
    -- A clause deleted by the cascade from its (already deleted) variant has no version left to look up.
    IF TG_OP = 'DELETE' AND (old_v IS NULL OR ver.version_is_purged(old_v)) THEN RETURN OLD; END IF;
    IF (old_v IS NOT NULL AND NOT ver.version_is_open(old_v)) OR (new_v IS NOT NULL AND NOT ver.version_is_open(new_v)) THEN
        RAISE EXCEPTION 'immutable_version: the content of version % can''t change (% on aut.%)', COALESCE(old_v, new_v), TG_OP, TG_TABLE_NAME
            USING ERRCODE = 'insufficient_privilege';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END $$;
