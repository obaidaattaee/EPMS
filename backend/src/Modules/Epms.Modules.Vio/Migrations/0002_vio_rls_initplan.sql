-- M16 · Case-team RLS without per-row work.
-- vio.on_team(id) is inlined into each policy, so Postgres re-parsed the caller's comma-separated case list into uuid[] for every row
-- it checked: a lead on ~400 cases paid ~160k uuid casts per query (51 ms for a single count, growing with the square of the case load).
-- vio.team_cases() parses the list once, and every policy calls it (and the other session helpers) through a scalar sub-select, which
-- the planner turns into a one-off InitPlan. Who can see what is unchanged.

CREATE OR REPLACE FUNCTION vio.team_cases() RETURNS uuid[]
LANGUAGE sql STABLE AS $$
    SELECT coalesce(string_to_array(nullif(current_setting('app.vio_cases', true), ''), ',')::uuid[], '{}')
$$;

GRANT EXECUTE ON FUNCTION vio.team_cases() TO epms_app;

DROP POLICY case_read ON vio."case";
DROP POLICY case_update ON vio."case";
CREATE POLICY case_read ON vio."case" FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR id = ANY ((SELECT vio.team_cases())::uuid[]) OR id = (SELECT vio.bound_case())
         OR (reporter_id IS NOT NULL AND reporter_id = (SELECT vio.me()))));
CREATE POLICY case_update ON vio."case" FOR UPDATE USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR id = ANY ((SELECT vio.team_cases())::uuid[]) OR id = (SELECT vio.bound_case())));

DROP POLICY member_read ON vio.case_member;
DROP POLICY member_delete ON vio.case_member;
DROP POLICY member_update ON vio.case_member;
CREATE POLICY member_read ON vio.case_member FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR user_id = (SELECT vio.me()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[])));
CREATE POLICY member_delete ON vio.case_member FOR DELETE USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[])));
CREATE POLICY member_update ON vio.case_member FOR UPDATE USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[])));

DROP POLICY message_read ON vio.message;
DROP POLICY message_update ON vio.message;
CREATE POLICY message_read ON vio.message FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[]) OR case_id = (SELECT vio.bound_case())));
CREATE POLICY message_update ON vio.message FOR UPDATE USING (tenant_id = kernel.current_tenant()
    AND (case_id = ANY ((SELECT vio.team_cases())::uuid[]) OR case_id = (SELECT vio.bound_case())));

DROP POLICY note_read ON vio.note;
DROP POLICY history_read ON vio.status_history;
CREATE POLICY note_read ON vio.note FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[])));
CREATE POLICY history_read ON vio.status_history FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[])));

DROP POLICY evidence_read ON vio.evidence;
CREATE POLICY evidence_read ON vio.evidence FOR SELECT USING (tenant_id = kernel.current_tenant()
    AND ((SELECT vio.system()) OR case_id = ANY ((SELECT vio.team_cases())::uuid[])
         OR (case_id = (SELECT vio.bound_case()) AND uploaded_by_side = 'reporter')));
