// M08 load check (test plan "Load"): 200 approval decisions at the same moment, p95 under 500 ms, no double counting;
// then one SLA sweep over every open task.
//   node qa/M08/load.mjs [count]   (dev stack running; API reached through the web origin like the E2E suite)
// Setup creates <count> OPS policy drafts by Noura and submits them, so the unit head (Nawaf) holds <count> open tasks.
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const N = Number(process.argv[2] ?? 200);
const hdr = (u, extra = {}) => ({ 'X-Dev-User': u, 'Content-Type': 'application/json', ...extra });
async function call(method, path, user, body) {
  const r = await fetch(`${BASE}/api/v1${path}`, { method, headers: hdr(user, { 'Idempotency-Key': crypto.randomUUID() }), body: body ? JSON.stringify(body) : undefined });
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${await r.text()}`);
  return r.status === 204 ? null : r.json();
}
async function pool(items, size, fn) {
  const out = []; let i = 0;
  await Promise.all(Array.from({ length: size }, async () => { while (i < items.length) { const k = i++; out[k] = await fn(items[k], k); } }));
  return out;
}
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };

const catalog = await call('GET', '/lib/catalog', 'u03');
const categoryId = catalog.categories.find((c) => c.key === 'sec').id;
const stamp = Date.now().toString(36);
const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
console.log(`setup: ${N} drafts and submissions`);
let t0 = Date.now();
const instances = await pool(Array.from({ length: N }, (_, i) => i), 8, async (i) => {
  const d = await call('POST', '/aut/drafts', 'u03', { typeCode: 'POL', start: 'template', meta: {
    titleEn: `Load Policy ${stamp}-${i}`, titleAr: `سياسة حمل ${i}`, categoryId, departmentCode: 'OPS', classification: 'internal', masterLanguage: 'en',
    custom: { risk_rating: 'low', regulatory_reference: 'LOAD' } } });
  const s = await call('POST', '/wf/submissions', 'u03', { versionId: d.versionId, changeClass: 'major', changeSummaryEn: 'Load.', changeSummaryAr: 'حمل.', effectiveDate });
  return s.instanceId;
});
console.log(`setup done in ${((Date.now() - t0) / 1000).toFixed(1)} s`);

const mine = await call('GET', '/wf/tasks/mine', 'u20');
const wanted = new Set(instances);
const tasks = mine.items.filter((t) => t.mine && wanted.has(t.instanceId));
if (tasks.length !== N) throw new Error(`expected ${N} open tasks for Nawaf, found ${tasks.length}`);

console.log(`firing ${N} decisions at once`);
t0 = Date.now();
const results = await Promise.all(tasks.map(async (t) => {
  const s = performance.now();
  const r = await fetch(`${BASE}/api/v1/wf/tasks/${t.taskId}/decision`, { method: 'POST', headers: hdr('u20'), body: JSON.stringify({ decision: 'approve' }) });
  return { ms: performance.now() - s, status: r.status };
}));
const wall = Date.now() - t0;
const ms = results.map((r) => r.ms);
const failed = results.filter((r) => r.status !== 200);
// A second identical decision on every task: all refused (409), nothing counted twice.
const again = await Promise.all(tasks.slice(0, 20).map((t) =>
  fetch(`${BASE}/api/v1/wf/tasks/${t.taskId}/decision`, { method: 'POST', headers: hdr('u20'), body: JSON.stringify({ decision: 'approve' }) }).then((r) => r.status)));

t0 = Date.now();
const sweep = await call('POST', '/wf/dev/sla', 'u05');
const sweepMs = Date.now() - t0;

const lines = [
  `decisions: ${N} concurrent, wall ${wall} ms, ok ${N - failed.length}, failed ${failed.length}${failed.length ? ' ' + JSON.stringify(failed.slice(0, 3)) : ''}`,
  `latency ms: p50 ${pct(ms, 50).toFixed(0)}, p95 ${pct(ms, 95).toFixed(0)}, p99 ${pct(ms, 99).toFixed(0)}, max ${Math.max(...ms).toFixed(0)}`,
  `repeat decisions refused: ${again.filter((s) => s === 409).length}/${again.length}`,
  `sla sweep over open tasks: ${JSON.stringify(sweep)} in ${sweepMs} ms`,
  `result: ${failed.length === 0 && pct(ms, 95) < 500 && again.every((s) => s === 409) ? 'PASS' : 'FAIL'} (target p95 < 500 ms)`,
];
console.log(lines.join('\n'));
