// Runs the M11 demo script (prompt §10) in a real browser and saves screenshots into qa/M11/screens.
//   node qa/M11/capture.mjs   (fresh seed; stack at http://nour.localhost:5173, API on :8080)
// Substitutes (see PROGRESS.md D-M11): "Generate questions with AI" waits for M14/M22, so the two seeded AI drafts stand in for its output;
// v4.0 of POL-IT-0012 is approved through its seeded review by API, its outdated Arabic translation is brought up to date by API (M06), and Reem
// publishes it to the FIN department with the quiz required.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const as = (u) => ({ headers: { 'X-Dev-User': u } });
const APPROVERS = ['u20', 'u04', 'u06', 'u14', 'u30'];

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); if (probe) await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(600); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}
async function ok(r, what) { if (!r.ok()) throw new Error(`${what}: ${r.status()} ${await r.text()}`); return r.status() === 204 ? null : r.json(); }

// 1. Noura opens the v4.0 quiz: two questions and two AI drafts. Accept the §3.5 draft, discard the §3.6 one.
let s = await session({ user: 'u03' });
await s.go('/documents/POL-IT-0012/quiz', 'quiz-card');
await s.shot('01-builder-ai-drafts', true);
const drafts = s.page.locator('[data-testid="quiz-card"][data-pending="true"]');
await drafts.first().getByTestId('quiz-accept').click();
await s.page.getByText('Accepted').first().waitFor();
await s.page.waitForTimeout(800);
await s.page.locator('[data-testid="quiz-card"][data-pending="true"]').first().getByTestId('quiz-discard').click();
await s.page.waitForTimeout(1200);
await s.shot('02-builder-after-review', true);

// 2. Add a true/false question on §3.6 with its Arabic text; pass 80%, 2 attempts, randomise; save; preview.
await s.page.getByTestId('quiz-add-tf').click();
const card = s.page.getByTestId('quiz-card').last();
await card.getByTestId('quiz-text').fill('A lost laptop may be reported the next working day.');
await card.getByTestId('quiz-correct').nth(1).check();
const clause = card.getByTestId('quiz-clause');
const value = await clause.locator('option').filter({ hasText: '§3.6' }).first().getAttribute('value');
await clause.selectOption(value);
await card.getByTestId('quiz-ar-toggle').click();
await card.getByTestId('quiz-text-ar').fill('يجوز الإبلاغ عن فقدان الحاسوب المحمول في يوم العمل التالي.');
await s.page.getByTestId('quiz-pass').fill('80');
await s.page.getByTestId('quiz-attempts').selectOption('2');
await card.scrollIntoViewIfNeeded();
await s.shot('03-builder-tf-arabic');
await s.page.getByTestId('quiz-save').click();
await s.page.getByTestId('quiz-status').filter({ hasText: 'Ready' }).waitFor();
await s.shot('04-builder-saved-ready');
await s.page.getByTestId('quiz-preview').click();
await s.page.locator('[data-testid="quiz-modal"][data-view="questions"]').waitFor();
await s.shot('05-preview');
await s.page.keyboard.press('Escape');

// 3. The learning panel in the editor: summary, key points and two FAQs in EN/AR.
await s.go('/documents/POL-IT-0012/edit', 'editor-header');
const tab = s.page.getByRole('tab', { name: 'Learning' });
if (await tab.count()) await tab.click();
await s.page.getByTestId('learning-panel').waitFor();
const lp = s.page.getByTestId('learning-panel');
await lp.getByTestId('learning-sum-en').fill('Use company devices, accounts and data for work. Never share passwords, use MFA, keep Confidential data in approved storage, use only approved AI tools and report a lost device within 2 hours.');
await lp.getByTestId('learning-sum-ar').fill('استخدم أجهزة الشركة وحساباتها وبياناتها للعمل. لا تشارك كلمات المرور، واستخدم المصادقة متعددة العوامل، واحفظ البيانات السرية في التخزين المعتمد، واستخدم أدوات الذكاء الاصطناعي المعتمدة فقط، وأبلغ عن الجهاز المفقود خلال ساعتين.');
while ((await lp.getByTestId('learning-faq-row').count()) < 2) await lp.getByTestId('learning-add-faq').click();
const faqs = [
  ['May I use ChatGPT for work?', 'Only approved AI tools listed by IT, and never with Confidential data.', 'هل يمكنني استخدام ChatGPT في العمل؟', 'فقط أدوات الذكاء الاصطناعي المعتمدة من تقنية المعلومات، ولا يجوز استخدامها مع البيانات السرية.'],
  ['Who do I tell if my phone is stolen?', 'The IT service desk, within 2 hours.', 'لمن أبلغ إذا سُرق هاتفي؟', 'مكتب خدمة تقنية المعلومات خلال ساعتين.'],
];
for (let i = 0; i < 2; i++) {
  const row = lp.getByTestId('learning-faq-row').nth(i);
  for (const [k, v] of [['qEn', faqs[i][0]], ['aEn', faqs[i][1]], ['qAr', faqs[i][2]], ['aAr', faqs[i][3]]]) await row.getByTestId(`learning-faq-${k}`).fill(v);
}
await lp.getByTestId('learning-save').click();
await s.page.getByText('Learning content saved').waitFor();
await s.shot('06-learning-panel', true);
await s.ctx.close();

// 4. v4.0 approved (seeded review) and published to Finance with the quiz required. Sara fails once, retries, passes and acknowledges.
const lib = await ok(await api.get('/api/v1/lib/documents/POL-IT-0012', as('u03')), 'doc');
const versions = await ok(await api.get(`/api/v1/ver/documents/${lib.document.id}/versions`, as('u03')), 'versions');
const v4 = versions.items.map((i) => i.version).find((v) => v.status === 'in_review');
// The seeded Arabic translation of v4.0 is outdated (D-M06-5) and the version is locked in review: Reem cancels the seeded review, Noura brings
// the translation up to date (M06) and resubmits, and the approvers approve.
const seeded = (await ok(await api.get('/api/v1/wf/tasks/mine', as('u04')), 'tasks')).items.find((t) => t.documentCode === 'POL-IT-0012');
await ok(await api.post(`/api/v1/wf/instances/${seeded.instanceId}/cancel`, { ...as('u05'), data: { reason: 'Arabic translation must be updated before approval.' } }), 'cancel');
for (let i = 0; i < 30; i++) {
  const now = await ok(await api.get(`/api/v1/ver/documents/${lib.document.id}/versions`, as('u03')), 'versions');
  if (now.items.some((x) => x.version.id === v4.id && x.version.status === 'draft')) break;
  await new Promise((res) => setTimeout(res, 1000));
}
const grid = await ok(await api.get(`/api/v1/loc/versions/${v4.id}/translations/ar/grid`, as('u03')), 'grid');
for (const r of grid.rows.filter((x) => x.state !== 'current')) {
  if (r.state === 'untranslated') {
    await ok(await api.put(`/api/v1/loc/translations/${grid.translationId}/clauses/${r.stableKey}`, { ...as('u03'), data: { text: 'استخدم أدوات الذكاء الاصطناعي المعتمدة فقط، ولا تُدخل فيها بيانات سرية.' } }), 'translate');
    await ok(await api.post(`/api/v1/loc/translations/${grid.translationId}/clauses/${r.stableKey}/mark-updated`, as('u03')), 'mark-updated');
  } else await ok(await api.post(`/api/v1/loc/translations/${grid.translationId}/clauses/${r.stableKey}/confirm`, as('u03')), 'confirm');
}
await ok(await api.post(`/api/v1/loc/translations/${grid.translationId}/mark-current`, as('u03')), 'mark-current');
// The seeded §3.5 is still an AI suggestion (M05): Noura accepts it, which the submit checks require.
const master = await api.get(`/api/v1/aut/versions/${v4.id}/variants/en`, as('u03'));
const variant = await ok(master, 'variant');
const accepted = [];
const accept = (n) => { if (n && typeof n === 'object') { if (n.attrs?.aiSuggested) { n.attrs.aiSuggested = false; accepted.push(n.attrs.stableKey); } for (const c of n.content ?? []) accept(c); } };
accept(variant.variant.content);
await ok(await api.put(`/api/v1/aut/versions/${v4.id}/variants/en`, { headers: { ...as('u03').headers, 'If-Match': master.headers()['etag'] }, data: { content: variant.variant.content } }), 'accept');
for (const k of accepted) await ok(await api.post(`/api/v1/aut/versions/${v4.id}/ai-decisions`, { ...as('u03'), data: { stableKey: k, decision: 'accepted' } }), 'ai-decision');
const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
await ok(await api.post('/api/v1/wf/submissions', { ...as('u03'), data: { versionId: v4.id, changeClass: 'major', effectiveDate,
  changeSummaryEn: 'Adds the AI tools clause and tightens passwords and lost devices.', changeSummaryAr: 'يضيف بند أدوات الذكاء الاصطناعي ويشدد على كلمات المرور والأجهزة المفقودة.' } }), 'resubmit');
for (let round = 0; round < 8; round++) {
  let decided = false;
  for (const user of APPROVERS) {
    const mine = await ok(await api.get('/api/v1/wf/tasks/mine', as(user)), 'tasks');
    const task = mine.items.find((t) => t.documentCode === 'POL-IT-0012' && t.mine);
    if (!task) continue;
    const r = await ok(await api.post(`/api/v1/wf/tasks/${task.taskId}/decision`, { ...as(user), data: { decision: 'approve' } }), 'decide');
    decided = true;
    if (r.instanceStatus === 'approved') { round = 99; break; }
  }
  if (!decided) break;
}
s = await session({ user: 'u05' });
await s.go(`/documents/POL-IT-0012/publish`, 'publish-wizard');
try {
  for (let i = 0; i < 3 && !(await s.page.getByTestId('quiz-row').isVisible()); i++) {
    await s.page.getByRole('button', { name: 'Next' }).click({ timeout: 5000 });
    await s.page.waitForTimeout(1500);
  }
  await s.page.getByTestId('quiz-row').scrollIntoViewIfNeeded({ timeout: 5000 });
} catch (e) { console.log('wizard:', String(e).split('\n')[0]); }
await s.shot('07-publish-wizard-quiz-row');
await ok(await api.post('/api/v1/pub/publications', {
  ...as('u05'),
  data: {
    versionId: v4.id, when: 'now', silent: false,
    audience: { rules: [{ mode: 'include', attr: 'org_unit', values: ['FIN'], includeDescendants: true }], dynamic: true },
    attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: false, minReadingSeconds: null, openAttachments: false }, quizRequired: true },
  },
}), 'publish');
await s.ctx.close();
for (let i = 0; i < 60; i++) {
  const r = await api.get(`/api/v1/att/documents/${lib.document.id}/my`, as('u01'));
  if (r.status() === 200 && (await r.json()).versionId === v4.id) break;
  await new Promise((res) => setTimeout(res, 1000));
}
s = await session({ user: 'u01' });
await s.go('/documents/POL-IT-0012', 'ack-panel');
// Sara's profile language is Arabic, so the document opens in Arabic; she switches reading to English for this walk-through.
await s.page.getByTestId('read-en').click();
await s.page.waitForTimeout(800);
await s.shot('08-sara-panel-quiz-required');
await s.page.getByTestId('take-quiz').click();
await s.page.locator('[data-testid="quiz-modal"][data-view="questions"]').waitFor();
await s.shot('09-runner-questions');
const correctText = {
  'Can you share your password with your manager?': ['No, never'],
  'Where may you store Confidential files?': ['Company-approved storage'],
  'Which AI tools may you use for company work?': ['Only approved tools'],
  'A lost laptop may be reported the next working day.': ['False'],
};
async function answerAll(wrongOn) {
  const qs = s.page.getByTestId('quiz-q');
  for (let i = 0; i < await qs.count(); i++) {
    const q = qs.nth(i);
    const text = (await q.locator('legend').innerText()).replace(/^\d+\.\s*/, '').trim();
    const right = correctText[text] ?? [];
    const opts = q.getByTestId('quiz-option');
    const n = await opts.count();
    let picked = false;
    for (let j = 0; j < n; j++) {
      const t = (await opts.nth(j).innerText()).trim();
      const isRight = right.includes(t);
      if ((text === wrongOn) ? (!isRight && !picked) : isRight) { await opts.nth(j).click(); picked = true; }
    }
  }
}
await answerAll('Where may you store Confidential files?');
await s.page.getByTestId('quiz-submit').click();
await s.page.getByTestId('quiz-result').waitFor();
await s.shot('10-runner-failed-75');
await s.page.getByTestId('quiz-retry').click();
await s.page.locator('[data-testid="quiz-modal"][data-view="questions"]').waitFor();
await answerAll(null);
await s.page.getByTestId('quiz-submit').click();
await s.page.locator('[data-testid="quiz-result"][data-passed="true"]').waitFor();
await s.shot('11-runner-passed-100');
await s.page.getByTestId('quiz-continue').click();
await s.page.getByTestId('ack-modal').waitFor();
await s.page.getByTestId('ack-agree').check();
await s.page.getByTestId('ack-submit').click();
await s.page.getByTestId('ack-done').waitFor();
await s.shot('12-acknowledged');
await s.page.getByRole('tab', { name: 'Summary & FAQ' }).click();
await s.page.getByTestId('learning-tab').waitFor();
await s.shot('13-summary-faq-tab', true);
await s.ctx.close();

// 5. Noura: statistics on the published v4.0.
s = await session({ user: 'u03' });
await s.go(`/documents/POL-IT-0012/quiz?version=${v4.id}`, 'quiz-builder');
await s.shot('14-builder-locked');
await s.page.getByTestId('quiz-stats-open').click();
await s.page.getByTestId('stat-attempts').waitFor();
await s.shot('15-stats');
await s.ctx.close();

// 6. Arabic + dark: builder and runner mirror.
s = await session({ user: 'u03', lang: 'ar', theme: 'dark' });
await s.go(`/documents/POL-IT-0012/quiz?version=${v4.id}`, 'quiz-card');
await s.page.getByTestId('quiz-ar-toggle').first().click();
await s.shot('16-ar-dark-builder');
await s.page.getByTestId('quiz-preview').click();
await s.page.locator('[data-testid="quiz-modal"][data-view="questions"]').waitFor();
await s.shot('17-ar-dark-runner');
await s.ctx.close();
s = await session({ user: 'u01', lang: 'ar', theme: 'dark' });
await s.go('/documents/POL-IT-0012', 'doc-content');
await s.page.getByRole('tab', { name: 'الملخص والأسئلة الشائعة' }).click();
await s.page.getByTestId('learning-tab').waitFor();
await s.shot('18-ar-dark-summary', true);
await s.ctx.close();
const m = await session({ user: 'u03', w: 375, h: 812 });
await m.go('/documents/POL-IT-0012/quiz', 'quiz-builder');
await m.shot('19-phone-builder', true);
await m.ctx.close();

await browser.close();
