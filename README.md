# EPMS

Enterprise Policy Management System: a bilingual (English / Arabic), multi-tenant platform for authoring, approving, publishing, attesting and mapping policies.

.NET 10 modular monolith (PostgreSQL with row-level security, OpenSearch, Valkey, S3 storage, Keycloak) and a React 19 + Vite web app. Build status per module: [`PROGRESS.md`](PROGRESS.md).

| Path | Contents |
|---|---|
| [`compose.yaml`](compose.yaml) | Full development stack |
| [`compose.prod.yaml`](compose.prod.yaml) | Single-host production stack (Kubernetes: [`deploy/helm`](deploy/helm)) |
| [`.env.example`](.env.example) | Settings for both stacks: copy to `.env` |
| [`backend/`](backend/README.md) | API, worker and modules (.NET 10) |
| [`apps/`](apps) | `web` (React SPA), `collab` (co-authoring server), `operator` |
| [`packages/`](packages) | Shared UI, i18n (EN/AR), API client, editor, permissions |
| [`deploy/`](deploy) | Keycloak realms and theme, Grafana dashboards, Helm chart, k6 load tests |
| [`docs/`](docs/README.md) | SRS, architecture (SDC rules), module contracts, design system, decisions |
| [`prompts/`](prompts/README.md) | Work order for each module (M00 to M23) |
| [`qa/`](qa) | QA report and screenshots per module, and the open-gap list [`qa/gap-audit.md`](qa/gap-audit.md) |
| [`mockup/`](mockup/index.html) | The clickable HTML mockup the UI is ported from |

## Development

```bash
cp .env.example .env
docker compose up -d                  # core: postgres, valkey, seaweedfs, keycloak, migrate, api, worker, collab, web
docker compose --profile full up -d   # everything (about 8 GB of Docker memory)
```

`compose.yaml` runs the app from your source with live reload, so a code change applies without any build: the web app updates in the browser at once (Vite), the API and worker recompile and restart on save (`dotnet watch`), collab restarts (`tsx watch`). Packages and build output stay in Docker volumes; nothing is installed on your machine. The first start installs the packages and compiles the backend (a few minutes); `migrate` then creates the schema and two demo tenants (`nour`, `test-b`). After a lockfile change: `docker compose run --rm node-deps`. If changes aren't picked up, set `EPMS_WATCH_POLL=true` in `.env`. On a small Docker VM (under ~8 GB) set `EPMS_API_ROLE=all` and stop the worker: the API then runs the background jobs as well. Optional parts start with their profile, e.g. `docker compose --profile search --profile mail up -d`:

| Profile | Container | Without it |
|---|---|---|
| `search` | opensearch | Search falls back to titles and IDs in Postgres |
| `antivirus` | clamav | Uploads stay "scanning" and can't be used |
| `docs` | gotenberg | No PDF/Word export or preview |
| `mail` | mailpit | E-mails aren't delivered anywhere |
| `observability` | otel-lgtm | No Grafana |
| `ocr` | tika | (not used yet) |

| URL | |
|---|---|
| http://nour.localhost:5173 | The app (demo tenant `nour`): sign in with a seeded account below |
| http://nour.localhost:8080/docs | API reference |
| http://localhost:8081 | Keycloak admin console (admin / `KEYCLOAK_ADMIN_PASSWORD`) |
| http://localhost:8025 | Mailpit, profile `mail`: every e-mail the stack sends |
| http://localhost:3000 | Grafana, profile `observability`: logs, traces, metrics |

Everyone signs in through Keycloak. Development accounts (password `Dev-Pass-2026!`, development realm only): `abdullah.almutairi@nour.example` (tenant admin), `reem.aldosari@nour.example` (policy admin), `omar.alzahrani@nour.example` (compliance), `noura.alharbi@nour.example` (author), `faisal.alshehri@nour.example` (approver), `khalid.alotaibi@nour.example` (line manager), `sara.alqahtani@nour.example` (employee), `lina.haddad@nour.example` (auditor), `majed.alghamdi@nour.example` (investigator), `john.carter@partner.example` (external). Operator console (http://operator.localhost:5174, `docker compose --profile operator up -d`, realm `epms-operator`, password `Dev-Operator-2026!`, a one-time code is set up at first sign-in): `faris@ops.epms.example` (all platform permissions), `lama@ops.epms.example` (no plan editing), `sami@ops.epms.example` (view, access requests, health). The automated tests sign in with a dev identity switcher instead (`EPMS_DEV_AUTH=true` and `EPMS_DEV_TOOLS=true`, off by default).

`*.localhost` works in browsers without setup; command-line tools need `127.0.0.1 nour.localhost test-b.localhost` in the hosts file.

```bash
docker compose ps                         # status
docker compose logs -f api worker         # backend logs
docker compose restart api                # restart one service (code changes reload by themselves)
docker compose --profile full down       # stop everything (add -v to delete the data and re-seed)
```

## Production (single host)

`compose.prod.yaml` reads the same `.env`, filled with production values:

1. `cp .env.example .env`, replace every secret with the output of `scripts/new-secrets.sh`, and fill in the **Production** section: base domain, first tenant, Keycloak public URL, SMTP. `chmod 600 .env`. The stack refuses to start (`preflight`) while any secret is missing, short, or one of the public development values.
2. Put a TLS reverse proxy in front with a wildcard certificate: `https://*.<EPMS_BASE_DOMAIN>` → `127.0.0.1:8088` (web) and `KEYCLOAK_PUBLIC_URL` → `127.0.0.1:8089` (Keycloak). Forward the `X-Forwarded-*` headers and WebSocket upgrades (`/collab`), and block `/admin` on the public Keycloak hostname: the admin console is served on `http://127.0.0.1:8089` only (reach it through an SSH tunnel).
3. Start it:

```bash
docker compose -f compose.prod.yaml build
docker compose -f compose.prod.yaml up -d
docker compose -f compose.prod.yaml ps
```

Differences from development: no dev sign-in or dev pages, no demo data (`migrate` only), Keycloak in production mode on its own database with the realm from `deploy/keycloak/realms-prod` (no dev accounts), real SMTP instead of Mailpit, only the web and Keycloak ports published (on 127.0.0.1), restart policies and log rotation. Grafana/OTel on the same host: add `--profile observability`, or point `OTEL_EXPORTER_OTLP_ENDPOINT` at your collector.

Before the first production tenant: a CLI or operator console to create tenants is not built yet (G-M01-6, M19), and each further tenant needs its redirect URIs added to the `epms-bff` client in Keycloak.

## Mockup

```bash
python -m http.server 5190 --directory mockup
```

Open http://localhost:5190, pick a persona and explore.
