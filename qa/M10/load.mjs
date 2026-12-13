// M10 load check (test plan "Load"):
//   1. 25,000 attestation requests created within 5 minutes of Pub.VersionPublished (NFR-PER-04);
//   2. the heartbeat endpoint under concurrent readers, p95 < 200 ms (NFR-SCA-01), open loop at three times the panel's beat rate;
//   3. the team page for a manager with 2,000 indirect reports < 1 s.
//   node qa/M10/load.mjs [count] [concurrency]   (dev stack running; Postgres in epms-postgres-1)
// Setup: <count> synthetic active users in the org unit LOAD (e-mails at load.test), the first 2,000 report to a synthetic manager.
// Synthetic users and every row that refers to them are removed at the end.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const N = Number(process.argv[2] ?? 25000);
const C = Number(process.argv[3] ?? 2000);
const APPROVERS = ['u20', 'u04', 'u06', 'u14', 'u30'];
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();
async function call(method, path, user, body) {
  const r = await fetch(`${BASE}/api/v1${path}`, {
    method, headers: { 'X-Dev-User': user, 'Content-Type': 'application/json', 'Idempotency-Key': crypto.randomUUID() }, body: body ? JSON.stringify(body) : undefined,
  });
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${await r.text()}`);
  return r.status === 204 ? null : r.json();
}
const pct = (xs, p) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil((p / 100) * s.length) - 1)]; };
const LOAD = [{ mode: 'include', attr: 'org_unit', values: ['LOAD'], includeDescendants: false }];
const users = `select id from iam."user" where email like '%@load.test'`;

function cleanup() {
  sql(`alter table att.attestation disable trigger user`);
  try {
    for (const t of ['att.read_progress', 'att.reminder_log', 'att.disciplinary_case'])
      sql(`delete from ${t} where attestation_id in (select id from att.attestation where user_id in (${users}))`);
    sql(`delete from att.attestation where user_id in (${users})`);
  } finally { sql(`alter table att.attestation enable trigger user`); }
  for (const t of ['ntf.delivery', 'ntf.digest_batch', 'ntf.notification', 'pub.audience_member']) sql(`delete from ${t} where user_id in (${users})`);
  sql(`update iam."user" set manager_id = null where manager_id in (${users})`);
  sql(`delete from iam."user" where email like '%@load.test'`);
}

const tenant = sql(`select id from kernel.tenant where slug = 'nour'`);
cleanup();
console.log(`setup: ${N} synthetic users in LOAD`);
sql(`insert into iam."user" (id, tenant_id, handle, email, name_en, name_ar, org_unit_code, org_unit_en, org_unit_ar, employment_type, status, auth_source, created_at, updated_at)
     select gen_random_uuid(), '${tenant}', 'load' || g, 'load' || g || '@load.test', 'Load User ' || g, 'مستخدم ' || g, 'LOAD', 'Load', 'حمل', 'employee', 'active', 'sso', now(), now()
     from generate_series(1, ${N}) g`);
// load1 manages load2..load41 directly; each of those manages 49 more: 2,000 reports in all (direct + indirect).
sql(`update iam."user" u set manager_id = (select id from iam."user" where email = 'load1@load.test')
     where email ~ '^load([2-9]|[1-3][0-9]|4[01])@load.test$'`);
sql(`update iam."user" u set manager_id = (select id from iam."user" where email = 'load' || (2 + (substring(u.email from 'load(\\d+)')::int - 42) / 49) || '@load.test')
     where substring(u.email from 'load(\\d+)@')::int between 42 and 1999`);
const managerHandle = sql(`select id from iam."user" where email = 'load1@load.test'`);

const catalog = await call('GET', '/lib/catalog', 'u03');
const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
const d = await call('POST', '/aut/drafts', 'u03', { typeCode: 'POL', start: 'template', meta: {
  titleEn: `Load Attestation Policy ${Date.now().toString(36)}`, titleAr: 'سياسة اختبار الحمل', categoryId: catalog.categories.find((c) => c.key === 'sec').id,
  departmentCode: 'OPS', classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'low', regulatory_reference: 'LOAD' } } });
const { instanceId } = await call('POST', '/wf/submissions', 'u03', { versionId: d.versionId, changeClass: 'major', changeSummaryEn: 'Load.', changeSummaryAr: 'حمل.', effectiveDate });
approve: for (let round = 0; round < 8; round++) {
  for (const u of APPROVERS) {
    const task = (await call('GET', '/wf/tasks/mine', u)).items.find((t) => t.instanceId === instanceId && t.mine);
    if (!task) continue;
    const r = await call('POST', `/wf/tasks/${task.taskId}/decision`, u, { decision: 'approve' });
    if (r.instanceStatus === 'approved') break approve;
  }
}

let result = 'pass';
try {
  // 1. Publish to N people → N requests.
  const t0 = Date.now();
  await call('POST', '/pub/publications', 'u05', {
    versionId: d.versionId, when: 'now', silent: false, audience: { rules: LOAD, dynamic: false }, massConfirm: N,
    attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: true, minReadingSeconds: 60, openAttachments: false }, quizRequired: false },
  });
  let rows = 0;
  for (;;) {
    rows = Number(sql(`select count(*) from att.attestation where version_id = '${d.versionId}'`));
    if (rows >= N) break;
    if (Date.now() - t0 > 360_000) break;
    await new Promise((r) => setTimeout(r, 1000));
  }
  const secs = (Date.now() - t0) / 1000;
  console.log(`assignment: ${rows} of ${N} requests in ${secs.toFixed(1)} s (target < 300 s)`);
  if (rows < N || secs >= 300) result = 'fail';

  // Background work from step 1 (25k "assigned" notifications and e-mails) is measured on its own: the heartbeat runs on a quiet system.
  const drainStart = performance.now();
  const busy = () => Number(sql(`select (select count(*) from kernel.outbox_message where processed_at is null) + (select count(*) from hangfire.job where statename in ('Enqueued','Processing'))`));
  while (busy() > 3 && performance.now() - drainStart < 900_000) await new Promise((res) => setTimeout(res, 5000));
  console.log(`background drain after assignment: ${((performance.now() - drainStart) / 1000).toFixed(0)} s (outbox and jobs; ${busy()} left)`);

  // 2. Heartbeats, open loop: C readers each beat every INTERVAL ms (starts spread over one interval), 5 beats each. The panel beats every
  //    15 s, so INTERVAL = 5 s is three times the real rate: 2,000 readers here stand for 6,000 people reading at the same moment.
  //    Sent straight to the API (production has a reverse proxy, not the Vite dev proxy). The closed-loop saturation rate is printed too.
  const API = process.env.EPMS_API_URL ?? 'http://nour.localhost:8080';
  const INTERVAL = 5000;
  const readers = sql(`select a.id || ',' || u.email from att.attestation a join iam."user" u on u.id = a.user_id where a.version_id = '${d.versionId}' limit ${C}`)
    .split('\n').map((l) => l.split(','));
  const beat = async (id, email, i) => {
    const t = performance.now();
    const r = await fetch(`${API}/api/v1/att/${id}/progress`, {
      method: 'POST', headers: { 'X-Dev-User': email.replace('@load.test', ''), 'X-Dev-Roles': 'employee', 'Content-Type': 'application/json' }, body: JSON.stringify({ scrollPct: 20 * (i + 1), activeSecondsDelta: 15 }),
    });
    const text = await r.text();
    if (!r.ok) { failures++; if (failures <= 3) console.log(`heartbeat ${r.status}: ${text.slice(0, 200)}`); }
    const ms = performance.now() - t;
    (byBeat[i] ??= []).push(ms);
    return ms;
  };
  let failures = 0;
  const byBeat = [];
  const times = [];
  const sleep = (ms) => new Promise((res) => setTimeout(res, ms));
  await Promise.all(readers.map(async ([id, email], k) => {
    await sleep((k / readers.length) * INTERVAL);
    for (let i = 0; i < 5; i++) {
      const started = performance.now();
      times.push(await beat(id, email, i));
      await sleep(Math.max(0, INTERVAL - (performance.now() - started)));
    }
  }));
  // Saturation (informational): 200 readers beating back to back.
  const sat = performance.now();
  await Promise.all(readers.slice(0, 200).map(async ([id, email]) => { for (let i = 0; i < 5; i++) await beat(id, email, 5); }));
  console.log(`heartbeat saturation: ${Math.round(Math.min(200, readers.length) * 5 / ((performance.now() - sat) / 1000))} beats/s with 200 back-to-back readers`);
  if (failures) { console.log(`heartbeat failures: ${failures}`); result = 'fail'; }
  console.log(`heartbeat p95 by beat: ${byBeat.slice(0, 5).map((b, i) => `#${i + 1} ${pct(b, 95).toFixed(0)} ms`).join(', ')}`);
  const hb = pct(times, 95);
  console.log(`heartbeat: ${times.length} beats from ${readers.length} readers every ${INTERVAL / 1000} s (${Math.round(readers.length * 1000 / INTERVAL)} beats/s), p50 ${pct(times, 50).toFixed(0)} ms, p95 ${hb.toFixed(0)} ms (target < 200 ms)`);
  if (hb >= 200) result = 'fail';

  // 3. Team page for a manager with 2,000 reports.
  const reports = Number(sql(`with recursive r as (select id from iam."user" where manager_id = '${managerHandle}' union all select u.id from iam."user" u join r on u.manager_id = r.id) select count(*) from r`));
  const tt = [];
  for (let i = 0; i < 10; i++) {
    const t = performance.now();
    const r = await fetch(`${BASE}/api/v1/att/team?size=25`, { headers: { 'X-Dev-User': 'load1', 'X-Dev-Roles': 'manager' } });
    if (!r.ok) { console.log('team status', r.status, await r.text()); result = 'fail'; break; }
    await r.json();
    tt.push(performance.now() - t);
  }
  if (tt.length) {
    const tp = pct(tt, 95);
    console.log(`team page: manager with ${reports} reports, p50 ${pct(tt, 50).toFixed(0)} ms, p95 ${tp.toFixed(0)} ms (target < 1000 ms)`);
    if (tp >= 1000) result = 'fail';
  }
} finally {
  console.log('cleaning up');
  cleanup();
}
console.log(`RESULT ${result}`);
process.exit(result === 'pass' ? 0 : 1);
