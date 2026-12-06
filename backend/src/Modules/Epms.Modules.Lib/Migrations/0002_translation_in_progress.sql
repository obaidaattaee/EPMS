-- M06: the Documents list translation column also shows "in_progress" (a translation started but not complete).
ALTER TABLE lib.document DROP CONSTRAINT document_translation_status_check;
ALTER TABLE lib.document ADD CONSTRAINT document_translation_status_check
    CHECK (translation_status IN ('current', 'outdated', 'in_progress', 'missing'));
