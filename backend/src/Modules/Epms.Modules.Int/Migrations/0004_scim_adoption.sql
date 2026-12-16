-- M20 security review: adopting an existing EPMS person into SCIM is an explicit, per-token admin opt-in (default off), and only for
-- identity-provider accounts without administrative permissions. SCIM groups bind only to EPMS groups SCIM created (int.scim_group.epms_group_id).
ALTER TABLE int.scim_token ADD COLUMN IF NOT EXISTS allow_adoption boolean NOT NULL DEFAULT false;
CREATE UNIQUE INDEX IF NOT EXISTS scim_group_epms_group ON int.scim_group (tenant_id, epms_group_id) WHERE epms_group_id IS NOT NULL;
