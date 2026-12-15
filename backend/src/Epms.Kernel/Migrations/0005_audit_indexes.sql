-- M18 audit explorer (AUD-03, M18-US-01 performance): newest-first search by time, action, actor and object within a tenant.
-- Rows stay append-only (the immutability triggers of 0001 are unchanged); these are plain secondary indexes.
CREATE INDEX IF NOT EXISTS audit_event_tenant_at ON kernel.audit_event (tenant_id, at DESC, seq DESC);
CREATE INDEX IF NOT EXISTS audit_event_tenant_action_at ON kernel.audit_event (tenant_id, action, at DESC);
CREATE INDEX IF NOT EXISTS audit_event_tenant_actor_at ON kernel.audit_event (tenant_id, actor_id, at DESC);
CREATE INDEX IF NOT EXISTS audit_event_tenant_object ON kernel.audit_event (tenant_id, object_type, object_id);
