// M16 load check (doc 12 NFR default: p95 < 500 ms; the prompt sets no module target).
//   node qa/M16/load.mjs [reports] [reads] [sessions] [concurrency]   (dev stack running, fresh seed)
// 1. Files `reports` (default 400) anonymous reports through the app API as 30 different employees, `concurrency` in flight. Each one
//    hashes its key with Argon2id (19 MiB, t=2), so this measures the gated hashing under a burst.
// 2. As the intake lead (u08, on every new case's team): case list, KPIs, the nav badge count and case pages, `reads` times.
// 3. Opens `sessions` public follow-up sessions with valid keys (Argon2 verify per open) from a client with no identity.
// Writes test data: reseed afterwards (`dotnet run -- seed` on a dropped database), as the QA flow does after load.
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
// One person's reads stay under the 600 requests/minute per-user limit (the limiter itself is tested elsewhere).
const [REPORTS, READS, SESSIONS, CONC] = [400, 540, 200, 20].map((d, i) => Number(process.argv[2 + i] ?? d));
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };
const fmt = (xs) => `n=${xs.length} p50=${pct(xs, 50).toFixed(0)} ms p95=${pct(xs, 95).toFixed(0)} ms max=${Math.max(...xs).toFixed(0)} ms`;
const users = Array.from({ length: 30 }, (_, i) => `u${String(i + 1).padStart(2, '0')}`).filter((u) => !['u07', 'u09', 'u27', 'u29'].includes(u)); // u27 invited, u29 suspended: they can't sign in

async function call(method, path, { user, body, headers = {} } = {}) {
  const h = { Accept: 'application/json', ...headers };
  if (user) h['X-Dev-User'] = user;
  if (body !== undefined) h['Content-Type'] = 'application/json';
  if (method === 'POST') h['Idempotency-Key'] = crypto.randomUUID();
  const t = performance.now();
  const r = await fetch(`${BASE}/api/v1${path}`, { method, headers: h, body: body === undefined ? undefined : JSON.stringify(body) });
  const ms = performance.now() - t;
  const text = await r.text();
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${text.slice(0, 200)}`);
  return { ms, json: text ? JSON.parse(text) : null, res: r };
}
async function pool(n, conc, task) {
  const times = []; let next = 0; const errors = [];
  await Promise.all(Array.from({ length: conc }, async () => {
    while (next < n) { const i = next++; try { times.push(await task(i)); } catch (e) { errors.push(e.message); } }
  }));
  return { times, errors };
}

const categories = (await call('GET', '/violations/categories', { user: 'u01' })).json.items.map((c) => c.id);
const t0 = performance.now();
const keys = [];
const filed = await pool(REPORTS, CONC, async (i) => {
  const r = await call('POST', '/violations/reports', { user: users[i % users.length], body: { anonymous: true, categoryId: categories[i % categories.length], description: `Load report ${i}: something happened at the site.` } });
  keys.push(r.json.key);
  return r.ms;
});
console.log(`1. ${REPORTS} anonymous reports at ${CONC} in flight: ${fmt(filed.times)} · ${((performance.now() - t0) / 1000).toFixed(1)} s total · errors ${filed.errors.length}${filed.errors[0] ? ` (${filed.errors[0]})` : ''}`);

const list = (await call('GET', '/violations/cases', { user: 'u08' })).json.items;
const refs = list.map((c) => c.ref);
console.log(`   lead's case list now holds ${list.length} rows`);
const paths = ['/violations/cases', '/violations/cases/kpis', '/violations/cases/count', '/violations/cases?status=open', '/violations/cases?anonymous=true'];
const by = Object.fromEntries([...paths, 'case page'].map((p) => [p, []]));
const reads = await pool(READS, CONC, async (i) => {
  const which = i % (paths.length + 1);
  const p = which === paths.length ? `/violations/cases/${refs[i % refs.length]}` : paths[which];
  const r = await call('GET', p, { user: 'u08' });
  by[which === paths.length ? 'case page' : p].push(r.ms);
  return r.ms;
});
console.log(`2. ${READS} lead reads at ${CONC} in flight: ${fmt(reads.times)} · errors ${reads.errors.length}${reads.errors[0] ? ` (${reads.errors[0]})` : ''}`);
for (const [p, xs] of Object.entries(by)) if (xs.length) console.log(`   ${p}: ${fmt(xs)}`);

const opened = await pool(Math.min(SESSIONS, keys.length), CONC, async (i) => {
  const r = await call('POST', '/public/speak-up/session', { body: { key: keys[i] } });
  return r.ms;
});
console.log(`3. ${opened.times.length + opened.errors.length} follow-up sessions at ${CONC} in flight: ${fmt(opened.times)} · errors ${opened.errors.length}${opened.errors[0] ? ` (${opened.errors[0]})` : ''}`);
