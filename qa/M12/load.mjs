// M12 load check (test plan "Perf"): /prt/tasks with 5 task sources, p95 < 500 ms.
//   node qa/M12/load.mjs [sessions] [spreadSeconds]   (dev stack running, fresh seed; Postgres in epms-postgres-1)
// Each session is a real seeded person (2,570 in Nour, reused round-robin) opening My Tasks: GET /prt/tasks then GET /prt/home, as the page does.
// spreadSeconds (default 60) spreads the session starts evenly (open loop); 0 starts them all at once (burst).
// Read-only: nothing is written, so there is nothing to clean up.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const N = Number(process.argv[2] ?? 5000);
const SPREAD = Number(process.argv[3] ?? 60);
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const handles = sql(`select handle from iam."user" where status = 'active' and tenant_id = (select id from kernel.tenant where slug = 'nour') order by handle`).split('\n');
console.log(`${N} sessions over ${SPREAD}s from ${handles.length} people`);

async function timed(path, user) {
  const t = performance.now();
  const r = await fetch(`${BASE}/api/v1${path}`, { headers: { 'X-Dev-User': user } });
  const body = await r.json().catch(() => null);
  return { ms: performance.now() - t, status: r.status, partial: body?.partial?.length ?? 0, items: body?.items?.length ?? 0 };
}

// Warm-up: one session per persona so first-call costs (JIT, caches) don't count.
for (const u of ['u01', 'u03', 'u04', 'u05']) { await timed('/prt/tasks', u); await timed('/prt/home', u); }

const tasks = [], home = [];
const started = performance.now();
await Promise.all(Array.from({ length: N }, async (_, i) => {
  if (SPREAD > 0) await sleep((i * SPREAD * 1000) / N);
  const user = handles[i % handles.length];
  tasks.push(await timed('/prt/tasks', user));
  home.push(await timed('/prt/home', user));
}));
const wall = (performance.now() - started) / 1000;

function report(name, xs, limit) {
  const ms = xs.map((x) => x.ms);
  const errors = xs.filter((x) => x.status !== 200).length;
  const partial = xs.filter((x) => x.partial > 0).length;
  const p95 = pct(ms, 95);
  console.log(`${name}: n=${xs.length} p50=${pct(ms, 50).toFixed(0)} ms p95=${p95.toFixed(0)} ms p99=${pct(ms, 99).toFixed(0)} ms max=${Math.max(...ms).toFixed(0)} ms errors=${errors} partial=${partial}${limit ? ` → ${p95 < limit && errors === 0 ? 'PASS' : 'FAIL'} (p95 < ${limit} ms)` : ''}`);
}
console.log(`wall ${wall.toFixed(1)} s, ${(2 * N / wall).toFixed(0)} req/s`);
report('GET /prt/tasks', tasks, 500);
report('GET /prt/home', home);
console.log(`rows per feed: avg ${(tasks.reduce((a, x) => a + x.items, 0) / tasks.length).toFixed(1)}`);
