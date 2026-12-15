-- G-M05-2: who last changed each clause of a draft and when, kept per clause on save so the editor can show
-- "Changed by {editor} · {time}". Unchanged clauses keep their earlier value; a new version starts with none.
ALTER TABLE aut.clause ADD COLUMN changed_by uuid;
ALTER TABLE aut.clause ADD COLUMN changed_at timestamptz;
