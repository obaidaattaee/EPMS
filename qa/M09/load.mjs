// M09 load check (test plan "Load"): the audience preview over 25,000 people (p95 < 800 ms) and a publish to 25,000 people
// (materialisation < 60 s).
//   node qa/M09/load.mjs [count]   (dev stack running; API reached through the web origin like the E2E suite; Postgres in epms-postgres-1)
// Setup: <count> synthetic active users in the org unit LOAD (e-mails at load.test) and one new OPS policy walked through approval.
// The publish targets the LOAD unit only, so no seeded person gets a notification. Synthetic users and their rows are removed at the end.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const N = Number(process.argv[2] ?? 25000);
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

function cleanup() {
  const users = `select id from iam."user" where email like '%@load.test'`;
  for (const t of ['ntf.delivery', 'ntf.digest_batch', 'ntf.notification', 'pub.audience_member']) sql(`delete from ${t} where user_id in (${users})`);
  sql(`delete from iam."user" where email like '%@load.test'`);
}

const tenant = sql(`select id from kernel.tenant where slug = 'nour'`);
cleanup();
console.log(`setup: ${N} synthetic users in LOAD`);
sql(`insert into iam."user" (id, tenant_id, email, name_en, name_ar, org_unit_code, org_unit_en, org_unit_ar, employment_type, status, auth_source, created_at, updated_at)
     select gen_random_uuid(), '${tenant}', 'load' || g || '@load.test', 'Load User ' || g, 'مستخدم ' || g, 'LOAD', 'Load', 'حمل', 'employee', 'active', 'sso', now(), now()
     from generate_series(1, ${N}) g`);

// An approved policy to publish.
const catalog = await call('GET', '/lib/catalog', 'u03');
const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
const d = await call('POST', '/aut/drafts', 'u03', { typeCode: 'POL', start: 'template', meta: {
  titleEn: `Load Publish Policy ${Date.now().toString(36)}`, titleAr: 'سياسة اختبار الحمل', categoryId: catalog.categories.find((c) => c.key === 'sec').id,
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
  // 1. Preview: 20 sequential calls over everyone (≈ 27,500 people) with an exclude and a group line, p95 < 800 ms.
  const groups = (await call('GET', `/pub/documents/${d.documentId}/publish-draft`, 'u05')).options.groups;
  const contractors = groups.find((g) => g.nameEn === 'IT contractors').id;
  const rules = [{ mode: 'include', attr: 'all', values: [] }, { mode: 'exclude', attr: 'employment_type', values: ['intern'] }, { mode: 'include', attr: 'group', values: [contractors] }];
  const times = [];
  let total = 0;
  for (let i = 0; i < 20; i++) {
    const t0 = performance.now();
    total = (await call('POST', '/pub/audience/preview', 'u05', { documentId: d.documentId, rules, dynamic: true })).total;
    times.push(performance.now() - t0);
  }
  const p95 = pct(times, 95);
  console.log(`preview over ${total} people: p50 ${pct(times, 50).toFixed(0)} ms, p95 ${p95.toFixed(0)} ms (target < 800 ms)`);
  if (p95 >= 800) result = 'fail';

  // 2. Publish to the LOAD unit (N people): materialisation (all member rows written) < 60 s.
  const t0 = Date.now();
  const pub = await call('POST', '/pub/publications', 'u05', {
    versionId: d.versionId, when: 'now', silent: false, audience: { rules: LOAD, dynamic: false }, attestation: { required: true }, massConfirm: N,
  });
  let info;
  for (;;) {
    info = await call('GET', `/pub/publications/${pub.publicationId}`, 'u05');
    if (!info.materialising) break;
    if (Date.now() - t0 > 300_000) { console.log('FAIL: still materialising after 5 minutes'); result = 'fail'; break; }
    await new Promise((r) => setTimeout(r, 500));
  }
  const members = Number(sql(`select count(*) from pub.audience_member where publication_id = '${pub.publicationId}' and removed_at is null`));
  const secs = (Date.now() - t0) / 1000;
  console.log(`publish to ${pub.audienceCount}: ${members} member rows in ${secs.toFixed(1)} s (target < 60 s)`);
  if (members !== N || secs >= 60) result = 'fail';
} finally {
  console.log('cleaning up');
  cleanup();
}
console.log(`RESULT ${result}`);
process.exit(result === 'pass' ? 0 : 1);
