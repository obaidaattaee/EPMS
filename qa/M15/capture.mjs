// Runs the M15 demo script (prompt §10) in a real browser and saves screenshots into qa/M15/screens.
//   node qa/M15/capture.mjs   (fresh seed; stack at http://nour.localhost:5173, API on :8080 in Development)
// Substitutes (see PROGRESS.md D-M15-*): the prompt's "Lina (Compliance)" is Omar (u06) in this seed, where Lina (u07) is the auditor;
// the XLSX import runs in "update" mode into a "Cloud Controls" framework that already holds CCS-1-1 and CCS-1-2, which is what makes them
// "duplicates (will update)"; step 5 maps a clause of POL-IT-0012, which is already published, so the coverage changes at once without the
// M08/M09 publish shortcut.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const xlsx = fileURLToPath(new URL('../../backend/tests/fixtures/frameworks/cloud_controls_v2.xlsx', import.meta.url));
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const as = (u) => ({ headers: { 'X-Dev-User': u } });
const notes = [];

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h }, acceptDownloads: true });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); if (probe) await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(900); };
  const shot = async (name, full = false) => { await page.waitForTimeout(700); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}
async function ok(r, what) { if (!r.ok()) throw new Error(`${what}: ${r.status()} ${await r.text()}`); return r.status() === 204 ? null : r.json(); }
const pctOf = async (short) => (await ok(await api.get('/api/v1/frameworks', as('u06')), 'frameworks')).items.find((f) => f.short === short);

// 1. Compliance → Frameworks: four cards with rings, gaps and domain bars; QMS dimmed.
let s = await session({ user: 'u06' });
await s.go('/frameworks', 'cmp-fw-card');
await s.shot('01-frameworks', true);

// 2. Import framework: XLSX, auto column mapping, validate 45 / 2 / 1, save.
const target = await ok(await api.post('/api/v1/frameworks', { ...as('u06'), data: { short: 'CCS', nameEn: 'Cloud Controls Standard (sample)', nameAr: 'معيار ضوابط السحابة (نموذج)',
  authorityEn: 'Cloud Security Body (sample)', version: '2.0', kind: 'regulatory', color: '#7B3FF2' } }), 'create target');
const ident = await ok(await api.post(`/api/v1/frameworks/${target.id}/domains`, { ...as('u06'), data: { code: 'identity', nameEn: 'Identity', nameAr: 'الهوية' } }), 'domain');
for (const code of ['CCS-1-1', 'CCS-1-2'])
  await ok(await api.post(`/api/v1/frameworks/${target.id}/controls`, { ...as('u06'), data: { code, domainId: ident.id, titleEn: `Old ${code}` } }), code);
await s.go(`/frameworks/import?target=${target.id}&mode=update`, 'cmp-imp-upload');
await s.page.getByRole('radio', { name: /XLSX/ }).check({ force: true });
await s.page.getByTestId('cmp-imp-file').setInputFiles(xlsx);
await s.page.getByTestId('cmp-imp-map').waitFor({ timeout: 30000 });
await s.shot('02-import-map-columns', true);
await s.page.getByTestId('cmp-imp-next').click();
await s.page.getByTestId('cmp-imp-validate').waitFor();
const v = { valid: await s.page.getByTestId('cmp-imp-valid').innerText(), dupes: await s.page.getByTestId('cmp-imp-dupes').innerText(), noar: await s.page.getByTestId('cmp-imp-noar').innerText() };
notes.push(`validate: ${v.valid} valid · ${v.dupes} duplicates · ${v.noar} missing Arabic`);
await s.shot('03-import-validate', true);
await s.page.getByTestId('cmp-imp-save').click();
await s.page.getByTestId('cmp-imp-done').waitFor({ timeout: 30000 });
notes.push(`done: ${(await s.page.getByTestId('cmp-imp-done').innerText()).replace(/\s+/g, ' ')}`);
await s.shot('04-import-done');

// 3. CSCF → Version change log.
const cscf = await pctOf('CSCF');
await s.go(`/frameworks/${cscf.id}?tab=changes`, 'cmp-change');
await s.shot('05-cscf-change-log');

// 4. Coverage → heatmap → "Third-party" (50%) → filtered controls; Gaps → a "no document" control → empty state.
await s.go('/coverage', 'cmp-heat-cell');
await s.shot('06-coverage-heatmap', true);
await s.page.locator('[data-testid="cmp-heat-row"][data-short="CSCF"] [data-testid="cmp-heat-cell"]', { hasText: 'Third-party' }).click();
await s.page.waitForURL(/domain=/);
await s.page.getByTestId('cmp-ctl-row').first().waitFor();
notes.push(`third-party filter: ${await s.page.getByTestId('cmp-ctl-row').count()} controls`);
await s.shot('07-framework-filtered-third-party');
await s.go('/coverage?section=gaps', 'cmp-gap-control');
await s.shot('08-coverage-gaps');
await s.page.getByTestId('cmp-gap-control').first().click();
await s.page.getByTestId('cmp-control').waitFor();
await s.shot('09-control-empty-state');

// 5. Noura maps §3.5 of POL-IT-0012 → CSC-1-4 Partial in the editor's Mapping tab.
const before14 = await ok(await api.get('/api/v1/controls/CSC-1-4', as('u06')), 'CSC-1-4');
await s.ctx.close();
s = await session({ user: 'u03' });
await s.go('/documents/POL-IT-0012/edit');
await s.page.getByRole('tab', { name: 'Mapping' }).click();
const panel = s.page.getByTestId('cmp-mapping-panel');
await panel.waitFor();
await panel.getByTestId('cmp-map-card').first().waitFor(); // the list has loaded
const cardsBefore = await panel.getByTestId('cmp-map-card').count();
await panel.getByTestId('cmp-map-add').click();
const dialog = s.page.getByRole('dialog');
const clause = await dialog.getByTestId('cmp-map-clause').locator('option').evaluateAll((os) => os.find((o) => o.textContent?.startsWith('§3.5'))?.value ?? '');
await dialog.getByTestId('cmp-map-clause').selectOption(clause);
await dialog.getByRole('combobox', { name: 'Control' }).click();
await s.page.getByRole('combobox').last().fill('CSC-1-4');
await s.page.getByRole('option', { name: /CSC-1-4/ }).first().click();
await dialog.getByRole('radio', { name: /Partial/ }).check({ force: true });
await s.shot('10-editor-map-clause-modal');
await dialog.getByTestId('cmp-map-save').click();
await dialog.waitFor({ state: 'hidden', timeout: 15000 }); // stays open (with an error toast) if the save fails
await s.page.waitForFunction((n) => document.querySelectorAll('[data-testid="cmp-map-card"]').length === n + 1, cardsBefore);
await s.shot('11-editor-mapping-panel');
const after14 = await ok(await api.get('/api/v1/controls/CSC-1-4', as('u06')), 'CSC-1-4 after');
notes.push(`CSC-1-4 documents ${before14.documents.length} → ${after14.documents.length}; level ${before14.control.coverage} → ${after14.control.coverage}`);
await s.ctx.close();

// 6. Compliance → AI suggestions → Accept all ≥ 85%.
s = await session({ user: 'u06' });
await s.go('/coverage?section=ai', 'cmp-ai-row');
await s.shot('12-ai-suggestions');
await s.page.getByTestId('cmp-ai-bulk').click();
await s.page.getByTestId('cmp-ai-row').filter({ hasText: 'Mapped' }).first().waitFor();
await s.page.waitForFunction(() => document.querySelectorAll('[data-testid="cmp-ai-accept"]').length <= 2); // only the < 85% rows keep their buttons
notes.push(`accept ≥85: ${await s.page.getByTestId('cmp-ai-row').filter({ hasText: 'Mapped' }).count()} rows mapped`);
await s.shot('13-ai-accepted');
await s.go('/coverage?section=cross', 'cmp-eq-row');
await s.shot('14-cross-framework');
await s.ctx.close();

// 7. Auditor → CSC-1-4 → Download control evidence pack; no edit buttons.
s = await session({ user: 'u07' });
await s.go('/controls/CSC-1-4', 'cmp-control-doc');
await s.shot('15-auditor-control-csc-1-4', true);
const dl = s.page.waitForEvent('download');
await s.page.getByTestId('cmp-pack-pdf').click();
const file = await dl;
await file.saveAs(path.join(out, 'csc-1-4-evidence.pdf'));
notes.push(`evidence pack: ${file.suggestedFilename()}`);
await s.go('/frameworks', 'cmp-fw-card');
notes.push(`auditor add buttons: ${await s.page.getByTestId('cmp-add').count()}, enabled switches: ${await s.page.locator('[data-testid="cmp-fw-active"]:not([disabled])').count()}`);
await s.shot('16-auditor-frameworks-read-only');
await s.ctx.close();

// Arabic dark, mobile.
s = await session({ user: 'u06', lang: 'ar', theme: 'dark' });
await s.go('/coverage', 'cmp-heat-cell');
await s.shot('17-ar-dark-heatmap');
await s.go(`/frameworks/${cscf.id}`, 'cmp-ctl-row');
await s.shot('18-ar-dark-framework');
await s.ctx.close();
s = await session({ user: 'u06', w: 375, h: 812 });
await s.go('/coverage', 'cmp-heat-cell');
await s.shot('19-mobile-coverage', true);
await s.go('/controls/CSC-2-2', 'cmp-control-doc');
await s.shot('20-mobile-control', true);
await s.ctx.close();

await browser.close();
console.log('\n' + notes.join('\n'));
