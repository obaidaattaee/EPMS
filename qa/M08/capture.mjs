// Runs the M08 demo script (prompt §10) in a real browser and saves screenshots into qa/M08/screens.
//   node qa/M08/capture.mjs [step]   (fresh seed; stack at http://nour.localhost:5173, API on :8080, Mailpit UI on :8025)
// Substitutes (PROGRESS D-M08): AUP v4.0 is seeded in review (WT-2291), so the submission walk-through uses Noura's draft POL-IT-0015;
// its unit head is Yousef (IT). Steps 5–6 decide through the API between screenshots to keep the run short.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync, readFileSync, writeFileSync, existsSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const MAILPIT = process.env.EPMS_MAILPIT ?? 'http://localhost:8025';
const only = process.argv[2];
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const step = (n) => !only || only === String(n);
const as = (u) => ({ headers: { 'X-Dev-User': u } });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const SAMPLE = 'POL-IT-0015'; // simulation sample (seeded draft)
const STATE = path.join(os.tmpdir(), 'epms-m08-demo.json');
let DOC = existsSync(STATE) ? JSON.parse(readFileSync(STATE, 'utf8')).doc : null;
const HANDLES = Array.from({ length: 40 }, (_, i) => `u${String(i + 1).padStart(2, '0')}`);

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(url.startsWith('http') ? url : BASE + url); if (probe) await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(500); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}

async function ok(r, what) { if (!r.ok()) throw new Error(`${what}: ${r.status()} ${await r.text()}`); return r.status() === 204 ? null : r.json(); }
async function until(fn, what, ms = 60000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(1000); }
  throw new Error(`timed out waiting for ${what}`);
}
const versionOf = async (code, user = 'u03') => (await ok(await api.get(`/api/v1/aut/editor/${code}`, as(user)), 'editor')).version.id;
const latest = async (versionId) => ok(await api.get(`/api/v1/wf/subjects/${versionId}/latest`, as('u05')), 'latest');
/** Every open task of an instance, with the handle of its assignee. */
async function openTasks(instanceId) {
  const found = [];
  for (const h of HANDLES) {
    const r = await api.get('/api/v1/wf/tasks/mine', as(h));
    if (!r.ok()) continue;
    for (const t of (await r.json()).items) if (t.instanceId === instanceId && t.mine) found.push({ handle: h, ...t });
  }
  return found;
}
async function decide(handle, taskId, decision, comment) {
  await ok(await api.post(`/api/v1/wf/tasks/${taskId}/decision`, { ...as(handle), data: { decision, comment } }), `decide ${handle}`);
}
/** Approves open tasks round by round until the instance closes (skipping `except`). */
async function approveAll(instanceId, except = []) {
  for (let round = 0; round < 10; round++) {
    const tasks = (await openTasks(instanceId)).filter((t) => !except.includes(t.handle));
    if (!tasks.length) return;
    for (const t of tasks) {
      // An "any one" group closes its other members' tasks once someone approves.
      const r = await api.post(`/api/v1/wf/tasks/${t.taskId}/decision`, { ...as(t.handle), data: { decision: 'approve' } });
      if (r.status() === 409 && (await r.json()).code === 'task_closed') continue;
      await ok(r, `decide ${t.handle}`);
      console.log('approved', t.code, 'as', t.handle, '·', t.stepNameEn);
    }
  }
}
async function mail(text) {
  return until(async () => {
    const list = await (await api.get(`${MAILPIT}/api/v1/messages?limit=80`)).json();
    return list.messages.find((m) => m.Subject.includes(text));
  }, `mail "${text}"`);
}
async function mailShot(msg, name) {
  const { ctx, page, shot } = await session({ user: 'u05', w: 1200, h: 900 });
  await page.goto(`${MAILPIT}/view/${msg.ID}`);
  await page.waitForTimeout(1500);
  await shot(name);
  await ctx.close();
}

// 1. Reem: the 5 templates; open Policy — major change, set Legal review's SLA, simulate, publish v4.
if (step(1)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/workflows', 'wf-template');
  await shot('01-workflows-list');
  await page.locator('tr[data-key="policy-major"]').click();
  await page.getByTestId('wf-canvas').waitFor();
  await page.locator('[data-node="legal"]').click();
  await page.getByTestId('node-sla').fill('4');
  await shot('02-designer-legal-selected');
  await page.getByTestId('wf-simulate-tab').click();
  await page.getByTestId('sim-doc').fill(SAMPLE);
  await page.getByTestId('sim-run').click();
  await page.getByTestId('sim-result').waitFor();
  await shot('03-designer-simulate');
  await page.getByTestId('wf-publish').click();
  await page.getByTestId('wf-publish-confirm').click();
  await page.getByText(/Published as v4/).waitFor();
  await shot('04-designer-published-v4');
  await ctx.close();
}

// 2. Noura: a new IT policy draft with its metadata; submit without a change summary (blockers), fill it in, submit → In review.
if (step(2)) {
  const catalog = await ok(await api.get('/api/v1/lib/catalog', as('u03')), 'catalog');
  const created = await ok(await api.post('/api/v1/aut/drafts', { ...as('u03'), data: { typeCode: 'POL', start: 'template', meta: {
    titleEn: 'Remote Access Policy', titleAr: 'سياسة الوصول عن بعد', categoryId: catalog.categories.find((c) => c.key === 'sec').id, departmentCode: 'IT',
    classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'medium', regulatory_reference: 'NCA ECC 2-1' } } } }), 'draft');
  DOC = created.code;
  writeFileSync(STATE, JSON.stringify({ doc: DOC }));
  console.log('draft', DOC);
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go(`/documents/${DOC}/edit`, 'submit-approval');
  await page.getByTestId('submit-approval').click();
  await page.getByTestId('submit-dialog').waitFor();
  await page.getByTestId('sub-class').selectOption('major');
  await page.getByTestId('sub-summary-en').fill('');
  await page.getByTestId('sub-blockers').waitFor();
  await shot('05-submit-blockers');
  await page.getByTestId('sub-effective').fill(new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10));
  await page.getByTestId('sub-summary-en').fill('First issue of the Remote Access Policy.');
  await page.getByTestId('sub-summary-ar').fill('الإصدار الأول من سياسة الوصول عن بعد.');
  await page.getByTestId('route-preview').waitFor();
  await shot('06-submit-ready-route');
  await page.getByTestId('submit-confirm').click();
  await page.getByText(/Submitted to/).waitFor();
  await shot('07-submitted-document');
  await go(`/documents/${DOC}/edit`, 'open-approval');
  await shot('08-editor-in-review');
  await ctx.close();
}

let instanceId;
const instance = async () => instanceId ??= (await latest(await versionOf(DOC))).instanceId;

// 3. The unit head (Yousef, IT) approves step 1 from the inbox.
if (step(3)) {
  const { ctx, page, go, shot } = await session({ user: 'u14' });
  await go('/approvals', 'wf-row');
  await shot('09-unit-head-inbox');
  await page.getByTestId('wf-row').filter({ hasText: DOC }).click();
  await page.getByTestId('task-header').waitFor();
  await page.getByRole('radio', { name: /Approve/ }).click();
  await page.getByTestId('dec-submit').click();
  await page.getByText('Decision recorded').waitFor();
  await shot('10-unit-head-approved');
  await ctx.close();
}

// 4. Faisal: inbox with the SLA, open, Arabic text, @Noura comment, Return without a comment (blocked), then with one → Draft again.
if (step(4)) {
  const { ctx, page, go, shot } = await session({ user: 'u04' });
  await go('/approvals', 'wf-row');
  await shot('11-faisal-inbox-sla');
  // The new draft is English-only (no switch); the bilingual seeded AUP task shows the EN | ع content switch.
  await go('/approvals/WT-2291', 'task-header');
  await page.getByRole('tab', { name: 'Full text' }).click();
  await page.getByTestId('content-lang').getByRole('radio', { name: 'ع' }).click();
  await page.waitForTimeout(800);
  await shot('12-task-full-text-arabic');
  await go('/approvals', 'wf-row');
  await page.getByTestId('wf-row').filter({ hasText: DOC }).click();
  await page.getByTestId('task-header').waitFor();
  await page.getByRole('tab', { name: /Comments/ }).click();
  await page.getByPlaceholder(/Add a comment/).fill('@Noura please define "remote access" in clause 1.');
  await page.getByRole('button', { name: 'Post' }).click();
  await page.getByText(/please define/).first().waitFor();
  await page.getByRole('radio', { name: /Return for changes/ }).click();
  await page.getByTestId('dec-submit').click();
  await page.getByText('A comment is required to reject or return.').waitFor();
  await shot('13-return-needs-comment');
  await page.getByTestId('dec-comment').fill('Add the definition, then resubmit.');
  await page.getByTestId('dec-submit').click();
  await page.getByText('Decision recorded').waitFor();
  await ctx.close();
}

// 4b. Noura sees the return and the mention in the bell; her editor is a draft again.
if (step('4b')) {
  const noura = await session({ user: 'u03' });
  await sleep(3000); // fan-out runs as a background job
  await noura.go('/tasks');
  await noura.page.getByTestId('ntf-bell').click();
  await noura.page.getByTestId('ntf-dropdown').waitFor();
  await noura.page.getByTestId('ntf-row').first().waitFor();
  await noura.shot('14-noura-notified-returned');
  await noura.go(`/documents/${DOC}/edit`, 'submit-approval');
  await noura.shot('15-editor-draft-again');
  await noura.ctx.close();
}

// 5. Noura resubmits (new instance), everyone approves, the version is Approved; Noura and Reem are notified.
if (step(5)) {
  const versionId = await versionOf(DOC);
  const current = await latest(versionId);
  const r = current?.status === 'running' ? current : await ok(await api.post('/api/v1/wf/submissions', { ...as('u03'), data: {
    versionId, changeClass: 'major', changeSummaryEn: 'First issue of the Remote Access Policy, with the definition added.', changeSummaryAr: 'الإصدار الأول مع إضافة التعريف.',
    effectiveDate: new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10) } }), 'resubmit');
  instanceId = r.instanceId;
  await approveAll(instanceId);
  const l = await latest(versionId);
  console.log('instance', l.status);
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go(`/approvals/${l.taskCode}`, 'task-header');
  await page.getByText('Approval progress').scrollIntoViewIfNeeded();
  await shot('16-tracker-approved');
  await go('/notifications', 'inbox');
  await shot('17-noura-approved-notification');
  await ctx.close();
  await mailShot(await mail('Approved:'), '18-approved-email');
}

// 6. SoD: policy off → Turki keeps his own step (decision flagged); policy on → his decision is locked.
if (step(6)) {
  await ok(await api.put('/api/v1/iam/sod-policy', { ...as('u09'), data: { blockSelfApproval: false, reason: 'Demo: small team during audit week', confirm: true } }), 'sod off');
  try {
    const catalog = await ok(await api.get('/api/v1/lib/catalog', as('u12')), 'catalog');
    const mk = async (title) => ok(await api.post('/api/v1/aut/drafts', { ...as('u12'), data: { typeCode: 'POL', start: 'template', meta: {
      titleEn: title, titleAr: 'سياسة العمل المرن', categoryId: catalog.categories.find((c) => c.key === 'hr')?.id ?? catalog.categories[0].id, departmentCode: 'HR',
      classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'low', regulatory_reference: 'MHRSD 2024' } } } }), 'draft');
    const sub = async (v) => ok(await api.post('/api/v1/wf/submissions', { ...as('u12'), data: { versionId: v, changeClass: 'major', changeSummaryEn: 'First issue.',
      changeSummaryAr: 'الإصدار الأول.', effectiveDate: new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10) } }), 'submit');
    const a = await mk(`Flexible Work Policy ${Date.now().toString(36)}`);
    const ia = (await sub(a.versionId)).instanceId;
    const ta = (await openTasks(ia)).find((t) => t.handle === 'u12');
    await decide('u12', ta.taskId, 'approve');
    const t1 = await session({ user: 'u12' });
    await t1.go(`/approvals/${ta.code}`, 'recorded-decisions');
    await t1.shot('19-sod-off-decision-flagged');
    await t1.ctx.close();

    const b = await mk(`Hybrid Work Policy ${Date.now().toString(36)}`);
    const ib = (await sub(b.versionId)).instanceId;
    const tb = (await openTasks(ib)).find((t) => t.handle === 'u12');
    await ok(await api.put('/api/v1/iam/sod-policy', { ...as('u09'), data: { blockSelfApproval: true } }), 'sod on');
    const t2 = await session({ user: 'u12' });
    await t2.go(`/approvals/${tb.code}`, 'task-header');
    await shot2(t2, '20-sod-on-decision-locked');
    await t2.ctx.close();
  } finally {
    await ok(await api.put('/api/v1/iam/sod-policy', { ...as('u09'), data: { blockSelfApproval: true } }), 'sod on');
  }
}
async function shot2(s, name) { await s.page.waitForTimeout(600); await s.shot(name); }

// 7. Age WT-2295 (due today) by 5 working days: reminder and escalation e-mails in Mailpit.
if (step(7)) {
  const sweep = await ok(await api.post('/api/v1/wf/dev/sla?task=WT-2295&workingDays=5', as('u05')), 'sla');
  console.log('sweep', JSON.stringify(sweep));
  await mail('Escalated approval');
  const { ctx, page, shot } = await session({ user: 'u05', w: 1300, h: 900 });
  await page.goto(MAILPIT);
  await page.waitForTimeout(1500);
  await shot('21-mailpit-reminder-escalation');
  await ctx.close();
}

// 8. Arabic and dark: the designer canvas and the tracker mirror.
if (step(8)) {
  const reem = await session({ user: 'u05', lang: 'ar', theme: 'dark' });
  await reem.go('/workflows', 'wf-template');
  await reem.page.locator('tr[data-key="policy-major"]').click();
  await reem.page.getByTestId('wf-canvas').waitFor();
  await reem.shot('22-designer-ar-dark');
  await reem.ctx.close();
  const faisal = await session({ user: 'u04', lang: 'ar', theme: 'dark' });
  await faisal.go('/approvals/WT-2291', 'task-header');
  await faisal.shot('23-task-ar-dark');
  await faisal.go('/approvals', 'wf-row');
  await faisal.shot('24-inbox-ar-dark');
  await faisal.ctx.close();
  const phone = await session({ user: 'u04', w: 390, h: 844 });
  await phone.go('/approvals/WT-2291', 'task-header');
  await phone.shot('25-task-phone');
  await phone.ctx.close();
}

await browser.close();
