// M15 load check: coverage reads at volume p95 < 500 ms (doc 12 NFR default; the prompt sets no module target), and import at size.
//   node qa/M15/load.mjs [frameworks] [controlsEach] [mappings] [requests] [concurrency]   (dev stack running, fresh seed)
// 1. Imports `frameworks` (default 3) CSV frameworks of `controlsEach` (default 1,000) controls in 10 domains through the real wizard API
//    (upload → scan → columns → validate → save), timing validate and save.
// 2. Adds `mappings` (default 6,000: every new control mapped to one or two published documents) by SQL, as the mapping importer would;
//    the coverage model is rebuilt per request, so nothing needs recomputing.
// 3. Times the reads the screens make (frameworks, heatmap, gaps, summary, a framework's controls, control search, a control page,
//    a document's mappings) `requests` times at `concurrency` in flight, as Compliance.
// Writes test data: reseed afterwards (`dotnet run -- seed` on a dropped database), as the QA flow does after load.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const [FW, EACH, MAPS, REQ, CONC] = [3, 1000, 6000, 600, 20].map((d, i) => Number(process.argv[2 + i] ?? d));
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };
const fmt = (xs) => `n=${xs.length} p50=${pct(xs, 50).toFixed(0)} ms p95=${pct(xs, 95).toFixed(0)} ms max=${Math.max(...xs).toFixed(0)} ms`;
const H = { 'X-Dev-User': 'u06', 'Content-Type': 'application/json' };
async function call(method, path, body) {
  const r = await fetch(`${BASE}/api/v1${path}`, { method, headers: H, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${await r.text()}`);
  const text = await r.text();
  return text ? JSON.parse(text) : null;
}
const timed = async (f) => { const t = performance.now(); const v = await f(); return [performance.now() - t, v]; };

// 1. Imports.
const tenant = sql(`select id from kernel.tenant where slug = 'nour'`);
const have = Number(sql(`select count(*) from cmp.framework where tenant_id = '${tenant}' and short like 'LD%'`));
const frameworks = [];
for (let f = have; f < FW; f++) {
  const rows = ['Control code,Domain,Domain (AR),Title (EN),Title (AR),Requirement text'];
  for (let i = 0; i < EACH; i++) rows.push(`LD${f}-${Math.floor(i / (EACH / 10)) + 1}-${i + 1},Domain ${Math.floor(i / (EACH / 10)) + 1},المجال ${Math.floor(i / (EACH / 10)) + 1},Load control ${i + 1},ضابط تحميل ${i + 1},Requirement ${i + 1}`);
  const csv = Buffer.from(rows.join('\n'), 'utf8');
  const begin = await call('POST', '/kernel/files', { ownerModule: 'cmp', name: `load-${f}.csv`, contentType: 'text/csv', size: csv.length });
  const put = await fetch(begin.uploadUrl.startsWith('http') ? begin.uploadUrl : BASE + begin.uploadUrl, { method: 'PUT', headers: { 'X-Dev-User': 'u06' }, body: csv });
  if (!put.ok) throw new Error(`upload ${put.status}`);
  await call('POST', `/kernel/files/${begin.fileId}/complete`);
  for (let i = 0; i < 60 && (await call('GET', `/kernel/files/${begin.fileId}`)).status !== 'clean'; i++) await new Promise((r) => setTimeout(r, 500));
  const job = await call('POST', '/frameworks/imports', { fileId: begin.fileId, format: 'csv', mode: 'new' });
  await call('PUT', `/frameworks/imports/${job.id}/columns`, job.suggested);
  const [tv, v] = await timed(() => call('POST', `/frameworks/imports/${job.id}/validate`));
  if (!v.report.canSave) throw new Error(`load ${f}: ${v.report.errors} errors`);
  const [ts, saved] = await timed(() => call('POST', `/frameworks/imports/${job.id}/save`, { nameEn: `Load framework ${f}`, short: `LD${f}`, version: '1.0', authorityEn: 'Load', kind: 'internal' }));
  frameworks.push(saved.resultFrameworkId);
  console.log(`import ${EACH} rows: validate ${tv.toFixed(0)} ms, save ${ts.toFixed(0)} ms (${saved.savedControls} controls, ${saved.savedDomains} domains)`);
}

// 2. Mappings by SQL.
const existing = Number(sql(`select count(*) from cmp.mapping m join cmp.control c on c.id = m.control_id where m.tenant_id = '${tenant}' and c.code like 'LD%'`));
if (existing < MAPS) {
  sql(`
    WITH docs AS (SELECT d.id, row_number() OVER (ORDER BY d.code) - 1 AS i, count(*) OVER () AS n FROM lib.document d
                  WHERE d.tenant_id = '${tenant}' AND d.status = 'published'),
    ctl AS (SELECT c.id, row_number() OVER (ORDER BY c.code) - 1 AS i FROM cmp.control c WHERE c.tenant_id = '${tenant}' AND c.code LIKE 'LD%'),
    who AS (SELECT id FROM iam."user" WHERE tenant_id = '${tenant}' AND handle = 'u06')
    INSERT INTO cmp.mapping (id, tenant_id, control_id, document_id, coverage, mapped_by, mapped_at)
    SELECT gen_random_uuid(), '${tenant}', ctl.id, docs.id, CASE WHEN ctl.i % 2 = 0 THEN 'full' ELSE 'partial' END, (SELECT id FROM who), now()
    FROM ctl JOIN docs ON docs.i = ctl.i % docs.n
    WHERE ctl.i < ${MAPS}
    ON CONFLICT DO NOTHING`);
  // A second document per control (a different one) until the volume is reached.
  sql(`
    WITH docs AS (SELECT d.id, row_number() OVER (ORDER BY d.code) - 1 AS i, count(*) OVER () AS n FROM lib.document d
                  WHERE d.tenant_id = '${tenant}' AND d.status = 'published'),
    ctl AS (SELECT c.id, row_number() OVER (ORDER BY c.code) - 1 AS i FROM cmp.control c WHERE c.tenant_id = '${tenant}' AND c.code LIKE 'LD%'),
    who AS (SELECT id FROM iam."user" WHERE tenant_id = '${tenant}' AND handle = 'u06')
    INSERT INTO cmp.mapping (id, tenant_id, control_id, document_id, coverage, mapped_by, mapped_at)
    SELECT gen_random_uuid(), '${tenant}', ctl.id, docs.id, 'partial', (SELECT id FROM who), now()
    FROM ctl JOIN docs ON docs.i = (ctl.i * 7 + 3) % docs.n
    WHERE ctl.i < ${MAPS} - (SELECT count(*) FROM ctl) AND (ctl.i * 7 + 3) % docs.n <> ctl.i % docs.n`);
}
console.log(`volume: ${sql(`select count(*) from cmp.control where tenant_id = '${tenant}'`)} controls, ${sql(`select count(*) from cmp.mapping where tenant_id = '${tenant}'`)} mappings, ${sql(`select count(*) from cmp.framework where tenant_id = '${tenant}' and superseded_by_id is null`)} frameworks`);

// 3. Reads.
const fwId = frameworks[0] ?? sql(`select id from cmp.framework where tenant_id = '${tenant}' and short = 'LD0'`);
const doc = sql(`select id from lib.document where tenant_id = '${tenant}' and code = 'POL-IT-0012'`);
const reads = {
  frameworks: '/frameworks', heatmap: '/coverage/heatmap', gaps: '/coverage/gaps', summary: '/coverage/summary',
  controls: `/frameworks/${fwId}/controls`, search: '/controls/search?q=LD0-5&limit=20', control: `/controls/LD0-3-${2 * (EACH / 10) + 50}`,
  docMappings: `/mappings?document=${doc}`,
};
// The API allows 600 requests per user per minute (Kernel:RateLimitPerMinute): the reads are shared by Compliance (u06) and the Auditor
// (u07), both of whom see every framework, and start in a fresh one-minute window.
const readers = ['u06', 'u07'];
const get = (path, user) => fetch(`${BASE}/api/v1${path}`, { headers: { 'X-Dev-User': user } }).then(async (r) => { await r.arrayBuffer(); if (!r.ok) throw new Error(`${path} as ${user}: ${r.status}`); });
await new Promise((r) => setTimeout(r, 61_000 - (Date.now() % 60_000)));
for (const path of Object.values(reads)) await get(path, 'u07'); // warm
const times = Object.fromEntries(Object.keys(reads).map((k) => [k, []]));
const keys = Object.keys(reads);
let next = 0;
await Promise.all(Array.from({ length: CONC }, async () => {
  while (next < REQ) {
    const n = next++;
    const k = keys[n % keys.length];
    const [t] = await timed(() => get(reads[k], readers[n % readers.length]));
    times[k].push(t);
  }
}));
let worst = 0;
for (const k of keys) { console.log(`${k.padEnd(12)} ${fmt(times[k])}`); worst = Math.max(worst, pct(times[k], 95)); }
console.log(`worst p95 ${worst.toFixed(0)} ms — target < 500 ms: ${worst < 500 ? 'PASS' : 'FAIL'}`);
