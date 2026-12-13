// M13 load check (test plan "Load"): `/reviews` list p95 < 500 ms, and the reminder sweep at 5,000 documents per tenant.
//   node qa/M13/load.mjs [documents] [requests] [concurrency]   (dev stack running, fresh seed; Postgres in epms-postgres-1)
// 1. Adds `documents` (default 5,000) published documents to Nour by SQL, cloned from POL-HR-0003, owned round-robin by every author-like
//    person, each with a review schedule spread from 30 days overdue to 13 months out (so the list, KPIs and calendar have real volume).
// 2. Times GET /reviews (the page's first call) and /reviews/kpis + /reviews/calendar for the three all-scope readers and for owners
//    (server-side scope), `requests` times at `concurrency` in flight.
// 3. Times one tenant's reminder + escalation sweep over those documents (dev endpoint, same code as the hourly jobs).
// Writes test data: reseed afterwards (`dotnet run -- seed` on a dropped database), as the QA flow does after load.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const DOCS = Number(process.argv[2] ?? 5000);
const REQ = Number(process.argv[3] ?? 600);
const CONC = Number(process.argv[4] ?? 20);
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };
const fmt = (xs) => `n=${xs.length} p50=${pct(xs, 50).toFixed(0)} ms p95=${pct(xs, 95).toFixed(0)} ms max=${Math.max(...xs).toFixed(0)} ms`;

const tenant = sql(`select id from kernel.tenant where slug = 'nour'`);
const existing = Number(sql(`select count(*) from lib.document where tenant_id = '${tenant}' and code like 'LOAD-%'`));
if (existing < DOCS) {
  console.log(`adding ${DOCS - existing} documents with schedules…`);
  sql(`
    WITH owners AS (
      SELECT id, row_number() OVER (ORDER BY handle) - 1 AS i, count(*) OVER () AS n FROM iam."user"
      WHERE tenant_id = '${tenant}' AND status = 'active' AND handle ~ '^u[0-9]+$'),
    src AS (SELECT * FROM lib.document WHERE tenant_id = '${tenant}' AND code = 'POL-HR-0003'),
    gen AS (SELECT g FROM generate_series(${existing + 1}, ${DOCS}) g),
    ins AS (
      INSERT INTO lib.document (id, tenant_id, code, type_code, title_en, title_ar, category_id, owner_id, department_code, classification, master_language,
        languages, status, review_frequency_months, effective_date, next_review_date, attestation_required, current_published_version_id,
        current_version_label, translation_status, created_at, updated_at)
      SELECT gen_random_uuid(), s.tenant_id, 'LOAD-' || lpad(g::text, 5, '0'), s.type_code, 'Load policy ' || g, 'سياسة حمل ' || g, s.category_id,
        (SELECT id FROM owners WHERE i = g % (SELECT max(n) FROM owners)), s.department_code, s.classification, s.master_language, s.languages,
        'published', 12, current_date - 300, current_date - 30 + (g % 425), false, s.current_published_version_id, s.current_version_label,
        s.translation_status, now(), now()
      FROM gen, src s RETURNING id, tenant_id, next_review_date)
    INSERT INTO rev.review_schedule (tenant_id, document_id, frequency_months, frequency_source, anchor_date, next_review_date, updated_at)
    SELECT tenant_id, id, 12, 'type_default', (next_review_date - interval '12 months')::date, next_review_date, now() FROM ins;`);
}
console.log(`documents with schedules: ${sql(`select count(*) from rev.review_schedule where tenant_id = '${tenant}'`)}`);

async function timed(path, user, method = 'GET') {
  const t = performance.now();
  const r = await fetch(`${BASE}/api/v1${path}`, { method, headers: { 'X-Dev-User': user } });
  const body = await r.json().catch(() => null);
  if (!r.ok) throw new Error(`${path} as ${user}: ${r.status} ${JSON.stringify(body)}`);
  return { ms: performance.now() - t, body };
}
async function pool(n, conc, fn) {
  const out = [];
  let next = 0;
  await Promise.all(Array.from({ length: conc }, async () => { while (next < n) { const i = next++; out.push(await fn(i)); } }));
  return out;
}

const owners = ['u03', 'u12', 'u19', 'u28', 'u02', 'u04'];
// Warm-up (JIT, caches).
for (const u of ['u05', ...owners]) await timed('/reviews', u);

const first = await timed('/reviews', 'u05');
console.log(`Reem's window: ${first.body.total} rows (overdue first, then 120 days)`);
// All-scope readers (Policy Admin, Compliance, Auditor) share the load: the API allows 600 requests per user per minute.
const allScope = ['u05', 'u06', 'u07'];
const admin = (await pool(REQ, CONC, (i) => timed('/reviews', allScope[i % allScope.length]))).map((x) => x.ms);
console.log(`GET /reviews (all-scope readers)   ${fmt(admin)}`);
const own = (await pool(REQ, CONC, (i) => timed('/reviews', owners[i % owners.length]))).map((x) => x.ms);
console.log(`GET /reviews (owners, own scope)   ${fmt(own)}`);
const kpis = (await pool(Math.round(REQ / 3), CONC, (i) => timed('/reviews/kpis', allScope[i % 3]))).map((x) => x.ms);
console.log(`GET /reviews/kpis                  ${fmt(kpis)}`);
const cal = (await pool(Math.round(REQ / 3), CONC, (i) => timed('/reviews/calendar', allScope[i % 3]))).map((x) => x.ms);
console.log(`GET /reviews/calendar              ${fmt(cal)}`);

const before = Number(sql(`select count(*) from rev.reminder_log where tenant_id = '${tenant}'`));
const sweep = await timed('/reviews/dev/sweep', 'u05', 'POST');
const again = await timed('/reviews/dev/sweep', 'u05', 'POST');
const after = Number(sql(`select count(*) from rev.reminder_log where tenant_id = '${tenant}'`));
console.log(`sweep (one tenant, ${DOCS} docs): ${(sweep.ms / 1000).toFixed(1)} s, ${JSON.stringify(sweep.body)}; rerun ${(again.ms / 1000).toFixed(1)} s ${JSON.stringify(again.body)}`);
console.log(`reminder log rows added: ${after - before} (a rerun adds none)`);
// Steady state: the next days' sweeps only handle the documents whose milestones arrive that day.
const daily = [];
for (const d of [1, 2, 3, 4, 5]) {
  const r = await timed(`/reviews/dev/sweep?days=${d}`, 'u05', 'POST');
  daily.push(r.ms);
  console.log(`sweep as of today+${d}: ${(r.ms / 1000).toFixed(2)} s ${JSON.stringify(r.body)}`);
}
const workers = Number(process.env.SWEEP_WORKERS ?? 20);
const perTenant = Math.max(...daily) / 1000;
console.log(`500 tenants at ${workers} parallel tenant jobs: daily ≈ ${(perTenant * 500 / workers / 60).toFixed(1)} min (slowest day; target < 10 min); `
  + `cold start (every document new at once) ≈ ${((sweep.ms / 1000) * 500 / workers / 60).toFixed(1)} min`);
console.log(pct(admin, 95) < 500 && pct(own, 95) < 500 ? 'PASS /reviews p95 < 500 ms' : 'FAIL /reviews p95 ≥ 500 ms');
