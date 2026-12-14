// Runs the M16 demo script (prompt §10) in a real browser and saves screenshots into qa/M16/screens.
//   node qa/M16/capture.mjs   (fresh seed; stack at http://nour.localhost:5173, API on :8080 in Development, Postgres in Docker)
// Substitutes (PROGRESS.md D-M16-*): the prompt's "Khalid (Investigator)" is Majed (u08), the seeded investigator and intake lead;
// "Lina (Compliance)" is Omar (u06) in this seed, where Lina (u07) is the auditor. Violation trends (M17) are not built yet, so step 6
// records what IViolationStats returns (GET /violations/stats) instead of the chart.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';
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
const notes = [];
const sql = (q) => execFileSync('docker', ['exec', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-Atc', q], { encoding: 'utf8' }).trim();

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900, anonymous = false }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t, anon]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    if (anon) localStorage.removeItem('epms.devUser'); else localStorage.setItem('epms.devUser', u);
    localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user ?? '', lang, theme, anonymous]);
  const page = await ctx.newPage();
  const hosts = new Set();
  page.on('request', (r) => hosts.add(new URL(r.url()).host));
  const go = async (url, probe) => { await page.goto(BASE + url); if (probe) await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(900); };
  const shot = async (name, full = false) => { await page.waitForTimeout(700); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot, hosts };
}

// 1. Sara opens POL-IT-0012 → Report a concern → anonymous on → "Acceptable use" → description → Submit; the key is shown once.
const sara = await session({ user: 'u01' });
await sara.go('/documents/POL-IT-0012', 'doc-report-concern');
await sara.shot('01-document-report-action');
await sara.page.getByTestId('doc-report-concern').click();
await sara.page.getByTestId('vio-report-form').waitFor();
await sara.page.getByTestId('vio-category').selectOption({ label: 'Acceptable use' });
await sara.page.getByTestId('vio-what').fill('A shared admin password for the finance VPN is written on a sticky note at the third-floor reception desk.');
await sara.shot('02-report-modal-filled');
await sara.page.getByTestId('vio-submit').click();
await sara.page.getByTestId('vio-receipt').waitFor();
const key = (await sara.page.getByTestId('vio-key').textContent()).trim();
notes.push(`case key: ${key}`);
await sara.shot('03-receipt-key');

// 2. A private window (no identity at all) follows up with the key: New, no messages. The DB keeps no reporter.
const pub = await session({ anonymous: true });
await pub.go('/speak-up/follow-up', 'vio-pub-key');
await pub.page.getByTestId('vio-pub-key-input').fill(key);
await pub.shot('04-public-key-entry');
await pub.page.getByTestId('vio-pub-open').click();
await pub.page.getByTestId('vio-pub-case').waitFor();
await pub.shot('05-public-case-new');
const caseId = sql(`SELECT id FROM vio."case" WHERE key_hint = '${key.slice(-2)}' AND anonymous ORDER BY id DESC LIMIT 1`);
notes.push(`db case: ${sql(`SELECT ref || ' reporter_id=' || coalesce(reporter_id::text,'NULL') || ' key_clear=' || coalesce(key_clear,'NULL') || ' opened_at=' || opened_at FROM vio."case" WHERE id = '${caseId}'`)}`);
notes.push(`db audit: ${sql(`SELECT action || ' actor_type=' || actor_type || ' actor_id=' || coalesce(actor_id,'NULL') || ' ip=' || coalesce(ip::text,'NULL') FROM kernel.audit_event WHERE object_id = '${caseId}' AND action = 'case.created'`)}`);
const ref = sql(`SELECT ref FROM vio."case" WHERE id = '${caseId}'`);

// 3. Majed → Cases: KPIs, doughnut, the new Anonymous row. Open it ("Access to this case is logged"), Triage, message and a private note.
const lead = await session({ user: 'u08' });
await lead.go('/cases', 'vio-case-row');
await lead.shot('06-cases-list', true);
await lead.go(`/cases/${ref}`, 'vio-case');
await lead.shot('07-case-workspace-new');
await lead.page.getByTestId('vio-to-triage').click();
await lead.page.getByTestId('vio-status-confirm').click();
await lead.page.locator('[data-testid="vio-case"][data-status="triage"]').waitFor();
await lead.page.getByTestId('vio-message').fill('Can you share the dates?');
await lead.page.getByTestId('vio-send').click();
await lead.page.getByTestId('vio-msg').filter({ hasText: 'Can you share the dates?' }).waitFor();
await lead.page.getByRole('tab', { name: /Team notes/ }).click();
await lead.page.getByTestId('vio-note-input').fill('Facilities confirm the reception desk is shared by three teams. Check CCTV for last week.');
await lead.page.getByTestId('vio-add-note').click();
await lead.page.getByTestId('vio-note').first().waitFor();
await lead.shot('08-case-triage-note', true);

// 4. The private window refreshes: Triage, the team's question (never the note). The reporter replies.
await pub.page.reload();
await pub.page.getByTestId('vio-pub-msg').first().waitFor();
await pub.page.getByTestId('vio-pub-message').fill('It was there on 2, 3 and 7 December.');
await pub.shot('09-public-triage-message', true);
await pub.page.getByTestId('vio-pub-send').click();
await pub.page.getByTestId('vio-pub-msg').filter({ hasText: '7 December' }).waitFor();

// 5. Majed sees the reply, moves to Investigating, then closes as Substantiated with a finding.
await lead.page.reload();
await lead.page.getByTestId('vio-msg').filter({ hasText: '7 December' }).waitFor();
await lead.shot('10-case-reply');
await lead.page.getByTestId('vio-to-investigating').click();
await lead.page.getByTestId('vio-status-confirm').click();
await lead.page.locator('[data-testid="vio-case"][data-status="investigating"]').waitFor();
await lead.page.getByTestId('vio-to-closed_sub').click();
await lead.page.getByTestId('vio-finding-input').fill('Password confirmed on CCTV; rotated and the desk cleared. Reminder sent to reception staff.');
await lead.shot('11-close-with-finding');
await lead.page.getByTestId('vio-status-confirm').click();
await lead.page.locator('[data-testid="vio-case"][data-status="closed_sub"]').waitFor();
await lead.shot('12-case-closed', true);
await pub.page.reload();
await pub.page.getByTestId('vio-pub-case').waitFor();
await pub.shot('13-public-closed', true);
notes.push(`public page hosts: ${[...pub.hosts].join(', ')}`);

// 6. Omar (compliance) tries /cases: forbidden. Trend numbers come from IViolationStats (M17 draws the chart).
const omar = await session({ user: 'u06' });
await omar.go('/cases');
await omar.page.waitForTimeout(1500);
await omar.shot('14-compliance-forbidden');
const stats = await api.get('/api/v1/violations/stats?months=12', { headers: { 'X-Dev-User': 'u06' } });
notes.push(`stats (u06): ${stats.status()} ${(await stats.text()).slice(0, 600)}`);

// 7. Sara → My Requests › Reported concerns: only her two named reports, not the anonymous one.
await sara.go('/requests?section=reports', 'my-reports');
await sara.shot('15-my-reports');
notes.push(`my reports list the key: ${await sara.page.getByTestId('my-report-row').filter({ hasText: key }).count()}`);

// Arabic dark, mobile, settings and the public report page.
const ar = await session({ user: 'u08', lang: 'ar', theme: 'dark' });
await ar.go('/cases', 'vio-case-row');
await ar.shot('16-cases-ar-dark', true);
await ar.go(`/cases/${ref}`, 'vio-case');
await ar.shot('17-case-ar-dark', true);
const pubAr = await session({ anonymous: true, lang: 'ar' });
await pubAr.go('/speak-up/follow-up', 'vio-pub-key');
await pubAr.page.getByTestId('vio-pub-key-input').fill('VC-7K2P-91');
await pubAr.page.getByTestId('vio-pub-open').click();
await pubAr.page.getByTestId('vio-pub-case').waitFor();
await pubAr.shot('18-public-ar', true);
const mob = await session({ anonymous: true, w: 375, h: 812 });
await mob.go('/speak-up/follow-up', 'vio-pub-key');
await mob.page.getByTestId('vio-pub-key-input').fill('VC-7K2P-91');
await mob.page.getByTestId('vio-pub-open').click();
await mob.page.getByTestId('vio-pub-case').waitFor();
await mob.shot('19-public-mobile', true);
const mobLead = await session({ user: 'u08', w: 375, h: 812 });
await mobLead.go(`/cases/${ref}`, 'vio-case');
await mobLead.shot('20-case-mobile', true);
await lead.go('/speakup-settings', 'vio-settings');
await lead.shot('21-speakup-settings');
const pubReport = await session({ anonymous: true });
await pubReport.go('/speak-up/report', 'vio-report-form');
await pubReport.shot('22-public-report-page');

writeFileSync(path.join(out, 'notes.txt'), notes.join('\n') + '\n');
console.log(notes.join('\n'));
await browser.close();
