// Runs the M12 demo script (prompt §10) in a real browser and saves screenshots into qa/M12/screens.
//   node qa/M12/capture.mjs   (fresh seed; stack at http://nour.localhost:5173, API on :8080)
// Substitutes (see PROGRESS.md D-M12): the knowledge check on POL-IT-0012 (M11) is answered by API with the correct options read from the
// database, so the screenshots show the reading and the acknowledgment; "Ask the AI assistant" stays hidden until M22 turns on ai.assistant.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';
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
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();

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

// 1. Sara lands on My Tasks: hero (date + Hijri, greeting, stats, ring) and the overdue Acceptable Use Policy at the top with the green Read.
// FROM=9 resumes at My questions after a run that already acknowledged and asked (the seed is no longer fresh).
const FROM = Number(process.env.FROM ?? 1);
let s;
if (FROM < 9) {
s = await session({ user: 'u01' });
const started = Date.now();
await s.go('/tasks', 'tasks-table');
await s.shot('01-my-tasks-sara', true);
const ringBefore = await s.page.getByTestId('hero-ring').innerText();

// 2. Read → the document page; switch the content to العربية (the UI stays English).
await s.page.locator('[data-testid=task-row][data-code="POL-IT-0012"]').getByTestId('task-cta').click();
await s.page.getByTestId('ack-panel').waitFor();
await s.page.getByTestId('read-ar').click();
await s.page.waitForTimeout(1200);
await s.shot('02-document-arabic-content');
// The knowledge check (M11) by API, with the right answers.
const doc = await ok(await api.get('/api/v1/lib/documents/POL-IT-0012', as('u01')), 'doc');
const version = sql(`select id from ver.document_version where document_id = '${doc.document.id}' and status = 'published'`);
const attempt = await ok(await api.post(`/api/v1/trn/versions/${version}/attempts`, { ...as('u01'), data: { preview: false, language: 'en' } }), 'start attempt');
const answers = {};
for (const q of attempt.questions) answers[q.id] = sql(`select id from trn.question_option where question_id = '${q.id}' and is_correct`).split('\n').filter(Boolean);
const result = await ok(await api.post(`/api/v1/trn/attempts/${attempt.attemptId}/submit`, { headers: { 'X-Dev-User': 'u01', 'Idempotency-Key': crypto.randomUUID() }, data: { answers } }), 'submit');
if (!result.passed) throw new Error(`quiz not passed: ${result.score}`);
await s.page.reload();
const panel = s.page.getByTestId('ack-panel');
await panel.waitFor();
await s.page.getByTestId('doc-content').evaluate((el) => el.scrollIntoView({ block: 'end' }));
await s.page.mouse.wheel(0, 6000);
await panel.getByTestId('rp-scroll').and(s.page.locator('[data-met=true]')).waitFor({ timeout: 20000 });
// The seeded publication also asks for 3 minutes of active reading: keep the reader active until the button unlocks.
for (let i = 0; i < 60 && !(await panel.getByTestId('ack-open').isEnabled()); i++) {
  await s.page.mouse.move(400 + (i % 2) * 40, 400);
  await s.page.mouse.wheel(0, i % 2 ? 200 : -200);
  await s.page.waitForTimeout(5000);
}
await s.shot('03-reading-done');
await panel.getByTestId('ack-open').click();
await s.page.getByTestId('ack-agree').check();
await s.page.getByTestId('ack-submit').click();
await s.page.getByTestId('ack-done').waitFor();
const seconds = Math.round((Date.now() - started) / 1000);
await s.shot('04-acknowledged');
await s.go('/tasks', 'tasks-table');
const ringAfter = await s.page.getByTestId('hero-ring').innerText();
await s.shot('05-my-tasks-after', true);
console.log(`acknowledged in ${seconds}s (UI time, quiz by API); ring ${ringBefore.split('\n')[0]} → ${ringAfter.split('\n')[0]}`);

// 3. Ask the owner about §3.3.
await s.go('/documents/POL-IT-0012', 'quick-actions');
await s.page.getByTestId('qa-ask').click();
await s.page.getByTestId('ask-clause').selectOption('c3-3');
await s.page.getByTestId('ask-body').fill('May I keep Confidential files on an encrypted USB drive that IT gave me?');
await s.shot('06-ask-the-owner');
await s.page.getByTestId('ask-submit').click();
await s.page.getByText('Question sent to the owner').waitFor();
await s.ctx.close();

const n = await session({ user: 'u03' });
await n.go('/documents/questions', 'inbox-table');
await n.shot('07-owner-inbox');
await n.page.getByTestId('inbox-open-q').filter({ hasText: 'encrypted USB drive that IT gave me' }).first().click();
await n.page.getByTestId('answer-body').fill('Yes. Only IT-issued encrypted drives may hold Confidential data; personal drives are never allowed.');
await n.page.getByTestId('answer-submit').click();
await n.page.getByTestId('drawer-answer').waitFor();
await n.page.getByTestId('promote-start').click();
await n.page.getByTestId('faq-q-ar').fill('هل يجوز حفظ الملفات السرية على وحدة USB مشفّرة سلّمتها لي إدارة التقنية؟');
await n.page.getByTestId('faq-a-ar').fill('نعم. يُسمح فقط بوحدات التقنية المشفّرة لحفظ البيانات السرية، ولا يُسمح بالوحدات الشخصية أبدًا.');
await n.shot('08-answer-and-promote');
await n.page.getByTestId('promote-submit').click();
await n.page.getByText('Added to the FAQ').waitFor();
await n.ctx.close();

}
s = await session({ user: 'u01' });
await s.go('/requests?section=questions', 'my-questions');
await s.shot('09-my-questions-answered');
await s.go('/documents/POL-IT-0012', 'doc-header');
await s.page.getByRole('tab', { name: 'Summary & FAQ' }).click();
// Sara reads in Arabic, so the FAQ shows the Arabic question.
const faq = s.page.getByText('هل يجوز حفظ الملفات السرية على وحدة USB مشفّرة').first();
await faq.waitFor({ timeout: 20000 });
await faq.scrollIntoViewIfNeeded();
await s.shot('10-faq-from-a-colleague');

// 4. Library: "Applicable to me" vs "All I can access"; filter by IT; star a document.
await s.go('/library', 'library-table');
const mineCount = await s.page.locator('table.tbl tbody tr').count();
await s.shot('11-library-applicable');
await s.page.getByRole('radio', { name: 'All I can access' }).click();
await s.page.waitForTimeout(1500);
const allCount = await s.page.locator('table.tbl tbody tr').count();
await s.shot('12-library-all');
console.log(`library: applicable ${mineCount} < all ${allCount}`);
await s.page.getByRole('button', { name: /Filters/ }).click();
await s.page.locator('select').filter({ has: s.page.locator('option', { hasText: 'Information Technology' }) }).first().selectOption({ label: 'Information Technology' });
await s.page.waitForTimeout(1200);
// Star a document that isn't a favourite yet (the seed already stars the Acceptable Use Policy).
const star = s.page.locator('table.tbl tbody tr').filter({ hasText: 'POL-IT-0004' }).getByRole('button').first();
await star.click();
await s.page.waitForTimeout(800);
await s.shot('13-library-filter-it-starred');
await s.ctx.close();

// 5. Faisal (approver + employee): approvals and acknowledgments in one feed.
const f = await session({ user: 'u04' });
await f.go('/tasks', 'tasks-table');
await f.shot('14-my-tasks-faisal', true);
await f.page.getByTestId('task-tab-approve').click();
await f.page.waitForTimeout(500);
await f.shot('15-faisal-approve-tab');
await f.ctx.close();

// 6. 360 px: everything fits and rows become cards; then Arabic + dark.
for (const [name, lang, theme] of [['16-mobile-en', 'en', 'light'], ['17-mobile-ar-dark', 'ar', 'dark']]) {
  const m = await session({ user: 'u01', lang, theme, w: 360, h: 740 });
  await m.go('/tasks', 'tasks-cards');
  const scroll = await m.page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  console.log(`${name}: horizontal overflow ${scroll}px`);
  await m.shot(name, true);
  await m.ctx.close();
}
const d = await session({ user: 'u01', lang: 'ar', theme: 'dark' });
await d.go('/tasks', 'tasks-table');
await d.shot('18-my-tasks-ar-dark', true);
await d.go('/library', 'library-table');
await d.shot('19-library-ar-dark');
await d.ctx.close();
const m = await session({ user: 'u01', w: 360, h: 740 });
await m.go('/documents/POL-HR-0003', 'quick-actions');
await m.shot('20-document-mobile', true);
await m.ctx.close();

await browser.close();
await api.dispose();
