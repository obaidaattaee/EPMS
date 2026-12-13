// M11 load check (test plan "Load"): 2,000 people take the knowledge check at the same moment.
//   1. 2,000 concurrent attempt starts (questions served, randomised), p95 reported;
//   2. 2,000 concurrent submissions (scored on the server, events + audit in the same transaction), p95 < 500 ms;
//   3. scoring is right under load: everyone who answered correctly passed, everyone else failed, and nobody has two attempts.
//   node qa/M11/load.mjs [count] [spreadSeconds]   (dev stack running; Postgres in epms-postgres-1)
// spreadSeconds 0 (default) fires every submission in the same instant (burst); a value spreads the submissions evenly over that many
// seconds (open loop), e.g. 60 for 2,000 people submitting within a minute.
// Setup: <count> synthetic active users in the org unit LOAD (e-mails at load.test). A new policy with a 5-question quiz is approved and
// published to them with the quiz required. Synthetic users and every row that refers to them are removed at the end.
import { execFileSync } from 'node:child_process';

const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const API = process.env.EPMS_API_URL ?? 'http://nour.localhost:8080';
const N = Number(process.argv[2] ?? 2000);
const SPREAD = Number(process.argv[3] ?? 0);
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
const users = `select id from iam."user" where email like '%@load.test'`;

function cleanup() {
  for (const [t, trig] of [['att.attestation', true], ['trn.attempt', true]]) if (trig) sql(`alter table ${t} disable trigger user`);
  try {
    for (const t of ['att.read_progress', 'att.reminder_log', 'att.disciplinary_case'])
      sql(`delete from ${t} where attestation_id in (select id from att.attestation where user_id in (${users}))`);
    sql(`delete from att.attestation where user_id in (${users})`);
    sql(`delete from trn.attempt where user_id in (${users})`);
  } finally {
    sql(`alter table att.attestation enable trigger user`);
    sql(`alter table trn.attempt enable trigger user`);
  }
  for (const t of ['ntf.delivery', 'ntf.digest_batch', 'ntf.notification', 'pub.audience_member', 'trn.extra_attempt']) sql(`delete from ${t} where user_id in (${users})`);
  sql(`delete from iam."user" where email like '%@load.test'`);
}

const tenant = sql(`select id from kernel.tenant where slug = 'nour'`);
cleanup();
console.log(`setup: ${N} synthetic users in LOAD`);
sql(`insert into iam."user" (id, tenant_id, handle, email, name_en, name_ar, org_unit_code, org_unit_en, org_unit_ar, employment_type, status, auth_source, created_at, updated_at)
     select gen_random_uuid(), '${tenant}', 'load' || g, 'load' || g || '@load.test', 'Load User ' || g, 'مستخدم ' || g, 'LOAD', 'Load', 'حمل', 'employee', 'active', 'sso', now(), now()
     from generate_series(1, ${N}) g`);

const catalog = await call('GET', '/lib/catalog', 'u03');
const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
const d = await call('POST', '/aut/drafts', 'u03', { typeCode: 'POL', start: 'template', meta: {
  titleEn: `Load Quiz Policy ${Date.now().toString(36)}`, titleAr: 'سياسة اختبار الحمل', categoryId: catalog.categories.find((c) => c.key === 'sec').id,
  departmentCode: 'OPS', classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'low', regulatory_reference: 'LOAD' } } });
const q = (n) => ({ id: null, type: n % 2 ? 'multi' : 'single', textEn: `Load question ${n}?`, textAr: `سؤال الحمل ${n}؟`, clauseKey: null, inBank: true,
  options: [0, 1, 2, 3].map((i) => ({ id: null, textEn: `Answer ${n}.${i}`, textAr: `إجابة ${n}.${i}`, isCorrect: n % 2 ? i < 2 : i === 0 })) });
await call('PUT', `/trn/versions/${d.versionId}/quiz`, 'u03', {
  settings: { passMark: 80, attemptsAllowed: 2, randomize: true, drawFromBank: false, drawCount: null }, questions: [1, 2, 3, 4, 5].map(q),
});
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
  await call('POST', '/pub/publications', 'u05', {
    versionId: d.versionId, when: 'now', silent: false, audience: { rules: [{ mode: 'include', attr: 'org_unit', values: ['LOAD'], includeDescendants: false }], dynamic: false }, massConfirm: N,
    attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: false, minReadingSeconds: null, openAttachments: false }, quizRequired: true },
  });
  const t0 = Date.now();
  while (Number(sql(`select count(*) from att.attestation where version_id = '${d.versionId}'`)) < N && Date.now() - t0 < 300_000) await new Promise((r) => setTimeout(r, 1000));
  // Let the "assigned" notifications drain so the quiz is measured on its own.
  const busy = () => Number(sql(`select (select count(*) from kernel.outbox_message where processed_at is null) + (select count(*) from hangfire.job where statename in ('Enqueued','Processing'))`));
  const drain = performance.now();
  while (busy() > 3 && performance.now() - drain < 600_000) await new Promise((res) => setTimeout(res, 3000));
  console.log(`setup done: ${N} requests, background drained in ${((performance.now() - drain) / 1000).toFixed(0)} s`);

  const correct = new Set(sql(`select o.id from trn.question_option o join trn.question q on q.id = o.question_id join trn.quiz z on z.id = q.quiz_id
    where z.version_id = '${d.versionId}' and o.is_correct`).split('\n'));
  const people = sql(`select handle from iam."user" where email like '%@load.test' order by handle`).split('\n');
  const headers = (h) => ({ 'X-Dev-User': h, 'X-Dev-Roles': 'employee', 'Content-Type': 'application/json' });
  let failures = 0;
  const fail = async (what, r) => { failures++; if (failures <= 3) console.log(`${what} ${r.status}: ${(await r.text()).slice(0, 200)}`); };

  // 1. Everyone starts at once.
  const startTimes = []; const attempts = new Map();
  await Promise.all(people.map(async (h) => {
    const t = performance.now();
    const r = await fetch(`${API}/api/v1/trn/versions/${d.versionId}/attempts`, { method: 'POST', headers: { ...headers(h), 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify({ preview: false, language: 'en' }) });
    if (!r.ok) return fail('start', r);
    attempts.set(h, await r.json());
    startTimes.push(performance.now() - t);
  }));
  console.log(`start: ${startTimes.length} concurrent, p50 ${pct(startTimes, 50).toFixed(0)} ms, p95 ${pct(startTimes, 95).toFixed(0)} ms`);

  // 2. Everyone submits at once: the even half answers correctly, the odd half picks one wrong option on every question.
  const subTimes = []; let passedRight = 0; let failedRight = 0;
  await Promise.all(people.map(async (h, i) => {
    const a = attempts.get(h);
    if (!a) return;
    const good = i % 2 === 0;
    const answers = Object.fromEntries(a.questions.map((x) => [x.id, good ? x.options.filter((o) => correct.has(o.id)).map((o) => o.id) : [x.options.find((o) => !correct.has(o.id)).id]]));
    if (SPREAD > 0) await new Promise((res) => setTimeout(res, (i / people.length) * SPREAD * 1000));
    const t = performance.now();
    const r = await fetch(`${API}/api/v1/trn/attempts/${a.attemptId}/submit`, { method: 'POST', headers: { ...headers(h), 'Idempotency-Key': crypto.randomUUID() }, body: JSON.stringify({ answers }) });
    if (!r.ok) return fail('submit', r);
    const res = await r.json();
    subTimes.push(performance.now() - t);
    if (good && res.passed && res.score === 100) passedRight++;
    if (!good && !res.passed && res.score === 0 && res.attemptsLeft === 1) failedRight++;
  }));
  const p95 = pct(subTimes, 95);
  console.log(`submit: ${subTimes.length} ${SPREAD > 0 ? `spread over ${SPREAD} s (${Math.round(subTimes.length / SPREAD)}/s)` : 'concurrent'}, p50 ${pct(subTimes, 50).toFixed(0)} ms, p95 ${p95.toFixed(0)} ms (target < 500 ms)`);
  if (p95 >= 500) result = 'fail';

  // 3. Correctness under load.
  const half = Math.ceil(people.length / 2);
  console.log(`scoring: ${passedRight}/${half} correct answers passed with 100, ${failedRight}/${people.length - half} wrong answers failed with 0 and 1 attempt left`);
  if (passedRight !== half || failedRight !== people.length - half) result = 'fail';
  const dup = Number(sql(`select count(*) from (select user_id from trn.attempt where version_id = '${d.versionId}' and not preview group by user_id having count(*) > 1) x`));
  const stored = Number(sql(`select count(*) from trn.attempt where version_id = '${d.versionId}' and submitted_at is not null`));
  console.log(`attempts stored: ${stored}, people with more than one: ${dup}`);
  if (dup || stored !== N) result = 'fail';
  if (failures) { console.log(`request failures: ${failures}`); result = 'fail'; }

  // Statistics over the 2,000 attempts (informational).
  const ts = performance.now();
  const stats = await call('GET', `/trn/versions/${d.versionId}/quiz/stats`, 'u03');
  console.log(`statistics: ${stats.attempts} attempts, pass rate ${stats.passRate}%, in ${(performance.now() - ts).toFixed(0)} ms`);
} finally {
  console.log('cleaning up');
  cleanup();
}
console.log(`RESULT ${result}`);
process.exit(result === 'pass' ? 0 : 1);
