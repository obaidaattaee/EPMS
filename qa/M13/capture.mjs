// Runs the M13 demo script (prompt §10) in a real browser and saves screenshots into qa/M13/screens.
//   node qa/M13/capture.mjs   (fresh seed; stack at http://nour.localhost:5173, API on :8080 in Development)
// Substitutes (see PROGRESS.md D-M13): the 15-day fast-forward uses the dev sweep (`POST /reviews/dev/sweep?cycle=&days=`, which moves that
// cycle's due date back) instead of a global dev clock; Noura opens the reminder's deep link directly (Mailpit is not running in this stack);
// the leaver is u21 Dana (Compliance), because the seeded u13 owns no documents; the retention run is shown by its API result.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync, writeFileSync } from 'node:fs';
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

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); if (probe) await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(700); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}
async function ok(r, what) { if (!r.ok()) throw new Error(`${what}: ${r.status()} ${await r.text()}`); return r.status() === 204 ? null : r.json(); }
const rowOf = (page, code) => page.locator(`[data-testid="rev-row"][data-code="${code}"]`);
const notes = [];

// 1. Reem → Reviews: KPIs, the calendar (past-due days in red) and the list, overdue first.
let s = await session({ user: 'u05' });
await s.go('/reviews', 'rev-table');
await s.shot('01-reviews-reem', true);

// 2. Click a dark heatmap day: the list filters to that date.
const day = s.page.locator('[data-testid="rev-heatmap"] button.has').nth(2);
await day.click();
await s.page.waitForTimeout(800);
await s.shot('02-heatmap-day-filter');
await s.page.getByTestId('rev-clear-date').click();

// 3. Remind owners twice: "Reminders sent", then "already reminded today".
await s.page.getByTestId('rev-remind').click();
await s.page.getByText(/Reminders? sent to/).first().waitFor();
await s.shot('03-remind-sent');
await s.page.waitForTimeout(4500);
await s.page.getByTestId('rev-remind').click();
await s.page.getByText('Every owner here was already reminded today.').waitFor();
await s.shot('04-remind-again');

// 4. Fast-forward POL-OP-0003 by 30 days past its date (escalation after 15) and run both sweeps: the chip turns red, "Escalated".
const list = await ok(await api.get('/api/v1/reviews?due_within=100000&limit=1000', as('u05')), 'list');
const op3 = list.items.find((r) => r.code === 'POL-OP-0003');
const swept = await ok(await api.post(`/api/v1/reviews/dev/sweep?cycle=${op3.cycleId}&days=30`, as('u05')), 'sweep');
notes.push(`dev sweep: ${JSON.stringify(swept)}`);
await s.go('/reviews', 'rev-table');
await rowOf(s.page, 'POL-OP-0003').scrollIntoViewIfNeeded();
await s.shot('05-escalated-after-sweep');
await s.ctx.close();

// 5. Noura opens the reminder link: the outcome modal opens; No change moves the date 12 months out.
const noura = await ok(await api.get('/api/v1/reviews?due_within=100000&limit=1000', as('u03')), 'noura list');
const is1 = noura.items.find((r) => r.code === 'POL-IS-0001');
s = await session({ user: 'u03' });
await s.go(`/reviews?modal=outcome&cycle=${is1.cycleId}`, 'rev-outcome-modal');
await s.page.getByTestId('rev-o-notes').fill('Still accurate; references to NCA ECC checked.');
await s.shot('06-owner-deep-link-modal');
await s.page.getByTestId('rev-o-save').click();
await s.page.getByText(/Review recorded — next review on/).waitFor();
await s.shot('07-no-change-recorded');
await s.go('/documents/POL-IS-0001', 'rev-summary');
await s.page.getByTestId('rev-summary').scrollIntoViewIfNeeded();
await s.shot('08-document-review-card');
await s.ctx.close();

// 6. Major revision on another document: the draft opens in the editor with change class Major.
s = await session({ user: 'u05' });
await s.go('/reviews', 'rev-table');
await rowOf(s.page, 'POL-FN-0005').getByTestId('rev-record').click();
await s.page.getByRole('radio', { name: /Major revision/ }).check({ force: true });
await s.shot('09-major-selected');
await s.page.getByTestId('rev-o-save').click();
await s.page.getByRole('button', { name: 'Open draft' }).click();
await s.page.waitForURL(/\/documents\/POL-FN-0005\/edit/);
await s.page.waitForTimeout(2500);
await s.shot('10-major-draft-in-editor');

// 7. Retire a third with a reason: the info toast with Undo; Undo brings the review back.
await s.go('/reviews', 'rev-table');
await rowOf(s.page, 'POL-RK-0001').getByTestId('rev-record').click();
await s.page.getByRole('radio', { name: /Retire/ }).check({ force: true });
await s.page.getByTestId('rev-o-notes').fill('Replaced by the enterprise risk management standard STD-RK-0002.');
await s.shot('11-retire-with-reason');
await s.page.getByTestId('rev-o-save').click();
const mass = s.page.getByTestId('rev-o-mass');
if (await mass.isVisible({ timeout: 2500 }).catch(() => false)) {
  const n = (await s.page.getByText(/Type [\d,]+ to confirm/).textContent()).match(/[\d,]+/)[0].replace(/,/g, '');
  await mass.fill(n);
  await s.shot('11b-retire-mass-confirm');
  await s.page.getByTestId('rev-o-save').click();
}
await s.page.getByText('Document retired. Undo available for 10 minutes.').waitFor();
await s.shot('12-retired-toast-undo');
await s.page.getByRole('button', { name: 'Undo' }).click();
await s.page.getByText('Retirement undone').waitFor();
await s.shot('13-retire-undone');
await s.ctx.close();

// 8. Tenant Admin deactivates Dana (u21, Compliance): her three documents go to the Compliance head (Omar); both are notified.
const danaId = (await ok(await api.get('/api/v1/me', as('u21')), 'me')).userId;
await ok(await api.patch(`/api/v1/iam/users/${danaId}`, { ...as('u09'), data: { status: 'deactivated' } }), 'deactivate');
await new Promise((r) => setTimeout(r, 12000)); // the outbox dispatches UserDeactivated → the ownership transfer
s = await session({ user: 'u06' });
await s.go('/documents/STD-PR-0002', 'rev-summary');
await s.shot('14-leaver-document-new-owner');
await s.go('/notifications');
await s.page.waitForTimeout(1500);
await s.shot('15-head-notified');
await s.ctx.close();

// 9. Compliance places a legal hold on the Policy type; the retention dry run shows skipped_hold for the policy and purge for the old procedure.
s = await session({ user: 'u06' });
await s.go('/legal-holds', 'hold-kpis');
await s.page.getByTestId('hold-place').click();
await s.page.getByTestId('hold-name').fill('Regulator inquiry — policy records');
await s.page.getByTestId('hold-scope').selectOption('document_type');
await s.page.getByTestId('hold-ref').selectOption('POL');
await s.page.getByTestId('hold-reason').fill('The regulator asked us to preserve every policy version for the 2026 inquiry.');
await s.shot('16-place-hold');
await s.page.getByTestId('hold-save').click();
await s.page.getByText('Legal hold placed').waitFor();
await s.page.waitForTimeout(800);
await s.shot('17-holds-list');
const dry = await ok(await api.post('/api/v1/reviews/retention/run?dryRun=true', as('u06')), 'dry run');
const run = await ok(await api.post('/api/v1/reviews/retention/run?dryRun=false', as('u06')), 'run');
const log = await ok(await api.get('/api/v1/reviews/retention/actions', as('u07')), 'log');
writeFileSync(path.join(here, 'retention-run.json'), JSON.stringify({ dryRun: dry, run, log }, null, 2));
notes.push(`retention: dry ${dry.archived}/${dry.purged}/${dry.skipped}, run ${run.archived}/${run.purged}/${run.skipped}`);
await s.go('/legal-holds', 'hold-kpis');
await s.shot('18-holds-after-run');
await s.ctx.close();

// Arabic dark and mobile.
s = await session({ user: 'u05', lang: 'ar', theme: 'dark' });
await s.go('/reviews', 'rev-table');
await s.shot('19-reviews-ar-dark', true);
await s.ctx.close();
s = await session({ user: 'u06', lang: 'ar', theme: 'light' });
await s.go('/legal-holds', 'hold-kpis');
await s.shot('20-holds-ar-light');
await s.ctx.close();
s = await session({ user: 'u05', w: 375, h: 812 });
await s.go('/reviews', 'rev-table');
await s.shot('21-reviews-mobile', true);
await s.ctx.close();

console.log(notes.join('\n'));
await browser.close();
