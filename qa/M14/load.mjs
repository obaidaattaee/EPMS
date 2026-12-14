// M14 load check: the register at volume (list, KPIs, matrix, export) p95 < 500 ms, and the daily expiry sweep at that volume.
//   node qa/M14/load.mjs [exceptions] [requests] [concurrency]   (dev stack running, fresh seed; Postgres in epms-postgres-1)
// 1. Adds `exceptions` (default 5,000) historic exceptions to Nour by SQL (as the importer would: imported = true, no workflow), spread
//    over every published document, all four risk levels and the statuses approved / expired / closed / rejected, with expiry dates from
//    90 days ago to 12 months out, so the register, KPIs, matrix and sweep have real volume.
// 2. Times GET /exceptions (first page, the page's first call), /exceptions/kpis, /exceptions/matrix and a filtered list for the readers
//    with the whole register (exc.view), `requests` times at `concurrency` in flight; then one full CSV export.
// 3. Times one tenant's expiry sweep (dev endpoint, the same code as the daily job) twice: the first run sends the due reminders and
//    expires the lapsed rows, the second must do nothing (idempotent).
// Writes test data: reseed afterwards (`dotnet run -- seed` on a dropped database), as the QA flow does after load.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const N = Number(process.argv[2] ?? 5000);
const REQ = Number(process.argv[3] ?? 600);
const CONC = Number(process.argv[4] ?? 20);
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };
const fmt = (xs) => `n=${xs.length} p50=${pct(xs, 50).toFixed(0)} ms p95=${pct(xs, 95).toFixed(0)} ms max=${Math.max(...xs).toFixed(0)} ms`;

const tenant = sql(`select id from kernel.tenant where slug = 'nour'`);
const existing = Number(sql(`select count(*) from exc.exception where tenant_id = '${tenant}' and code like 'LX-%'`));
if (existing < N) {
  console.log(`adding ${N - existing} exceptions…`);
  sql(`
    WITH docs AS (
      SELECT d.id, d.code, d.type_code, d.owner_id, row_number() OVER (ORDER BY d.code) - 1 AS i, count(*) OVER () AS n
      FROM lib.document d WHERE d.tenant_id = '${tenant}' AND d.status = 'published' AND d.owner_id IS NOT NULL),
    people AS (
      SELECT id, row_number() OVER (ORDER BY handle) - 1 AS i, count(*) OVER () AS n FROM iam."user"
      WHERE tenant_id = '${tenant}' AND status = 'active' AND handle ~ '^u[0-9]+$'),
    gen AS (SELECT g, (g * 7) % 5 + 1 AS l, (g * 3) % 5 + 1 AS im, (date '2026-12-14' - 90 + (g * 37) % 455) AS exp FROM generate_series(${existing + 1}, ${N}) g)
    INSERT INTO exc.exception (id, tenant_id, code, document_id, document_code, document_type_code, document_owner_id, title_en, justification,
      likelihood, impact, start_date, requested_months, expiry_date, status, requester_id, closed_reason, imported, created_at, submitted_at, decided_at, ended_at)
    SELECT gen_random_uuid(), '${tenant}', 'LX-' || lpad(g::text, 5, '0'), d.id, d.code, d.type_code, d.owner_id, 'Load exception ' || g,
      'Generated for the M14 load check.', l, im, exp - interval '6 months', 6, exp,
      CASE WHEN g % 10 < 6 THEN (CASE WHEN exp < date '2026-12-14' THEN 'expired' ELSE 'approved' END) WHEN g % 10 < 8 THEN 'closed' ELSE 'rejected' END,
      p.id, CASE WHEN g % 10 IN (6, 7) THEN 'remediated' END, true, now(), now(), now(), CASE WHEN g % 10 >= 6 THEN now() END
    FROM gen
    JOIN docs d ON d.i = g % d.n
    JOIN people p ON p.i = g % p.n`);
}
console.log('register rows:', sql(`select count(*) from exc.exception where tenant_id = '${tenant}'`));

async function time(user, path) {
  const t0 = performance.now();
  const r = await fetch(BASE + path, { headers: { 'X-Dev-User': user } });
  await r.arrayBuffer();
  if (!r.ok) throw new Error(`${path} as ${user}: ${r.status}`);
  return performance.now() - t0;
}
// The API allows 600 requests per user per minute (Kernel:RateLimitPerMinute); each phase starts in a fresh one-minute window.
const freshWindow = () => new Promise((r) => setTimeout(r, 61_000 - (Date.now() % 60_000)));
async function run(label, calls) {
  await freshWindow();
  for (const [u, p] of calls.slice(0, 6)) await time(u, p); // warm-up
  const out = [];
  let next = 0;
  await Promise.all(Array.from({ length: CONC }, async () => {
    while (next < REQ) { const k = next++; const [u, p] = calls[k % calls.length]; out.push(await time(u, p)); }
  }));
  console.log(`${label}: ${fmt(out)}`);
  return pct(out, 95);
}

const readers = ['u05', 'u06', 'u07']; // policy admin, compliance, auditor: the whole register
const p95 = {};
p95.list = await run('GET /exceptions (first page)', readers.map((u) => [u, '/api/v1/exceptions?limit=50']));
p95.kpis = await run('GET /exceptions/kpis', readers.map((u) => [u, '/api/v1/exceptions/kpis']));
p95.matrix = await run('GET /exceptions/matrix', readers.map((u) => [u, '/api/v1/exceptions/matrix']));
p95.filtered = await run('GET /exceptions?status=approved&l=4&i=5', readers.map((u) => [u, '/api/v1/exceptions?status=approved&l=4&i=5&limit=50']));
await freshWindow();
const ex = await time('u06', '/api/v1/exceptions/export');
console.log(`export (all rows, CSV): ${ex.toFixed(0)} ms`);

for (const pass of [1, 2]) {
  const t0 = performance.now();
  const r = await fetch(`${BASE}/api/v1/exceptions/dev/sweep`, { method: 'POST', headers: { 'X-Dev-User': 'u05' } });
  const body = await r.text();
  console.log(`sweep pass ${pass}: ${(performance.now() - t0).toFixed(0)} ms → ${r.status} ${body}`);
}
const worst = Math.max(...Object.values(p95));
console.log(worst < 500 ? `PASS: worst p95 ${worst.toFixed(0)} ms < 500 ms` : `FAIL: worst p95 ${worst.toFixed(0)} ms ≥ 500 ms`);
