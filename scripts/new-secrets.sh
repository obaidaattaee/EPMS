#!/bin/sh
# Prints a fresh set of production secrets for .env (compose.prod.yaml). Paste them over the development values.
set -eu
pw() { openssl rand -base64 33 | tr -d '/+=' | cut -c1-32; }
key() { openssl rand -base64 32; }
cat <<OUT
POSTGRES_SUPERUSER_PASSWORD=$(pw)
EPMS_MIGRATOR_PASSWORD=$(pw)
EPMS_APP_PASSWORD=$(pw)
EPMS_RESOLVER_PASSWORD=$(pw)
S3_ACCESS_KEY=epms-$(pw | cut -c1-16)
S3_SECRET_KEY=$(pw)
KEYCLOAK_ADMIN_PASSWORD=$(pw)
KEYCLOAK_DB_PASSWORD=$(pw)
KEYCLOAK_BFF_SECRET=$(pw)
KEYCLOAK_ADMIN_CLIENT_SECRET=$(pw)
EPMS_MASTER_KEY=$(key)
EPMS_URL_SIGNING_KEY=$(key)
EPMS_COLLAB_SECRET=$(key)
EPMS_INTERNAL_KEY=$(pw)
OUT
