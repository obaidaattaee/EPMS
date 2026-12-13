// Runs the M10 demo script (prompt §10) in a real browser and saves screenshots into qa/M10/screens.
//   node qa/M10/capture.mjs [step]   (fresh seed; stack at http://nour.localhost:5173, API on :8080, Mailpit on :8025)
// Substitutes (see PROGRESS.md D-M10): the quiz arrives with M11, so step 1 publishes with read-proof only (scroll + 30 s);
// "Hamad" is played by Khalid (u02, Finance manager); step 7 uses the development sweep hook instead of moving the server clock.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import { execSync } from 'node:child_process';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const only = process.argv[2];
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const step = (n) => !only || only === String(n);
const as = (u) => ({ headers: { 'X-Dev-User': u } });
const APPROVERS = ['u20', 'u04', 'u06', 'u14', 'u30'];
const sql = (q) => execSync(`docker exec epms-postgres-1 psql -U postgres -d epms -tAc "${q.replace(/"/g, '\\"')}"`).toString().trim();

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h }, acceptDownloads: true });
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

/** A new POL document by Noura, approved through its workflow: ready to publish. */
async function approved(title) {
  const catalog = await ok(await api.get('/api/v1/lib/catalog', as('u03')), 'catalog');
  const created = await ok(await api.post('/api/v1/aut/drafts', {
    ...as('u03'),
    data: {
      typeCode: 'POL', start: 'template',
      meta: {
        titleEn: title, titleAr: 'سياسة أمن البريد الإلكتروني', categoryId: catalog.categories.find((c) => c.key === 'sec').id, departmentCode: 'IT',
        classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'medium', regulatory_reference: 'NCA ECC 2-1' },
      },
    },
  }), 'draft');
  const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
  const { instanceId } = await ok(await api.post('/api/v1/wf/submissions', {
    ...as('u03'),
    data: { versionId: created.versionId, changeSummaryEn: 'First issue of the policy.', changeSummaryAr: 'الإصدار الأول من السياسة.', changeClass: 'major', effectiveDate },
  }), 'submit');
  for (let round = 0; round < 8; round++) {
    for (const user of APPROVERS) {
      const mine = await ok(await api.get('/api/v1/wf/tasks/mine', as(user)), 'tasks');
      const task = mine.items.find((t) => t.instanceId === instanceId && t.mine);
      if (!task) continue;
      const r = await ok(await api.post(`/api/v1/wf/tasks/${task.taskId}/decision`, { ...as(user), data: { decision: 'approve' } }), 'decide');
      if (r.instanceStatus === 'approved') return created;
    }
  }
  throw new Error('not approved');
}

let doc;
// 1. Reem publishes a new policy to everyone with read-proof (scroll to the end + 30 s). Requests are created; Sara's bell shows the item.
if (step(1) || step(2)) {
  doc = await approved('Email Security Policy');
  await ok(await api.post('/api/v1/pub/publications', {
    ...as('u05'),
    data: {
      versionId: doc.versionId, when: 'now', silent: false, massConfirm: 2480,
      audience: { rules: [{ mode: 'include', attr: 'all', values: [] }], dynamic: true },
      attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: true, minReadingSeconds: 30, openAttachments: false }, quizRequired: false },
    },
  }), 'publish').catch(async (e) => {
    // The mass confirmation needs the exact count: read it from the problem and retry.
    const m = /"count":\["(\d+)"\]/.exec(String(e.message));
    if (!m) throw e;
    await ok(await api.post('/api/v1/pub/publications', {
      ...as('u05'),
      data: {
        versionId: doc.versionId, when: 'now', silent: false, massConfirm: Number(m[1]),
        audience: { rules: [{ mode: 'include', attr: 'all', values: [] }], dynamic: true },
        attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: true, minReadingSeconds: 30, openAttachments: false }, quizRequired: false },
      },
    }), 'publish');
  });
  for (let i = 0; i < 60; i++) {
    if ((await api.get(`/api/v1/att/documents/${doc.documentId}/my`, as('u01'))).status() === 200) break;
    await new Promise((r) => setTimeout(r, 1000));
  }
  console.log('requests', sql(`SELECT count(*) FROM att.attestation WHERE version_id = '${doc.versionId}'`));
  const s = await session({ user: 'u01' });
  await s.go('/acknowledgments', 'my-summary');
  await s.page.getByTestId('ntf-bell').first().click().catch(() => {});
  await s.shot('01-sara-bell-new-request');
  await s.ctx.close();
}

// 2. Sara opens it: progress rows, scroll to the end, the reading time counts, I acknowledge with the statement, the done card.
if (step(2)) {
  const s = await session({ user: 'u01' });
  const { page } = s;
  await s.go(`/documents/${doc.code}`, 'ack-panel');
  await s.shot('02-panel-progress-locked');
  await page.getByTestId('doc-content').evaluate((el) => el.scrollIntoView({ block: 'end' }));
  await page.mouse.wheel(0, 6000);
  await page.getByTestId('rp-scroll').and(page.locator('[data-met="true"]')).waitFor({ timeout: 20000 });
  await page.getByTestId('rp-time').and(page.locator('[data-met="true"]')).waitFor({ timeout: 70000 });
  await page.evaluate(() => window.scrollTo(0, 0));
  await s.shot('03-panel-proof-met');
  await page.getByTestId('ack-open').click();
  await page.getByTestId('ack-modal').waitFor();
  await page.getByTestId('ack-agree').check();
  await s.shot('04-acknowledge-modal-statement');
  await page.getByTestId('ack-submit').click();
  await page.getByTestId('ack-done').waitFor();
  await s.shot('05-done-card');
  await s.ctx.close();
}

// 3. Arabic content on another document (POL-LG-0004): the statement shows in Arabic; history shows the language.
if (step(3)) {
  const s = await session({ user: 'u01' });
  const { page } = s;
  await s.go('/documents/POL-LG-0004', 'ack-panel');
  await page.getByRole('radio', { name: /العربية/ }).first().click();
  // Reading proof for the demo: satisfy it in the database instead of waiting the full minimum time.
  sql(`UPDATE att.read_progress SET max_scroll_pct = 100, active_seconds = 600 WHERE attestation_id IN (SELECT a.id FROM att.attestation a JOIN iam."user" u ON u.id = a.user_id WHERE u.email LIKE 'sara.%' AND a.document_id = (SELECT id FROM lib.document WHERE code = 'POL-LG-0004') AND a.status IN ('assigned','in_progress','overdue'))`);
  await page.reload();
  await page.getByTestId('ack-panel').waitFor();
  await page.getByTestId('ack-open').click();
  await page.getByTestId('ack-agree').check();
  await s.shot('06-statement-in-arabic');
  await page.getByTestId('ack-submit').click();
  await page.getByTestId('ack-done').waitFor();
  await s.go('/acknowledgments?section=history', 'my-history');
  await s.shot('07-history-language-arabic');
  await s.ctx.close();
}

// 4. My Acknowledgments: ring, monthly bars, evidence PDF.
if (step(4)) {
  const s = await session({ user: 'u01' });
  await s.go('/acknowledgments', 'my-summary');
  await s.shot('08-my-acknowledgments', true);
  const dl = s.page.waitForEvent('download');
  await s.page.getByTestId('my-evidence').click();
  const file = await dl;
  await file.saveAs(path.join(out, 'my-acknowledgments.pdf'));
  console.log('saved my-acknowledgments.pdf');
  await s.ctx.close();
}

// 5. Khalid (manager) selects 3 overdue members and reminds them with a note.
if (step(5)) {
  const s = await session({ user: 'u02' });
  const { page } = s;
  await s.go('/team', 'team-row');
  await s.shot('09-my-team');
  const overdue = page.getByTestId('team-row').filter({ has: page.locator('[data-overdue="true"]') });
  const rows = (await overdue.count()) >= 3 ? overdue : page.getByTestId('team-row');
  for (let i = 0; i < 3; i++) await rows.nth(i).getByRole('checkbox').check();
  await page.getByTestId('team-remind').click();
  await page.getByTestId('team-note').fill('Please complete these before the audit on Sunday.');
  await s.shot('10-team-remind-modal');
  await page.getByTestId('team-send').click();
  await page.getByText('Reminders sent to 3 people').waitFor();
  await s.shot('11-team-reminded');
  await s.ctx.close();
}

// 6. Reem: Campaigns, then Annual Code of Conduct 2026 — hero ring, funnel, daily chart, departments, non-completers; escalate.
if (step(6)) {
  const s = await session({ user: 'u05' });
  const { page } = s;
  await s.go('/campaigns', 'cp-card');
  await s.shot('12-campaigns', true);
  await page.getByTestId('cp-card').filter({ hasText: 'Annual Code of Conduct 2026' }).click();
  await page.getByTestId('cd-funnel').waitFor();
  await s.shot('13-campaign-detail', true);
  await page.getByTestId('cd-escalate').click();
  await s.shot('14-escalate-confirm');
  await page.getByTestId('cd-escalate-confirm').click();
  await page.getByText('Escalated to line managers').waitFor();
  await s.ctx.close();
  // New campaign with the mass confirmation.
  const n = await session({ user: 'u05' });
  await n.go('/campaigns', 'cp-card');
  await n.page.getByTestId('new-campaign').click();
  await n.page.getByTestId('cp-name-en').fill('Annual Code of Conduct 2027');
  await n.page.getByTestId('cp-doc-add').click();
  for (const code of ['POL-HR-0003', 'POL-LG-0004']) await n.page.getByTestId('cp-doc-list').getByText(code).click();
  await n.page.keyboard.press('Escape');
  await n.page.getByTestId('cp-due').fill(new Date(Date.now() + 49 * 86_400_000).toISOString().slice(0, 10));
  await n.page.getByTestId('cp-launch').click();
  await n.shot('15-new-campaign-mass-confirm');
  await n.ctx.close();
}

// 7. An overdue request 24 days on: the sweep sends the reminders and the escalation to the manager (Mailpit).
if (step(7)) {
  const id = sql(`SELECT a.id FROM att.attestation a JOIN iam."user" u ON u.id = a.user_id WHERE u.email LIKE 'sara.%' AND a.document_id = (SELECT id FROM lib.document WHERE code = 'STD-IS-0004') AND a.status IN ('assigned','in_progress','overdue') LIMIT 1`);
  const r = await ok(await api.post(`/api/v1/att/dev/sweep?attestation=${id}&days=24`, as('u05')), 'sweep');
  console.log('sweep', JSON.stringify(r));
  await new Promise((res) => setTimeout(res, 8000));
  const s = await session({ user: 'u05' });
  await s.page.goto('http://localhost:8025/');
  await s.page.waitForTimeout(2500);
  await s.shot('16-mailpit-reminder-escalation');
  await s.ctx.close();
}

// 8. Arabic + dark on the four screens.
if (step(8)) {
  for (const [user, url, probe, name] of [
    ['u01', '/documents/POL-PR-0002', 'ack-panel', '17-ar-dark-panel'],
    ['u01', '/acknowledgments', 'my-summary', '18-ar-dark-my-acknowledgments'],
    ['u02', '/team', 'team-row', '19-ar-dark-team'],
    ['u05', '/campaigns', 'cp-card', '20-ar-dark-campaigns'],
  ]) {
    const s = await session({ user, lang: 'ar', theme: 'dark' });
    await s.go(url, probe);
    await s.shot(name);
    await s.ctx.close();
  }
  const s = await session({ user: 'u05', lang: 'ar', theme: 'dark' });
  await s.go('/campaigns', 'cp-card');
  await s.page.getByTestId('cp-card').first().click();
  await s.page.getByTestId('cd-funnel').waitFor();
  await s.shot('21-ar-dark-campaign-detail', true);
  await s.ctx.close();
  const m = await session({ user: 'u01', w: 375, h: 812 });
  await m.go('/acknowledgments', 'my-summary');
  await m.shot('22-phone-my-acknowledgments', true);
  await m.ctx.close();
}

await browser.close();
