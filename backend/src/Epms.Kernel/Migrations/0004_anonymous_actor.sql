-- M16 speak-up: events of an anonymous reporter are audited with actor_type 'anonymous' and no actor, IP or user agent (VIO-02, SDC-22).
ALTER TABLE kernel.audit_event DROP CONSTRAINT audit_event_actor_type_check;
ALTER TABLE kernel.audit_event ADD CONSTRAINT audit_event_actor_type_check
    CHECK (actor_type IN ('user', 'system', 'operator', 'api_client', 'anonymous'));
ALTER TABLE kernel.audit_event ADD CONSTRAINT audit_event_anonymous_untraceable
    CHECK (actor_type <> 'anonymous' OR (actor_id IS NULL AND ip IS NULL AND user_agent IS NULL));
