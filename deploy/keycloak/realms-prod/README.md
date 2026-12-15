# Production realm

`epms-realm.json` is the realm imported by `compose.prod.yaml` on the first start (Keycloak skips the import once the
realm exists). It is the development realm without the dev accounts, the `okta-test` identity provider and the
`localhost` URLs. Secrets and addresses are Keycloak import placeholders resolved from the environment (`.env`):

| Placeholder | Meaning |
|---|---|
| `KEYCLOAK_BFF_SECRET`, `KEYCLOAK_ADMIN_CLIENT_SECRET` | client secrets, the same values the API reads |
| `EPMS_FIRST_TENANT`, `EPMS_BASE_DOMAIN` | the sign-in redirect `https://<tenant>.<domain>/bff/callback` |
| `SMTP_HOST`, `SMTP_PORT`, `SMTP_FROM`, `SMTP_USER`, `SMTP_PASSWORD` (`SMTP_FROM_NAME`, `SMTP_STARTTLS`) | invitation and password e-mails |

Each further tenant needs its own redirect URIs on the `epms-bff` client (Keycloak doesn't allow a wildcard host) until
tenant onboarding (M19) adds them. Keep this file in step with `../realms/epms-realm.json` when realm settings change.
