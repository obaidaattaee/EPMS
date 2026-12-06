-- Notifications (M07): event catalogue, bilingual templates, preferences, in-app items, deliveries, digests and the sender domain.
CREATE SCHEMA IF NOT EXISTS ntf;
GRANT USAGE ON SCHEMA ntf TO epms_app;

-- Platform-wide, upserted from the code catalogue (not tenant-editable, no RLS).
CREATE TABLE ntf.event_type (
    key              text PRIMARY KEY,
    category         text NOT NULL CHECK (category IN ('attestation', 'approval', 'publication', 'exception', 'mention', 'review', 'system')),
    default_channels text[] NOT NULL,
    mandatory        boolean NOT NULL,
    placeholders     jsonb NOT NULL,
    sensitivity      text NOT NULL DEFAULT 'title_only',
    owner_module     text NOT NULL
);
GRANT SELECT, INSERT, UPDATE ON ntf.event_type TO epms_app;

-- Tenant copies of the defaults, one row per saved version (ADM-10: history kept). The newest version is in force.
CREATE TABLE ntf.template (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    event_key   text NOT NULL,                -- a catalogue key (code registry; ntf.event_type mirrors it)
    channel     text NOT NULL CHECK (channel IN ('email', 'inapp', 'teams', 'slack', 'push', 'sms')),
    version     int NOT NULL,
    subject_en  text NOT NULL,
    subject_ar  text NOT NULL,
    body_en     text NOT NULL,
    body_ar     text NOT NULL,
    is_default  boolean NOT NULL DEFAULT false,
    updated_by  uuid,
    updated_at  timestamptz NOT NULL
);
CREATE UNIQUE INDEX template_version ON ntf.template (tenant_id, event_key, channel, version);

CREATE TABLE ntf.preference (
    tenant_id  uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id    uuid NOT NULL,
    category   text NOT NULL,
    channel    text NOT NULL,
    enabled    boolean NOT NULL,
    frequency  text NOT NULL CHECK (frequency IN ('immediate', 'digest')),
    updated_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, user_id, category, channel),
    -- NTF-03: mandatory categories can't be stored off for e-mail or in-app, nor as a digest.
    CONSTRAINT mandatory_on CHECK (NOT (category IN ('attestation', 'approval') AND channel IN ('email', 'inapp') AND (NOT enabled OR frequency <> 'immediate')))
);

CREATE TABLE ntf.notification (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id     uuid NOT NULL,
    event_key   text NOT NULL,
    category    text NOT NULL,
    object_type text,
    object_id   text,
    title_en    text NOT NULL,
    title_ar    text NOT NULL,
    icon        text NOT NULL,
    tone        text NOT NULL,
    deep_link   text NOT NULL,
    read_at     timestamptz,
    created_at  timestamptz NOT NULL,
    dedup_key   text NOT NULL,
    in_app      boolean NOT NULL DEFAULT true,  -- false: the user turned in-app off for this category (not listed)
    data        jsonb NOT NULL DEFAULT '{}'     -- the caller's placeholder values (allowed keys only, never content)
);
CREATE UNIQUE INDEX notification_dedup ON ntf.notification (tenant_id, user_id, dedup_key);
CREATE INDEX notification_inbox ON ntf.notification (tenant_id, user_id, created_at DESC, id DESC);
CREATE INDEX notification_unread ON ntf.notification (tenant_id, user_id) WHERE read_at IS NULL AND in_app;

CREATE TABLE ntf.digest_batch (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id       uuid NOT NULL,
    scheduled_for date NOT NULL,
    sent_at       timestamptz
);
-- One open batch per user and send day (a sent batch can be followed by a new one, e.g. after a forced dev run).
CREATE UNIQUE INDEX digest_batch_day ON ntf.digest_batch (tenant_id, user_id, scheduled_for) WHERE sent_at IS NULL;

-- One row per channel attempt for a notification (retention 13 months).
CREATE TABLE ntf.delivery (
    id                  uuid PRIMARY KEY,
    tenant_id           uuid NOT NULL REFERENCES kernel.tenant(id),
    notification_id     uuid NOT NULL REFERENCES ntf.notification(id) ON DELETE CASCADE,
    user_id             uuid NOT NULL,
    event_key           text NOT NULL,
    channel             text NOT NULL,
    language            text NOT NULL CHECK (language IN ('en', 'ar')),
    status              text NOT NULL CHECK (status IN ('queued', 'sent', 'delivered', 'bounced', 'failed', 'suppressed')),
    frequency           text NOT NULL CHECK (frequency IN ('immediate', 'digest')),
    provider_message_id text,
    attempts            int NOT NULL DEFAULT 0,
    last_error          text,
    digest_batch_id     uuid REFERENCES ntf.digest_batch(id),
    created_at          timestamptz NOT NULL,
    updated_at          timestamptz NOT NULL
);
CREATE UNIQUE INDEX delivery_channel ON ntf.delivery (notification_id, channel);
CREATE INDEX delivery_log ON ntf.delivery (tenant_id, created_at DESC);
CREATE INDEX delivery_provider ON ntf.delivery (provider_message_id) WHERE provider_message_id IS NOT NULL;
CREATE INDEX delivery_digest_pending ON ntf.delivery (tenant_id, user_id) WHERE frequency = 'digest' AND status = 'queued';

CREATE TABLE ntf.sender_domain (
    tenant_id   uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    domain      text NOT NULL,
    spf_ok      boolean NOT NULL DEFAULT false,
    dkim_ok     boolean NOT NULL DEFAULT false,
    verified_at timestamptz,
    checked_at  timestamptz,
    updated_at  timestamptz NOT NULL
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['template', 'preference', 'notification', 'digest_batch', 'delivery', 'sender_domain'] LOOP
        EXECUTE format('ALTER TABLE ntf.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE ntf.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON ntf.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ntf.%I TO epms_app', t);
    END LOOP;
END $$;
