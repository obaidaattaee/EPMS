-- Integrations and public API (M20): connectors, outbound proxy, OAuth API clients, signed webhooks with retries, SCIM tokens and
-- resources, HR sync (source, runs, items, snapshot), directory connectors, chat links, ITSM tickets, LMS links and the LTI key,
-- and the SIEM / BI feeds. Secrets are never stored in clear: connector, webhook and HR credentials are encrypted with the tenant DEK
-- (the vault substitute, D-M20-3); API client secrets and SCIM tokens are kept only as SHA-256 hashes plus their last 4 characters.
CREATE SCHEMA IF NOT EXISTS int;
GRANT USAGE ON SCHEMA int TO epms_app;

CREATE TABLE int.connector (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    kind          text NOT NULL CHECK (kind IN ('teams', 'slack', 'sharepoint', 'gdrive', 'servicenow', 'jira', 'lms_lti', 'docusign',
                                                'siem_syslog', 'siem_webhook', 'bi_feed', 'grc')),
    status        text NOT NULL CHECK (status IN ('not_connected', 'connected', 'error', 'disabled')),
    config        jsonb NOT NULL DEFAULT '{}',
    secret_enc    bytea,
    secrets_set   text[] NOT NULL DEFAULT '{}',
    last_ok_at    timestamptz,
    last_error    text CHECK (last_error IS NULL OR length(last_error) <= 500),
    created_by    uuid,
    created_at    timestamptz NOT NULL,
    updated_at    timestamptz NOT NULL,
    version       bigint NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX connector_kind ON int.connector (tenant_id, kind);

-- COM-03: outbound proxy and allow-list (on-prem). One row per tenant.
CREATE TABLE int.proxy_setting (
    tenant_id    uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    proxy_url    text,
    allow_list   text[] NOT NULL DEFAULT '{}',
    no_proxy     text[] NOT NULL DEFAULT '{}',
    updated_at   timestamptz NOT NULL,
    updated_by   uuid
);

-- API-02: OAuth 2.0 clients. The secret is shown once; only its SHA-256 and last 4 characters are kept. Rotation bumps the generation,
-- which invalidates every token issued for an older one.
CREATE TABLE int.api_client (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    name               text NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    client_id          text NOT NULL,
    secret_hash        bytea NOT NULL,
    secret_last4       text NOT NULL,
    secret_generation  int NOT NULL DEFAULT 1,
    scopes             text[] NOT NULL,
    redirect_uris      text[] NOT NULL DEFAULT '{}',
    created_by         uuid,
    created_at         timestamptz NOT NULL,
    rotated_at         timestamptz,
    revoked_at         timestamptz,
    last_used_at       timestamptz
);
CREATE UNIQUE INDEX api_client_client_id ON int.api_client (tenant_id, client_id);

-- Calls per client per day (the "Calls (30 d)" column); written in batches from the token guard.
CREATE TABLE int.api_client_usage (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    client_id   uuid NOT NULL REFERENCES int.api_client(id),
    day         date NOT NULL,
    calls       bigint NOT NULL,
    PRIMARY KEY (tenant_id, client_id, day)
);

-- API-06: webhook subscriptions (HTTPS only; SSRF-guarded) with an HMAC secret encrypted with the tenant DEK.
CREATE TABLE int.webhook_subscription (
    id           uuid PRIMARY KEY,
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    url          text NOT NULL CHECK (length(url) <= 2000),
    events       text[] NOT NULL CHECK (cardinality(events) > 0),
    secret_enc   bytea NOT NULL,
    active       boolean NOT NULL DEFAULT true,
    created_by   uuid,
    created_at   timestamptz NOT NULL,
    updated_at   timestamptz NOT NULL,
    deleted_at   timestamptz
);
CREATE INDEX webhook_subscription_active ON int.webhook_subscription (tenant_id) WHERE active AND deleted_at IS NULL;

-- One delivery per subscription and event (SDC-07: a redelivered event never makes a second row). Replays reuse the row with a new attempt
-- number and the same event id.
CREATE TABLE int.webhook_delivery (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    subscription_id    uuid NOT NULL REFERENCES int.webhook_subscription(id),
    event_id           uuid NOT NULL,
    event_type         text NOT NULL,
    occurred_at        timestamptz NOT NULL,
    payload            jsonb NOT NULL,
    payload_hash       bytea NOT NULL,
    attempt            int NOT NULL DEFAULT 0,
    status             text NOT NULL CHECK (status IN ('pending', 'delivered', 'failed', 'dead')),
    http_status        int,
    latency_ms         int,
    next_attempt_at    timestamptz,
    window_started_at  timestamptz NOT NULL,
    last_error         text CHECK (last_error IS NULL OR length(last_error) <= 500),
    created_at         timestamptz NOT NULL,
    delivered_at       timestamptz,
    updated_at         timestamptz NOT NULL
);
CREATE UNIQUE INDEX webhook_delivery_event ON int.webhook_delivery (subscription_id, event_id);
CREATE INDEX webhook_delivery_due ON int.webhook_delivery (tenant_id, next_attempt_at) WHERE status IN ('pending', 'failed');
CREATE INDEX webhook_delivery_list ON int.webhook_delivery (tenant_id, subscription_id, created_at DESC);

CREATE TABLE int.webhook_attempt (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    delivery_id   uuid NOT NULL REFERENCES int.webhook_delivery(id),
    attempt       int NOT NULL,
    at            timestamptz NOT NULL,
    http_status   int,
    latency_ms    int,
    error         text CHECK (error IS NULL OR length(error) <= 500)
);
CREATE INDEX webhook_attempt_delivery ON int.webhook_attempt (delivery_id, attempt);
CREATE INDEX webhook_attempt_day ON int.webhook_attempt (tenant_id, at);

-- IAM-03 / INT-01: tenant-scoped SCIM bearer tokens (shown once, hash only).
CREATE TABLE int.scim_token (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    name          text NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    hash          bytea NOT NULL,
    last4         text NOT NULL,
    created_by    uuid,
    created_at    timestamptz NOT NULL,
    expires_at    timestamptz,
    revoked_at    timestamptz,
    last_used_at  timestamptz
);
CREATE UNIQUE INDEX scim_token_hash ON int.scim_token (hash);

-- SCIM resources: the IdP's ids and names for EPMS users and groups.
CREATE TABLE int.scim_user (
    tenant_id    uuid NOT NULL REFERENCES kernel.tenant(id),
    user_id      uuid NOT NULL,
    user_name    text NOT NULL,
    external_id  text,
    created_at   timestamptz NOT NULL,
    updated_at   timestamptz NOT NULL,
    version      bigint NOT NULL DEFAULT 1,
    PRIMARY KEY (tenant_id, user_id)
);
CREATE UNIQUE INDEX scim_user_name ON int.scim_user (tenant_id, lower(user_name));

CREATE TABLE int.scim_group (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    display_name     text NOT NULL,
    external_id      text,
    epms_group_id    uuid,
    members          uuid[] NOT NULL DEFAULT '{}',
    created_at       timestamptz NOT NULL,
    updated_at       timestamptz NOT NULL,
    version          bigint NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX scim_group_name ON int.scim_group (tenant_id, lower(display_name));

-- ADM-02 / INT-02: HR source (one per tenant), runs, items and the last snapshot per employee number (joiner/mover/leaver detection).
CREATE TABLE int.hr_source (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    kind                  text NOT NULL CHECK (kind IN ('api', 'scim', 'sftp_csv')),
    vendor                text NOT NULL DEFAULT '',
    schedule_cron         text NOT NULL DEFAULT '0 6 * * *',
    mapping               jsonb NOT NULL DEFAULT '{}',
    config                jsonb NOT NULL DEFAULT '{}',
    secret_enc            bytea,
    secrets_set           text[] NOT NULL DEFAULT '{}',
    enabled               boolean NOT NULL DEFAULT true,
    safety_threshold_pct  numeric(5,2) NOT NULL DEFAULT 10 CHECK (safety_threshold_pct > 0 AND safety_threshold_pct <= 100),
    created_at            timestamptz NOT NULL,
    updated_at            timestamptz NOT NULL,
    updated_by            uuid
);
CREATE UNIQUE INDEX hr_source_one ON int.hr_source (tenant_id);

CREATE TABLE int.hr_sync_run (
    id             uuid PRIMARY KEY,
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    source_id      uuid REFERENCES int.hr_source(id),
    trigger        text NOT NULL CHECK (trigger IN ('schedule', 'manual', 'upload')),
    source_label   text NOT NULL DEFAULT '',
    file_id        uuid,
    started_at     timestamptz NOT NULL,
    finished_at    timestamptz,
    status         text NOT NULL CHECK (status IN ('running', 'success', 'partial', 'failed', 'awaiting_confirmation')),
    records        int NOT NULL DEFAULT 0,
    joiners        int NOT NULL DEFAULT 0,
    movers         int NOT NULL DEFAULT 0,
    leavers        int NOT NULL DEFAULT 0,
    warnings       int NOT NULL DEFAULT 0,
    errors         int NOT NULL DEFAULT 0,
    error_code     text,
    started_by     uuid,
    confirmed_by   uuid,
    confirmed_at   timestamptz
);
CREATE INDEX hr_sync_run_recent ON int.hr_sync_run (tenant_id, started_at DESC);
-- One running (or held) run per tenant.
CREATE UNIQUE INDEX hr_sync_run_one_open ON int.hr_sync_run (tenant_id) WHERE status IN ('running', 'awaiting_confirmation');

CREATE TABLE int.hr_sync_item (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    run_id           uuid NOT NULL REFERENCES int.hr_sync_run(id),
    seq              int NOT NULL,
    employee_no      text NOT NULL,
    name             text,
    user_id          uuid,
    event            text NOT NULL CHECK (event IN ('join', 'move', 'leave', 'update', 'noop')),
    record           jsonb NOT NULL DEFAULT '{}',
    diff             jsonb NOT NULL DEFAULT '{}',
    effect_key       text NOT NULL,
    effect_params    jsonb NOT NULL DEFAULT '{}',
    status           text NOT NULL CHECK (status IN ('pending', 'success', 'failed', 'overridden', 'skipped')),
    error_code       text,
    override_by      uuid,
    override_at      timestamptz,
    override_values  jsonb,
    created_at       timestamptz NOT NULL
);
CREATE INDEX hr_sync_item_run ON int.hr_sync_item (run_id, seq);
CREATE INDEX hr_sync_item_log ON int.hr_sync_item (tenant_id, created_at DESC) WHERE event <> 'noop';

CREATE TABLE int.hr_snapshot (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    employee_no   text NOT NULL,
    record        jsonb NOT NULL,
    hash          bytea NOT NULL,
    user_id       uuid,
    active        boolean NOT NULL,
    updated_at    timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, employee_no)
);

-- Directory connectors (LDAP/AD, Entra ID, Okta, Google Workspace): settings, runs and the members last seen per connector.
CREATE TABLE int.directory_connector (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    kind          text NOT NULL CHECK (kind IN ('ldap', 'entra', 'okta', 'google')),
    name          text NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    status        text NOT NULL CHECK (status IN ('not_connected', 'connected', 'error', 'disabled')),
    config        jsonb NOT NULL DEFAULT '{}',
    secret_enc    bytea,
    secrets_set   text[] NOT NULL DEFAULT '{}',
    mapping       jsonb NOT NULL DEFAULT '{}',
    rules         jsonb NOT NULL DEFAULT '{}',
    schedule      jsonb NOT NULL DEFAULT '{"mode":"manual"}',
    federation    boolean NOT NULL DEFAULT false,
    delta_cursor  text,
    last_sync_at  timestamptz,
    last_error    text CHECK (last_error IS NULL OR length(last_error) <= 500),
    created_by    uuid,
    created_at    timestamptz NOT NULL,
    updated_at    timestamptz NOT NULL
);
CREATE UNIQUE INDEX directory_connector_kind ON int.directory_connector (tenant_id, kind);

CREATE TABLE int.directory_run (
    id             uuid PRIMARY KEY,
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    connector_id   uuid NOT NULL REFERENCES int.directory_connector(id),
    trigger        text NOT NULL CHECK (trigger IN ('schedule', 'manual')),
    dry_run        boolean NOT NULL,
    started_at     timestamptz NOT NULL,
    finished_at    timestamptz,
    status         text NOT NULL CHECK (status IN ('running', 'success', 'partial', 'failed')),
    created        int NOT NULL DEFAULT 0,
    updated        int NOT NULL DEFAULT 0,
    deactivated    int NOT NULL DEFAULT 0,
    errors         int NOT NULL DEFAULT 0,
    details        jsonb NOT NULL DEFAULT '{}',
    started_by     uuid
);
CREATE INDEX directory_run_recent ON int.directory_run (connector_id, started_at DESC);

CREATE TABLE int.directory_member (
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    connector_id  uuid NOT NULL REFERENCES int.directory_connector(id),
    external_id   text NOT NULL,
    user_id       uuid,
    email         text NOT NULL,
    hash          bytea NOT NULL,
    in_scope      boolean NOT NULL,
    updated_at    timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, connector_id, external_id)
);

-- INT-04: a chat identity linked to an EPMS user through an OAuth-verified link, with the conversation reference used to message them.
CREATE TABLE int.chat_link (
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    platform           text NOT NULL CHECK (platform IN ('teams', 'slack')),
    external_user_id   text NOT NULL,
    user_id            uuid NOT NULL,
    external_team_id   text,
    conversation_ref   jsonb NOT NULL DEFAULT '{}',
    linked_at          timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, platform, external_user_id)
);
CREATE UNIQUE INDEX chat_link_user ON int.chat_link (tenant_id, platform, user_id);

-- Cards sent to chat, so an action can update the card in place and a replayed action is answered from the stored result.
CREATE TABLE int.chat_message (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL REFERENCES kernel.tenant(id),
    platform              text NOT NULL CHECK (platform IN ('teams', 'slack')),
    user_id               uuid NOT NULL,
    notification_delivery uuid,
    object_type           text NOT NULL,
    object_id             text NOT NULL,
    external_message_id   text,
    conversation_ref      jsonb NOT NULL DEFAULT '{}',
    status                text NOT NULL CHECK (status IN ('sent', 'acted', 'failed')),
    result                text,
    created_at            timestamptz NOT NULL,
    updated_at            timestamptz NOT NULL
);
CREATE UNIQUE INDEX chat_message_delivery ON int.chat_message (tenant_id, platform, notification_delivery) WHERE notification_delivery IS NOT NULL;

-- INT-09: tickets in ServiceNow / Jira for exceptions and violation cases.
CREATE TABLE int.external_ticket (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL REFERENCES kernel.tenant(id),
    system           text NOT NULL CHECK (system IN ('servicenow', 'jira')),
    external_id      text,
    url              text,
    object_type      text NOT NULL CHECK (object_type IN ('exception', 'case')),
    object_id        uuid NOT NULL,
    status           text NOT NULL,
    last_error       text,
    last_synced_at   timestamptz,
    created_at       timestamptz NOT NULL
);
CREATE UNIQUE INDEX external_ticket_object ON int.external_ticket (tenant_id, system, object_type, object_id);
CREATE INDEX external_ticket_external ON int.external_ticket (tenant_id, system, external_id);

-- INT-07: LTI 1.3 course per document, and the tenant's platform signing key (private key encrypted with the tenant DEK).
CREATE TABLE int.lms_link (
    tenant_id          uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id        uuid NOT NULL,
    course_ref         text NOT NULL CHECK (length(course_ref) BETWEEN 1 AND 200),
    lti_deployment_id  text,
    launch_url         text NOT NULL,
    updated_at         timestamptz NOT NULL,
    updated_by         uuid,
    PRIMARY KEY (tenant_id, document_id)
);

CREATE TABLE int.lti_key (
    tenant_id        uuid PRIMARY KEY REFERENCES kernel.tenant(id),
    kid              text NOT NULL,
    private_key_enc  bytea NOT NULL,
    public_jwk       jsonb NOT NULL,
    created_at       timestamptz NOT NULL
);

-- INT-10 / INT-11: feed runs (SIEM streaming, BI) and the SIEM cursor on the audit chain.
CREATE TABLE int.feed_run (
    id            uuid PRIMARY KEY,
    tenant_id     uuid NOT NULL REFERENCES kernel.tenant(id),
    feed          text NOT NULL CHECK (feed IN ('bi', 'siem')),
    started_at    timestamptz NOT NULL,
    finished_at   timestamptz,
    rows          int NOT NULL DEFAULT 0,
    status        text NOT NULL CHECK (status IN ('running', 'success', 'failed')),
    target        text NOT NULL DEFAULT '',
    cursor_from   bigint,
    cursor_to     bigint,
    error         text CHECK (error IS NULL OR length(error) <= 500)
);
CREATE INDEX feed_run_recent ON int.feed_run (tenant_id, feed, started_at DESC);

CREATE TABLE int.feed_cursor (
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    feed        text NOT NULL,
    position    bigint NOT NULL,
    updated_at  timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, feed)
);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['connector', 'proxy_setting', 'api_client', 'api_client_usage', 'webhook_subscription', 'webhook_delivery',
        'webhook_attempt', 'scim_token', 'scim_user', 'scim_group', 'hr_source', 'hr_sync_run', 'hr_sync_item', 'hr_snapshot',
        'directory_connector', 'directory_run', 'directory_member', 'chat_link', 'chat_message', 'external_ticket', 'lms_link', 'lti_key',
        'feed_run', 'feed_cursor'] LOOP
        EXECUTE format('ALTER TABLE int.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE int.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON int.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
    END LOOP;
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON int.connector, int.proxy_setting, int.webhook_subscription, int.scim_user, int.scim_group,
    int.hr_source, int.hr_snapshot, int.directory_connector, int.directory_member, int.chat_link, int.lms_link, int.feed_cursor TO epms_app;
GRANT SELECT, INSERT, UPDATE ON int.api_client, int.api_client_usage, int.webhook_delivery, int.scim_token, int.hr_sync_run, int.hr_sync_item,
    int.directory_run, int.chat_message, int.external_ticket, int.lti_key, int.feed_run TO epms_app;
-- Attempts are an append-only log.
GRANT SELECT, INSERT ON int.webhook_attempt TO epms_app;
