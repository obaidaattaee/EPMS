// Runs the M09 demo script (prompt §10) in a real browser and saves screenshots into qa/M09/screens.
//   node qa/M09/capture.mjs [step]   (fresh seed; stack at http://nour.localhost:5173, API on :8080)
// Step 6 closes the 10-minute undo window with the development hook (POST /pub/dev/retirements/{id}/expire) instead of waiting.
// Step 8 switches the same wizard to Arabic and dark before publishing, so the rules typed in English show mirrored.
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
const only = process.argv[2];
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const step = (n) => !only || only === String(n);
const as = (u) => ({ headers: { 'X-Dev-User': u } });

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
const docId = async (code) => (await ok(await api.get(`/api/v1/lib/documents/${code}`, as('u05')), 'doc')).document.id;

async function rule(page, index, mode, attr, value) {
  const row = page.getByTestId('rule-row').nth(index);
  await row.getByTestId('rule-mode').selectOption(mode);
  await row.getByTestId('rule-attr').selectOption(attr);
  await row.getByTestId('rule-add').click();
  const picker = page.getByTestId('rule-picker');
  const search = picker.getByRole('textbox');
  if (await search.count()) await search.fill(value);
  await picker.getByText(value, { exact: true }).click();
  await page.keyboard.press('Escape');
}

// 1–5 (and 8 before publishing). Reem publishes PRC-IT-0014 v1.2 to everyone − interns + IT contractors.
if (step(1)) {
  const s = await session({ user: 'u05' });
  const { page } = s;
  await s.go('/documents/PRC-IT-0014', 'publish-btn');
  await s.shot('01-document-approved-publish-button');
  await page.getByTestId('publish-btn').click();
  await page.getByTestId('publish-wizard').waitFor();

  // 2. Timing: schedule for 15 Dec 08:00 with the time-zone hint; silent is locked for a major version; back to now.
  await page.getByTestId('when-scheduled').click();
  await page.getByTestId('pub-date').fill('2026-12-15');
  await page.getByTestId('pub-time').fill('08:00');
  await s.shot('02-timing-scheduled-tz-hint');
  await page.getByTestId('when-now').click();
  await page.getByTestId('pub-next').click();

  // 3. Audience: Everyone, exclude Interns, include IT contractors → 2,472 with the department donut; dynamic on.
  await page.getByTestId('step-audience').waitFor();
  const first = page.getByTestId('rule-row').first();
  if ((await first.getByTestId('rule-attr').inputValue()) !== 'all') await first.getByTestId('rule-attr').selectOption('all');
  while ((await page.getByTestId('rule-row').count()) > 1) await page.getByTestId('rule-row').nth(1).getByTestId('rule-remove').click();
  await page.getByTestId('add-rule').click();
  await rule(page, 1, 'exclude', 'employment_type', 'Intern');
  await page.getByTestId('add-rule').click();
  await rule(page, 2, 'include', 'group', 'IT contractors');
  await page.getByTestId('audience-total').filter({ hasText: '2,472' }).waitFor({ timeout: 15000 });
  const dyn = page.getByTestId('pub-dynamic');
  if (!(await dyn.isChecked())) await dyn.check();
  await s.shot('03-audience-2472-donut');

  // 8. The same wizard in Arabic and dark: rule rows and the count panel mirror.
  await page.getByTestId('lang-toggle').click();
  await page.getByTestId('theme-toggle').click();
  await page.getByRole('menuitemradio', { name: /داكن|Dark/ }).or(page.getByRole('menuitem', { name: /داكن|Dark/ })).click();
  await page.waitForTimeout(800);
  await s.shot('08a-audience-ar-dark');
  await page.getByTestId('pub-next').click();
  await page.getByTestId('step-attestation').waitFor();
  const req = page.getByTestId('pub-required');
  if (!(await req.isChecked())) await req.check();
  await page.getByTestId('pub-due').waitFor();
  await s.shot('08b-attestation-ar-dark');
  await page.getByTestId('lang-toggle').click();
  await page.getByTestId('theme-toggle').click();
  await page.getByRole('menuitemradio', { name: /فاتح|Light/ }).or(page.getByRole('menuitem', { name: /فاتح|Light/ })).click();
  await page.waitForTimeout(800);

  // 4. Attestation: due 14 days, each major version, scroll + reading time, quiz linked.
  await page.getByTestId('pub-due').fill('14');
  await page.getByTestId('pub-frequency').selectOption('each_major');
  await s.shot('04-attestation');
  await page.getByTestId('pub-next').click();

  // 5. Review: summary tiles and the mass box; confirm and publish; the done screen.
  await page.getByTestId('mass-box').waitFor();
  await s.shot('05a-review-mass-box');
  await page.getByTestId('mass-confirm').check();
  await page.getByTestId('pub-submit').click();
  await page.getByTestId('publish-done').waitFor({ timeout: 60000 });
  await s.shot('05b-done-in-progress');
  await page.waitForTimeout(5000);
  await s.shot('05c-done');
  await s.ctx.close();
}

// 6. Retire POL-IT-0012: the toast with Undo, undo, retire again, the window closes → Retired with the banner, still searchable.
if (step(6)) {
  const s = await session({ user: 'u05' });
  const { page } = s;
  await s.go('/documents/POL-IT-0012', 'retire-btn');
  await page.getByTestId('retire-btn').click();
  await page.getByTestId('retire-reason').fill('Replaced by the Information Security Policy (POL-IS-0001).');
  await s.shot('06a-retire-modal');
  if (await page.getByTestId('retire-mass').count()) await page.getByTestId('retire-mass').check();
  await page.getByTestId('retire-confirm').click();
  await page.getByTestId('retire-pending').waitFor();
  await s.shot('06b-retire-toast-undo-pending');
  await page.getByTestId('retire-undo').click();
  await page.getByTestId('retire-btn').waitFor();
  await s.shot('06c-undone-still-published');
  await page.getByTestId('retire-btn').click();
  await page.getByTestId('retire-reason').fill('Replaced by the Information Security Policy (POL-IS-0001).');
  if (await page.getByTestId('retire-mass').count()) await page.getByTestId('retire-mass').check();
  await page.getByTestId('retire-confirm').click();
  await page.getByTestId('retire-pending').waitFor();
  const status = await ok(await api.get(`/api/v1/pub/documents/${await docId('POL-IT-0012')}/status`, as('u05')), 'status');
  await ok(await api.post(`/api/v1/pub/dev/retirements/${status.retirement.id}/expire`, as('u05')), 'expire');
  await s.go('/documents/POL-IT-0012', 'retired-banner');
  await s.shot('06d-retired-banner');
  await s.go('/search?q=acceptable%20use', null);
  await page.waitForTimeout(1500);
  await s.shot('06e-still-searchable');
  await s.ctx.close();
}

// 7. Omar Tanaka (external): the Partner Portal shows only his two documents.
if (step(7)) {
  const s = await session({ user: 'x07' });
  await s.go('/library', 'partner-library');
  await s.shot('07a-partner-portal');
  await s.go('/documents/POL-IS-0001', 'doc-header');
  await s.shot('07b-partner-document');
  await s.ctx.close();
  const ar = await session({ user: 'x07', lang: 'ar', theme: 'dark' });
  await ar.go('/library', 'partner-library');
  await ar.shot('08c-partner-portal-ar-dark');
  await ar.ctx.close();
  const phone = await session({ user: 'u05', w: 390, h: 844 });
  await phone.go('/documents/STD-PR-0002', 'pub-scheduled');
  await phone.shot('08d-scheduled-phone');
  await phone.ctx.close();
}

await browser.close();
