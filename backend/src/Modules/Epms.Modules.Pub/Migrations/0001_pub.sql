-- Publishing and distribution (M09): audience rules, publications (one in force per document and language, BR-04), audience members with
-- history, pending retirements with a 10-minute undo, and public links (PUB-07).
CREATE SCHEMA IF NOT EXISTS pub;
GRANT USAGE ON SCHEMA pub TO epms_app;

CREATE TABLE pub.audience_rule (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    rules       jsonb NOT NULL,
    dynamic     boolean NOT NULL,
    created_by  uuid,
    created_at  timestamptz NOT NULL
);

CREATE TABLE pub.publication (
    id                         uuid PRIMARY KEY,
    tenant_id                  uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id                uuid NOT NULL,
    version_id                 uuid NOT NULL,
    version_label              text NOT NULL,
    change_class               text NOT NULL,
    languages                  text[] NOT NULL,
    status                     text NOT NULL CHECK (status IN ('scheduled', 'published', 'superseded', 'retired', 'withdrawn', 'cancelled')),
    effective_at               timestamptz NOT NULL,
    published_at               timestamptz,
    published_by               uuid,
    requested_by               uuid,
    requested_at               timestamptz NOT NULL,
    audience_rule_id           uuid NOT NULL REFERENCES pub.audience_rule(id),
    audience_count_at_publish  int NOT NULL DEFAULT 0,
    silent                     boolean NOT NULL DEFAULT false,
    attestation_required       boolean NOT NULL DEFAULT false,
    attestation_due_days       int NOT NULL DEFAULT 14 CHECK (attestation_due_days BETWEEN 1 AND 365),
    frequency                  text NOT NULL DEFAULT 'each_major' CHECK (frequency IN ('once', 'each_major', 'every_n_months')),
    frequency_months           int CHECK (frequency_months IS NULL OR frequency_months BETWEEN 1 AND 60),
    read_proof                 jsonb NOT NULL DEFAULT '{}',
    quiz_required              boolean NOT NULL DEFAULT false,
    campaign_id                uuid,
    master_only_banner         boolean NOT NULL DEFAULT false,
    external_visible           boolean NOT NULL DEFAULT false,
    public                     boolean NOT NULL DEFAULT false,
    materialising              boolean NOT NULL DEFAULT false,
    materialised_count         int NOT NULL DEFAULT 0,
    notified_at                timestamptz,
    ended_at                   timestamptz,
    version                    bigint NOT NULL DEFAULT 1
);
CREATE INDEX publication_document ON pub.publication (tenant_id, document_id, status);
CREATE INDEX publication_due ON pub.publication (tenant_id, effective_at) WHERE status = 'scheduled';
-- An approved version has at most one live (scheduled or published) publication.
CREATE UNIQUE INDEX publication_version_live ON pub.publication (version_id) WHERE status IN ('scheduled', 'published');

-- BR-04: one published version per document and language, enforced by the database even under concurrent publishes.
CREATE TABLE pub.publication_language (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    publication_id uuid NOT NULL REFERENCES pub.publication(id),
    document_id    uuid NOT NULL,
    language       text NOT NULL,
    status         text NOT NULL,
    PRIMARY KEY (publication_id, language)
);
CREATE UNIQUE INDEX publication_language_one_published ON pub.publication_language (document_id, language) WHERE status = 'published';

-- Settings never change after publish: a change needs a new publication (re-publish).
CREATE FUNCTION pub.publication_settings_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status <> 'scheduled' AND (
        NEW.audience_rule_id IS DISTINCT FROM OLD.audience_rule_id OR NEW.silent IS DISTINCT FROM OLD.silent OR
        NEW.attestation_required IS DISTINCT FROM OLD.attestation_required OR NEW.attestation_due_days IS DISTINCT FROM OLD.attestation_due_days OR
        NEW.frequency IS DISTINCT FROM OLD.frequency OR NEW.frequency_months IS DISTINCT FROM OLD.frequency_months OR
        NEW.read_proof IS DISTINCT FROM OLD.read_proof OR NEW.quiz_required IS DISTINCT FROM OLD.quiz_required OR
        NEW.campaign_id IS DISTINCT FROM OLD.campaign_id OR NEW.version_id IS DISTINCT FROM OLD.version_id OR NEW.languages IS DISTINCT FROM OLD.languages) THEN
        RAISE EXCEPTION 'publication settings are immutable after publish' USING ERRCODE = '42501';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER publication_settings_immutable BEFORE UPDATE ON pub.publication FOR EACH ROW EXECUTE FUNCTION pub.publication_settings_immutable();

CREATE TABLE pub.audience_member (
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    publication_id uuid NOT NULL REFERENCES pub.publication(id),
    user_id        uuid NOT NULL,
    added_at       timestamptz NOT NULL,
    removed_at     timestamptz,
    reason         text NOT NULL CHECK (reason IN ('initial', 'joiner', 'mover', 'leaver', 'rule_change')),
    removed_reason text CHECK (removed_reason IS NULL OR removed_reason IN ('mover', 'leaver', 'rule_change', 'retired'))
);
-- One open membership per person and publication; history rows keep their removed_at.
CREATE UNIQUE INDEX audience_member_open ON pub.audience_member (publication_id, user_id) WHERE removed_at IS NULL;
CREATE INDEX audience_member_user ON pub.audience_member (tenant_id, user_id) WHERE removed_at IS NULL;
CREATE INDEX audience_member_pub ON pub.audience_member (publication_id, user_id);

CREATE TABLE pub.retirement (
    id             uuid PRIMARY KEY,
    tenant_id      uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id    uuid NOT NULL,
    publication_id uuid REFERENCES pub.publication(id),
    version_id     uuid NOT NULL,
    kind           text NOT NULL CHECK (kind IN ('retire', 'withdraw')),
    reason         text NOT NULL,
    effective_on   date NOT NULL,
    requested_by   uuid,
    requested_at   timestamptz NOT NULL,
    undo_until     timestamptz NOT NULL,
    undone_at      timestamptz,
    committed_at   timestamptz,
    retired_at     timestamptz,
    affected       int NOT NULL DEFAULT 0
);
-- A document has at most one retirement in progress (pending, or committed and waiting for its effective date).
CREATE UNIQUE INDEX retirement_open ON pub.retirement (document_id) WHERE undone_at IS NULL AND retired_at IS NULL;

CREATE TABLE pub.public_link (
    id          uuid PRIMARY KEY,
    tenant_id   uuid NOT NULL REFERENCES kernel.tenant(id),
    document_id uuid NOT NULL,
    slug        text NOT NULL,
    enabled     boolean NOT NULL DEFAULT true,
    created_by  uuid,
    created_at  timestamptz NOT NULL
);
CREATE UNIQUE INDEX public_link_slug ON pub.public_link (tenant_id, slug);
CREATE UNIQUE INDEX public_link_document ON pub.public_link (document_id);

DO $$
DECLARE t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['audience_rule', 'publication', 'publication_language', 'audience_member', 'retirement', 'public_link'] LOOP
        EXECUTE format('ALTER TABLE pub.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE pub.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format('CREATE POLICY tenant_isolation ON pub.%I USING (tenant_id = kernel.current_tenant()) WITH CHECK (tenant_id = kernel.current_tenant())', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON pub.%I TO epms_app', t);
    END LOOP;
END $$;
