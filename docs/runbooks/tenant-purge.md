# Runbook: tenant termination, purge and manual purge verification (TEN-08)

Owner: platform operations. Applies to Shared and Dedicated SaaS; on-prem when the operator console is enabled (SDC-16).

## 1. How the pipeline runs
1. **Start**: an operator with `platform.tenants.manage` types the tenant name exactly (case included) in Tenant › Terminate.
   The tenant becomes `terminating`: users get the suspended page, the API answers `403 tenant_suspended`, recurring jobs stop.
2. **Export** (`TenantExportJob`, in the tenant's scope): every table with a `tenant_id` the app role can read, as JSON lines
   (`data/<schema>.<table>.jsonl`), the original files (`files/<id>/<name>`), module contributions (`modules/<module>/…`) and
   `manifest.json` with a SHA-256 per entry. The ZIP is malware-scanned and stored in the platform store
   (`platform/terminations/<tenant id>/export-<timestamp>.zip`). The SHA-256 of the ZIP is recorded on `ten.termination.export_sha256`.
   Download: Tenant › Terminate › Full export (audited `tenant.export_downloaded`).
3. **Retention window**: `Epms:Ten:RetentionDays` (default 30; 0 in development and the demo). `purge_after` = export time + window.
4. **Purge** (`TenantPurgeJob`): refused while any document is under legal hold (REV-05) — status `blocked`, "Blocked by legal hold".
   Otherwise `ten.purge_tenant(<id>)` deletes every row with that `tenant_id` in every schema except the platform records
   (`ten.tenant_profile`, `ten.termination`, `ten.platform_audit_event`, `ten.region_migration_request`, `ten.provisioning_step`),
   sets `kernel.tenant.status = 'purged'`, then the job deletes the stored files, the search indices `<prefix>-<tenant id>-*` and the
   cache keys `t:<tenant id>:*`. The tenant key rows (`kernel.tenant_key`) go with the purge: anything encrypted with them is unreadable
   (crypto-shredding). In production with KMS/OpenBao, also schedule deletion of the tenant's KMS key (see §4).
5. **Certificate**: a PDF in the platform store (`platform/terminations/<tenant id>/deletion-certificate.pdf`) with tenant, dates,
   scope, the export SHA-256, the operator and a signature (SHA-256 over tenant id, subdomain, purge time, export hash and row count).

The function refuses to run unless: operator plane, tenant `terminating`, export recorded, retention passed, no legal hold.

## 2. Database prerequisite
`ten.purge_tenant` runs as the schema owner (`epms_migrator`). It sets `session_replication_role = replica` so immutability triggers
(audit chain, frozen quizzes, attestations…) don't stop the purge. Grant once, as a superuser:

```sql
GRANT SET ON PARAMETER session_replication_role TO epms_migrator;
```
Local and CI databases get it from `migrate` (bootstrap). Without the grant the function falls back to `ALTER TABLE … DISABLE TRIGGER USER`
inside the purge transaction, which locks each tenant table exclusively until the purge commits — run it in a quiet hour.

## 3. Manual purge verification
Run as a read-only superuser on the primary, with `TID` = the tenant id:

```sql
-- every table that has tenant_id, except the platform records kept on purpose
SELECT format('SELECT %L AS t, count(*) FROM %I.%I WHERE tenant_id = %L', n.nspname || '.' || c.relname, n.nspname, c.relname, :'TID')
FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
WHERE c.relkind IN ('r','p') AND NOT c.relispartition AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'hangfire%'
  AND n.nspname || '.' || c.relname NOT IN ('ten.tenant_profile','ten.termination','ten.platform_audit_event','ten.region_migration_request','ten.provisioning_step')
\gexec
```
Every count must be 0. Then:
- Object store: `aws s3 ls s3://<bucket>/t/<TID>/ --recursive` returns nothing.
- Search: `GET /_cat/indices/<prefix>-<TID without dashes>-*` returns nothing.
- Cache: `valkey-cli --scan --pattern 't:<TID>:*'` returns nothing.
- `SELECT status FROM kernel.tenant WHERE id = :'TID'` is `purged`; `ten.termination.certificate_key` is set.
- Platform audit has `tenant.termination_started`, `tenant.export_completed`, `tenant.purged` for the tenant, and the chain verifies
  (`PlatformAudit.VerifyAsync`).
- RLS is forced again on every tenant table (`relforcerowsecurity = true`).

The automated version of these checks is `TenTests.Termination_exports_purges_everything_and_issues_a_certificate`.

## 4. Production notes
- KMS/OpenBao: the per-tenant key reference is `ten.tenant_profile.kms_key_ref` (`<region>:<key id>`). Schedule the key's destruction in the
  regional KMS after the certificate is issued; record the KMS deletion id in the ticket.
- Backups: purged data stays in encrypted backups until they age out (backup retention, NFR-REC-01); the certificate states the purge
  of live systems. Restores of a purged tenant are refused by policy.
- Legal hold release: release holds in the tenant (Records › Legal holds) before termination, or the purge stays `blocked`.
