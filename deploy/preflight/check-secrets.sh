#!/bin/sh
# Production preflight (compose.prod.yaml): refuse to start with a missing, short or well-known development secret.
# The development values in .env.example are public, so production must never run with them.
fail=0
for name in POSTGRES_SUPERUSER_PASSWORD EPMS_MIGRATOR_PASSWORD EPMS_APP_PASSWORD EPMS_RESOLVER_PASSWORD \
            S3_ACCESS_KEY S3_SECRET_KEY KEYCLOAK_ADMIN_PASSWORD KEYCLOAK_DB_PASSWORD KEYCLOAK_BFF_SECRET \
            KEYCLOAK_ADMIN_CLIENT_SECRET EPMS_MASTER_KEY EPMS_URL_SIGNING_KEY EPMS_COLLAB_SECRET EPMS_INTERNAL_KEY; do
  eval "value=\${$name:-}"
  decoded=$(printf '%s' "$value" | base64 -d 2>/dev/null | head -c 8)
  reason=""
  if [ -z "$value" ]; then reason="is empty"
  elif [ "${#value}" -lt 16 ]; then reason="is shorter than 16 characters"
  else
    case "$value" in dev-*|epms-dev*) reason="is a development value from .env.example" ;; esac
    case "$decoded" in dev-*) reason="is a development key from .env.example" ;; esac
  fi
  if [ -n "$reason" ]; then echo "preflight: $name $reason; generate a new one (scripts/new-secrets.sh)"; fail=1; fi
done
for name in EPMS_MASTER_KEY EPMS_URL_SIGNING_KEY EPMS_COLLAB_SECRET; do
  eval "value=\${$name:-}"
  bytes=$(printf '%s' "$value" | base64 -d 2>/dev/null | wc -c)
  if [ -n "$value" ] && [ "$bytes" -lt 32 ]; then echo "preflight: $name must be base64 of 32 random bytes (openssl rand -base64 32)"; fail=1; fi
done
[ "$fail" -eq 0 ] && echo "preflight: secrets OK"
exit "$fail"
