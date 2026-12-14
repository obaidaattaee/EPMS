// Runs the M14 demo script (prompt §10) in a real browser and saves screenshots into qa/M14/screens.
//   node qa/M14/capture.mjs   (fresh seed; stack at http://nour.localhost:5173, API on :8080 in Development)
// Substitutes (see PROGRESS.md D-M14-4): there is no global dev clock, so "dev clock +5 months" and "past expiry" move this one exception's
// period back by SQL (start and expiry together, as if the calendar had moved forward) and then run the real daily sweep
// (`POST /exceptions/dev/sweep`); the reminder is shown in the exception's history rather than in Mailpit; the retirement's 10-minute undo
// window is closed with the M09 dev hook.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const as = (u, extra = {}) => ({ headers: { 'X-Dev-User': u, ...extra } });

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h }, acceptDownloads: true });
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
const notes = [];
const detail = (code, u = 'u05') => api.get(`/api/v1/exceptions/${code}`, as(u)).then((r) => ok(r, `detail ${code}`));
const sql = (q) => execFileSync('docker', ['exec', '-i', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-At', '-q', '-c', q], { encoding: 'utf8' }).trim();
/** "Fast-forward": the exception now ends `days` from today (negative = already past), its 6-month period moved back with it. */
const shiftTo = (code, days) => sql(`UPDATE exc.exception SET expiry_date = current_date + ${days}, start_date = (current_date + ${days} - interval '6 months')::date
  WHERE code = '${code}' AND tenant_id = (SELECT id FROM kernel.tenant WHERE slug = 'nour')`);

// 1. Sara opens POL-IT-0012 → Request exception; clause 3.4, likelihood 3, impact 5: the badge reads High · 15. Submit.
let s = await session({ user: 'u01' });
await s.go('/documents/POL-IT-0012', 'doc-request-exception');
await s.shot('01-document-request-button');
await s.page.getByTestId('doc-request-exception').click();
await s.page.getByTestId('exc-request-form').waitFor();
await s.page.locator('[data-testid="exc-clause"][data-number="3.4"]').waitFor();
await s.page.locator('[data-testid="exc-clause"][data-number="3.4"]').check();
await s.page.getByTestId('exc-title').fill('Vendor portal without SSO until migration');
await s.page.getByTestId('exc-justification').fill('The vendor portal cannot use SSO until the platform migration completes in Q2. Blocking it stops supplier invoicing.');
await s.page.getByTestId('exc-controls').fill('MFA on VPN; IP allow-list; weekly access log review');
await s.page.getByTestId('exc-likelihood').fill('3');
await s.page.getByTestId('exc-impact').fill('5');
await s.page.getByTestId('exc-months').selectOption('6');
await s.shot('02-request-form-high-15');
await s.page.getByTestId('exc-submit').click();
await s.page.waitForURL(/\/exceptions\/EXC-/);
await s.page.getByTestId('exc-route').waitFor();
const code = await s.page.getByTestId('exc-detail').getAttribute('data-code');
await s.shot('03-submitted-pending', true);
await s.ctx.close();
notes.push(`New exception: ${code}`);

// 2. Noura (owner of POL-IT-0012): Approvals › Exceptions with Decide; open it, approve.
s = await session({ user: 'u03' });
await s.go('/approvals?tab=exceptions', 'extra-decide');
await s.shot('04-approvals-exceptions-tab');
await s.page.locator(`[data-testid="extra-decide"][data-code="${code}"]`).click();
await s.page.getByTestId('exc-approve').waitFor();
await s.shot('05-owner-decides', true);
await s.page.getByTestId('exc-approve').click();
await s.page.getByText('Decision recorded').waitFor();
await s.ctx.close();

// 3. Compliance approves step 2, the CIO approves step 3: Approved.
for (const u of ['u06', 'u14']) {
  s = await session({ user: u });
  await s.go(`/exceptions/${code}`, 'exc-approve');
  await s.page.getByTestId('exc-approve').click();
  await s.page.getByText('Decision recorded').waitFor();
  if (u === 'u14') { await s.page.waitForTimeout(800); await s.shot('06-approved', true); }
  await s.ctx.close();
}

// 4. Register: KPIs, the matrix, cell 3×5 filters, reset, export.
s = await session({ user: 'u06' });
await s.go('/exceptions', 'exc-row');
await s.shot('07-register', true);
await s.page.locator('button[data-testid="exc-cell"][data-cell="3-5"]').click();
await s.page.waitForTimeout(800);
await s.shot('08-register-cell-3x5');
await s.page.getByTestId('exc-clear').click();
const [dl] = await Promise.all([s.page.waitForEvent('download'), s.page.getByTestId('exc-export').click()]);
notes.push(`Export: ${dl.suggestedFilename()}`);
await s.ctx.close();

// 5. "+5 months": the exception now ends in 20 days; the sweep sends the 30-day reminder; Sara requests a renewal → Pending.
shiftTo(code, 20);
const r1 = await ok(await api.post('/api/v1/exceptions/dev/sweep', as('u05')), 'sweep reminder');
notes.push(`Sweep (20 days left): ${JSON.stringify(r1)}`);
s = await session({ user: 'u01' });
await s.go(`/exceptions/${code}`, 'exc-renew');
await s.shot('09-reminder-in-history', true);
await s.page.getByTestId('exc-renew').click();
await s.page.getByTestId('exc-dlg-confirm').waitFor();
await s.shot('10-renew-dialog');
await s.page.getByTestId('exc-dlg-confirm').click();
await s.page.getByText(/Renewal EXC-\d+ submitted/).waitFor();
await s.page.waitForTimeout(800);
await s.shot('11-renewal-pending-link');
await s.ctx.close();
let d = await detail(code);
notes.push(`Renewal: ${d.renewalCode} (${d.renewalStatus})`);

// 6. Past expiry with the renewal still pending: the sweep marks it Expired + flag; compliance closes it with a note.
shiftTo(code, -1);
const r2 = await ok(await api.post('/api/v1/exceptions/dev/sweep', as('u05')), 'sweep expire');
notes.push(`Sweep (1 day past): ${JSON.stringify(r2)}`);
s = await session({ user: 'u06' });
await s.go('/exceptions?status=expired', 'exc-row');
await s.shot('12-expired-flag');
await s.go(`/exceptions/${code}`, 'exc-close');
await s.page.getByTestId('exc-close').click();
await s.page.getByTestId('exc-dlg-reason').fill('Migration finished early; SSO is live for the vendor portal.');
await s.page.getByTestId('exc-dlg-confirm').click();
await s.page.getByTestId('exc-closed-reason').waitFor();
await s.shot('13-closed-with-note', true);
await s.ctx.close();

// 7. Retire STD-IS-0004 (M09): its exceptions close as "document retired".
const doc = await ok(await api.get('/api/v1/lib/documents/STD-IS-0004', as('u05')), 'doc');
const ret = await api.post(`/api/v1/pub/documents/${doc.document.id}/retire`, { ...as('u05'), data: { reason: 'Superseded by the new identity standard.' } });
let retBody = await ret.json();
if (ret.status() === 422 && retBody.code === 'mass_confirmation_required') {
  const n = Number(retBody.errors.count[0]);
  retBody = await ok(await api.post(`/api/v1/pub/documents/${doc.document.id}/retire`, { ...as('u05'), data: { reason: 'Superseded by the new identity standard.', massConfirm: n } }), 'retire mass');
} else if (!ret.ok()) throw new Error(`retire: ${ret.status()} ${JSON.stringify(retBody)}`);
const st = await ok(await api.get(`/api/v1/pub/documents/${doc.document.id}/status`, as('u05')), 'status');
if (st.retirement?.id) await ok(await api.post(`/api/v1/pub/dev/retirements/${st.retirement.id}/expire`, as('u05')), 'expire');
for (let i = 0; i < 30; i++) { if ((await detail('EXC-0049')).row.status === 'closed') break; await new Promise((r) => setTimeout(r, 1000)); }
s = await session({ user: 'u06' });
await s.go('/exceptions?status=closed', 'exc-row');
await s.page.getByTestId('exc-search').fill('STD-IS-0004');
await s.page.waitForTimeout(1200);
await s.shot('14-retired-document-closed');
await s.go('/exceptions/EXC-0049', 'exc-closed-reason');
await s.shot('15-closed-document-retired');
await s.ctx.close();

// 8. The requester tries to approve their own exception through the API: 403 sod_violation.
const fresh = await ok(await api.post('/api/v1/exceptions', { ...as('u01', { 'Idempotency-Key': crypto.randomUUID() }), data: {
  documentCode: 'POL-IT-0012', clauseKeys: ['c3-4'], titleEn: 'SoD probe', justification: 'Demo step 8', likelihood: 1, impact: 2, startDate: '2026-12-20', months: 3, submit: true,
} }), 'create probe');
const task = fresh.route[0].tasks[0].taskId;
const forged = await api.post(`/api/v1/wf/tasks/${task}/decision`, { ...as('u01'), data: { decision: 'approve' } });
notes.push(`Self-approval: ${forged.status()} ${(await forged.json()).code}`);

// Rules, Arabic dark, mobile.
s = await session({ user: 'u05' });
await s.go('/exception-rules', 'exc-rule');
await s.shot('16-exception-rules', true);
await s.ctx.close();
s = await session({ user: 'u06', lang: 'ar', theme: 'dark' });
await s.go('/exceptions', 'exc-row');
await s.shot('17-register-ar-dark', true);
await s.go('/exceptions/EXC-0047', 'exc-route');
await s.shot('18-detail-ar-dark', true);
await s.ctx.close();
s = await session({ user: 'u01', lang: 'ar' });
await s.go('/requests?section=exceptions&modal=add', 'exc-request-form');
await s.shot('19-request-form-ar');
await s.ctx.close();
s = await session({ user: 'u06', w: 375, h: 812 });
await s.go('/exceptions/EXC-0047', 'exc-approve');
await s.shot('20-detail-mobile', true);
await s.ctx.close();

console.log(notes.join('\n'));
await browser.close();
