-- M20 security review: a directory connector writes the members of EPMS groups it created only. A group name already used by another EPMS
-- group (manual, HR, SCIM or another connector) is refused at rule save and at sync.
CREATE TABLE int.directory_group (
    tenant_id       uuid NOT NULL REFERENCES kernel.tenant(id),
    connector_id    uuid NOT NULL REFERENCES int.directory_connector(id),
    group_name      text NOT NULL,
    epms_group_id   uuid NOT NULL,
    created_at      timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, connector_id, group_name)
);
CREATE UNIQUE INDEX directory_group_epms ON int.directory_group (tenant_id, epms_group_id);

ALTER TABLE int.directory_group ENABLE ROW LEVEL SECURITY;
ALTER TABLE int.directory_group FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON int.directory_group USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant());
GRANT SELECT, INSERT, DELETE ON int.directory_group TO epms_app;
-- Deleting a directory connector removes its run history too.
GRANT DELETE ON int.directory_run TO epms_app;
