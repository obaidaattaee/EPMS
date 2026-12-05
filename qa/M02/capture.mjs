// Runs the M02 demo script (prompt §10) in a real browser and saves screenshots into qa/M02/screens.
//   node qa/M02/capture.mjs   (stack running at http://nour.localhost:5173, API on :8080)
// It changes the demo tenant the way the demo does (adds Treasury, Khobar, SOP, a holiday,
// imports two org units, edits and rolls back the attestation reminders).
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const only = process.argv[2]; // optional step filter, e.g. "5"

const browser = await chromium.launch();

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); await page.getByTestId(probe).first().waitFor(); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(400); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}
const step = (n) => !only || only === String(n);

// 1. Nasser: org tree, Finance, add Treasury; Locations, add Khobar.
if (step(1)) {
  const { ctx, page, go, shot } = await session({ user: 'u09' });
  await go('/org', 'org-tree');
  await shot('01-org-tree');
  await page.getByTestId('org-tree').getByText('Finance', { exact: true }).click();
  await page.getByTestId('unit-detail').waitFor();
  await shot('02-org-finance-detail');
  await page.getByTestId('unit-add').click();
  await page.getByTestId('unit-code').fill('TRS');
  await page.getByTestId('unit-name-en').fill('Treasury');
  await page.getByTestId('unit-name-ar').fill('الخزينة');
  await shot('03-org-add-treasury');
  await page.getByTestId('unit-save').click();
  await page.getByTestId('org-tree').getByText('Treasury', { exact: true }).waitFor();
  await shot('04-org-treasury-added');
  await go('/org?section=locations', 'locations-section');
  await page.getByTestId('location-add').click();
  await page.getByTestId('named-en').fill('Khobar');
  await page.getByTestId('named-ar').fill('الخبر');
  await page.getByLabel('City').fill('Al Khobar');
  await page.getByLabel('Country').fill('Saudi Arabia');
  await page.getByTestId('named-save').click();
  await page.getByTestId('locations-section').getByText('Khobar', { exact: true }).waitFor();
  await shot('05-locations-khobar');
  await ctx.close();
}

// 2. Branding: logo, colour, live previews, Almarai; save.
if (step(2)) {
  const { ctx, page, go, shot } = await session({ user: 'u09' });
  // A small PNG logo drawn on the fly (no binary in the repo).
  const logoPage = await ctx.newPage();
  await logoPage.setViewportSize({ width: 240, height: 64 });
  await logoPage.setContent('<body style="margin:0;background:transparent"><div style="width:240px;height:64px;display:flex;align-items:center;gap:10px;font:700 26px Arial;color:#0B3B5C"><div style="width:48px;height:48px;border-radius:12px;background:#0B3B5C"></div>Nour</div></body>');
  const logo = await logoPage.screenshot({ omitBackground: true });
  await logoPage.close();
  await go('/branding', 'app-preview');
  await page.getByTestId('logo-file').setInputFiles({ name: 'nour-logo.png', mimeType: 'image/png', buffer: logo });
  await page.waitForTimeout(2500);
  await page.getByTestId('swatches').getByRole('radio').nth(2).click();
  await page.getByLabel('Arabic font').selectOption('Almarai');
  await shot('06-branding-live-preview', true);
  await page.getByTestId('color-input').fill('#FFE066');
  await shot('07-branding-contrast-error');
  await page.getByTestId('swatches').getByRole('radio').nth(2).click();
  await page.getByTestId('branding-save').click();
  await page.waitForTimeout(1200);
  await shot('08-branding-saved');
  await ctx.close();
}

// 3. Reem: create SOP with SOP-{DEPT}-{####}; next-ID preview SOP-IT-0001.
if (step(3)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/doc-types', 'dt-table');
  await shot('09-doc-types');
  await page.getByTestId('dt-add').click();
  await page.getByTestId('dt-code').fill('SOP');
  await page.getByTestId('dt-name-en').fill('Standard operating procedure');
  await page.getByTestId('dt-name-ar').fill('إجراء تشغيل قياسي');
  await page.getByTestId('dt-pattern').fill('SOP-{DEPT}-{####}');
  await page.getByTestId('dt-preview').getByText('SOP-IT-0001').waitFor();
  await shot('10-doc-type-sop-preview');
  await page.getByTestId('dt-save').click();
  await page.getByTestId('dt-table').getByText('SOP', { exact: true }).first().waitFor();
  await shot('11-doc-type-sop-saved');
  await ctx.close();
}

// 4. Metadata: "Regulatory reference" (required for POL/STD) and the "Risk rating" select with Arabic options come from the seed
//    (metadata.html fl1/fl3), so the demo opens them; then the Arabic UI shows the labels.
if (step(4)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/metadata', 'fields-table');
  await shot('12-metadata-fields');
  await page.getByRole('button', { name: 'Edit Regulatory reference' }).click();
  await page.getByTestId('field-form').waitFor();
  await shot('13-metadata-regulatory-ref');
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'Edit Risk rating' }).click();
  await page.getByTestId('field-options').waitFor();
  await shot('14-metadata-risk-rating-options');
  await ctx.close();
  const ar = await session({ user: 'u05', lang: 'ar' });
  await ar.go('/metadata', 'fields-table');
  await ar.shot('15-metadata-fields-ar');
  await ar.ctx.close();
}

// 5. Reminders & calendar: attestation escalation +5; Friday off; add a holiday; preview sentence.
if (step(5)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/reminders', 'policies');
  await shot('16-reminders');
  await page.getByTestId('policy-edit-attestation').click();
  await page.getByLabel('Step 3 days from due date').fill('5');
  await page.getByTestId('policy-preview').waitFor();
  await page.waitForTimeout(1200);
  await shot('17-reminders-attestation-plus5');
  await page.getByTestId('policy-save').click();
  await page.getByTestId('policy-form').waitFor({ state: 'hidden' });
  await page.getByTestId('calendar-card').scrollIntoViewIfNeeded();
  await page.getByTestId('holiday-add').click();
  await page.getByTestId('holiday-name-en').fill('Company day');
  await page.getByTestId('holiday-name-ar').fill('يوم الشركة');
  await page.getByLabel('From').last().fill('2027-04-15');
  await page.getByLabel('To').last().fill('2027-04-15');
  await page.getByTestId('holiday-save').click();
  await page.getByTestId('holidays').getByText('Company day').waitFor();
  await page.getByTestId('calendar-card').scrollIntoViewIfNeeded();
  await shot('18-calendar-friday-off-holiday');
  await ctx.close();
}

// 6. Nasser: config history diff (- 7 / + 5), roll back, v15 created.
if (step(6)) {
  const { ctx, page, go, shot } = await session({ user: 'u09' });
  await go('/config-history', 'versions');
  await page.getByTestId('area-filter').selectOption('reminders');
  await page.waitForTimeout(800);
  await page.getByTestId('versions').locator('li').first().click();
  await page.getByTestId('diff').waitFor();
  await shot('19-config-history-diff');
  await page.getByTestId('rollback').click();
  await page.getByTestId('confirm-ok').waitFor();
  await shot('20-config-history-rollback-confirm');
  await page.getByTestId('confirm-ok').click();
  await page.waitForTimeout(1500);
  await shot('21-config-history-v15');
  await ctx.close();
  const ar = await session({ user: 'u09', lang: 'ar', theme: 'dark' });
  await ar.go('/config-history', 'versions');
  await ar.shot('22-config-history-ar-dark');
  await ar.ctx.close();
}

// 7. Import center: org units dry run, commit, history.
if (step(7)) {
  const { ctx, page, go, shot } = await session({ user: 'u09' });
  await go('/import-center', 'importers');
  await shot('23-import-center');
  await page.getByTestId('start-adm.org_units').click();
  const csv = '"Code *","Name (English) *","Name (Arabic) *","Parent code","Head e-mail"\n"AUD","Internal Audit","التدقيق الداخلي","EXE",""\n"TAX","Tax","الضرائب","FIN",""\n';
  await page.getByTestId('imp-file').setInputFiles({ name: 'org-units-sample.csv', mimeType: 'text/csv', buffer: Buffer.from(csv, 'utf8') });
  await page.getByTestId('imp-ready').waitFor({ timeout: 30_000 });
  await page.getByTestId('imp-next').click();
  await page.waitForTimeout(600);
  await shot('24-import-mapping');
  await page.getByTestId('imp-next').click();
  await page.getByTestId('imp-counts').waitFor({ timeout: 30_000 });
  await shot('25-import-dry-run');
  await page.getByTestId('imp-next').click();
  await page.getByTestId('imp-commit').click();
  await page.waitForTimeout(5000);
  await shot('26-import-done');
  await page.keyboard.press('Escape');
  await go('/import-center', 'import-history');
  await page.getByTestId('import-history').scrollIntoViewIfNeeded();
  await shot('27-import-history');
  await ctx.close();
}

// Extras: mobile and Arabic.
if (step(8)) {
  const m = await session({ user: 'u09', w: 375, h: 812 });
  await m.go('/org', 'org-tree');
  await m.shot('28-org-375', true);
  await m.ctx.close();
  const ar = await session({ user: 'u05', lang: 'ar' });
  await ar.go('/reminders', 'policies');
  await ar.shot('29-reminders-ar');
  await ar.go('/doc-types', 'dt-table');
  await ar.shot('30-doc-types-ar');
  await ar.ctx.close();
}

await browser.close();
