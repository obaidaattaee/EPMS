// Runs the M03 demo script (prompt §10) in a real browser and saves screenshots into qa/M03/screens.
//   node qa/M03/capture.mjs [step]   (stack running at http://nour.localhost:5173, API on :8080)
// Step 6 imports 142 legacy rows (128 ready, 9 warnings, 5 errors) into the demo tenant; step 7 adds a relation.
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
const only = process.argv[2];
const browser = await chromium.launch();

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: BASE });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(400); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}
const step = (n) => !only || only === String(n);

// 1. Sara: Library on "Applicable to me"; Information Security tile; "All I can access".
if (step(1)) {
  const { ctx, page, go, shot } = await session({ user: 'u01' });
  await go('/library', 'library-table');
  await shot('01-library-applicable-to-me');
  await page.getByTestId('category-tiles').locator('[data-category="sec"]').click();
  await page.waitForTimeout(800);
  await shot('02-library-infosec-tile');
  await page.getByRole('radio', { name: 'All I can access' }).click();
  await page.waitForTimeout(800);
  await shot('03-library-all-i-can-access');
  await ctx.close();
}

// 2. ⌘K suggestions for POL-IT; search "email" → §3.3 highlighted → clause deep link.
if (step(2)) {
  const { ctx, page, go, shot } = await session({ user: 'u01' });
  await go('/library', 'library-table');
  await page.keyboard.press('Control+K');
  await page.getByRole('dialog').getByRole('combobox').fill('POL-IT');
  await page.getByRole('option', { name: /POL-IT-0012/ }).waitFor();
  await shot('04-cmdk-suggestions');
  await page.keyboard.press('Escape');
  await go('/search?q=email', 'search-results');
  await shot('05-search-email-clause');
  await page.getByTestId('search-results').locator('[data-code="POL-IT-0012"] a').click();
  await page.locator('[id="c3.3"]').waitFor();
  await page.waitForTimeout(700);
  await shot('06-document-clause-3-3-highlighted');
  await ctx.close();
}

// 3. Arabic UI: search "امن المعلومات".
if (step(3)) {
  const { ctx, go, shot } = await session({ user: 'u01', lang: 'ar' });
  await go(`/search?q=${encodeURIComponent('امن المعلومات')}`, 'search-results');
  await shot('07-search-arabic-rtl');
  await go('/documents/POL-IT-0012', 'doc-content');
  await shot('08-document-arabic-rtl');
  await ctx.close();
}

// 4. Omar (compliance, not in Finance approvers): nothing found, direct URL is 404. Reem (assigned) opens it.
if (step(4)) {
  let s = await session({ user: 'u06' });
  await s.page.goto(`${BASE}/search?q=Delegation%20of%20Authority`);
  await s.page.getByText('No results').waitFor();
  await s.shot('09-restricted-search-none');
  await s.page.goto(`${BASE}/documents/POL-FN-0009`);
  await s.page.getByText('Document not found').waitFor();
  await s.shot('10-restricted-direct-url-404');
  await s.ctx.close();
  s = await session({ user: 'u05' });
  await s.go('/documents/POL-FN-0009', 'doc-header');
  await s.shot('11-restricted-assigned-reader-opens', true);
  await s.ctx.close();
}

// 5. Reem: Documents status tiles, "Under revision", translation and attestation columns.
if (step(5)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents', 'documents-table');
  await shot('12-documents-status-tiles');
  await page.getByTestId('status-tiles').locator('[data-status="under_revision"]').click();
  await page.waitForTimeout(800);
  await shot('13-documents-under-revision');
  await ctx.close();
}

// 6. Bulk import: dry run → report (128 / 9 / 5) → import → drafts in Documents.
if (step(6)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/import', 'imp-step-0');
  await shot('14-import-source');
  const run = Date.now().toString(36).toUpperCase().slice(-4);
  const topics = ['Fleet Vehicle', 'Petty Cash', 'Visitor Access', 'Overtime', 'Server Patching', 'Mobile Device', 'Gift Register', 'Archive Handling'];
  const rows = ['"Title (English)","Title (Arabic)","Type code *","Category *","Department code *","Owner e-mail *","Classification","Effective date","Review every (months)"'];
  for (let i = 1; i <= 142; i++) {
    const t = `${topics[i % topics.length]} Guideline ${run}-${i}`;
    let ar = `دليل ${run}-${i}`, owner = 'sara.alqahtani@nour.example', eff = '2025-01-01';
    if (i > 128 && i <= 137) ar = '';                       // 9 warnings: Arabic title missing
    if (i > 137) { if (i % 2) owner = `nobody${i}@nowhere.example`; else eff = ''; } // 5 errors
    rows.push(`"${t}","${ar}","GDL","ops","OPS","${owner}","internal","${eff}","24"`);
  }
  await page.getByTestId('imp-sheet').setInputFiles({ name: 'legacy_policies.csv', mimeType: 'text/csv', buffer: Buffer.from(rows.join('\n'), 'utf8') });
  await page.getByTestId('imp-validate').waitFor();
  await page.waitForFunction(() => !document.querySelector('[data-testid="imp-validate"]')?.hasAttribute('disabled'), null, { timeout: 30000 });
  await shot('15-import-file-ready');
  await page.getByTestId('imp-validate').click();
  await page.getByTestId('imp-counts').waitFor({ timeout: 60000 });
  await shot('16-import-validation-report', true);
  await page.getByTestId('imp-commit').click();
  await page.getByText('Import complete').waitFor({ timeout: 120000 });
  await shot('17-import-complete');
  await go('/documents', 'documents-table');
  await page.getByTestId('list-search').fill(`Guideline ${run}`);
  await page.waitForTimeout(1200);
  await shot('18-imported-drafts-in-documents');
  await ctx.close();
}

// 7. POL-IS-0001 › Related: add "supports STD-IS-0004"; the inverse label shows on STD-IS-0004.
if (step(7)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents/POL-IS-0001', 'doc-header');
  await page.getByRole('tab').nth(1).click();
  await page.getByTestId('add-relation').click();
  await page.getByRole('dialog').getByLabel('Relation').selectOption('supports');
  await page.getByRole('dialog').getByLabel('Document ID').fill('STD-IS-0004');
  await shot('19-related-add-supports');
  await page.getByTestId('add-relation-confirm').click();
  await page.getByTestId('related-list').locator('[data-code="STD-IS-0004"]').waitFor();
  await shot('20-related-added');
  await ctx.close();
}
// 7b. The inverse label on STD-IS-0004 (also runs alone: `node capture.mjs 7b`).
if (step(7) || only === '7b') {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents/STD-IS-0004', 'doc-header');
  await page.getByRole('tab').nth(1).click();
  await page.getByTestId('related-list').locator('[data-code="POL-IS-0001"]').first().waitFor();
  await shot('21-related-inverse-supported-by');
  await ctx.close();
}

// Extra evidence: dark mode, 375 px cards.
if (step(8)) {
  let s = await session({ user: 'u01', theme: 'dark' });
  await s.go('/documents/POL-IT-0012', 'doc-content');
  await s.shot('22-document-dark');
  await s.ctx.close();
  s = await session({ user: 'u01', w: 375, h: 812 });
  await s.go('/library', 'library-cards');
  await s.shot('23-library-375-cards');
  await s.ctx.close();
}

await browser.close();
