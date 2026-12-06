// Runs the M05 demo script (prompt §10) in a real browser and saves screenshots into qa/M05/screens.
//   node qa/M05/capture.mjs [step]   (stack running at http://nour.localhost:5173, API on :8080, collab on :1234)
// Step 4 needs the Postgres container (epms-postgres-1). Step 5 restores STD-IS-0004 v2.2 as a new draft (reseed to repeat).
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const only = process.argv[2];
const browser = await chromium.launch();
const step = (n) => !only || only === String(n);

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(500); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}
const item = (page, label) => page.locator(`.tl-item[data-version="${label}"]`);

// 1. Noura: POL-IT-0012 › Versions tab on the document page, then the full history with class chips and summaries.
if (step(1)) {
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go('/documents/POL-IT-0012', 'doc-content');
  await page.getByRole('tab', { name: 'Versions' }).click();
  await page.getByTestId('version-timeline').waitFor();
  await shot('01-document-versions-tab');
  await page.getByTestId('compare-link').click();
  await page.getByTestId('versions-timeline').waitFor();
  await page.getByTestId('version-compare').waitFor();
  await shot('02-history-timeline', true);
  await ctx.close();
}

// 2. A = v3.1, B = v4.0: the redline shows the MFA change, 2 h → 1 h and the new AI clause, with the summary chips.
if (step(2)) {
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go('/documents/POL-IT-0012/versions', 'versions-timeline');
  await item(page, 'v3.1').getByTestId('pick-a').click();
  await item(page, 'v4.0').getByTestId('pick-b').click();
  await page.getByTestId('redline').waitFor();
  await shot('03-redline-v3.1-v4.0', true);
  await page.getByTestId('changes-only').check();
  await shot('04-redline-changes-only');
  await ctx.close();
}

// 3. Arabic redline, then side by side with aligned rows; also the Arabic UI and dark mode, and a phone.
if (step(3)) {
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go('/documents/POL-IT-0012/versions', 'versions-timeline');
  await page.getByRole('radio', { name: 'ع' }).click();
  await page.getByTestId('redline').waitFor();
  await shot('05-redline-arabic-text', true);
  await page.getByRole('radio', { name: 'Side by side' }).click();
  await page.getByTestId('side-by-side').waitFor();
  await shot('06-side-by-side-arabic', true);
  await page.getByRole('radio', { name: 'EN' }).click();
  await shot('07-side-by-side-english', true);
  await ctx.close();
  const ar = await session({ user: 'u03', lang: 'ar', theme: 'dark' });
  await ar.go('/documents/POL-IT-0012/versions', 'versions-timeline');
  await ar.shot('08-history-ar-dark', true);
  await ar.ctx.close();
  const phone = await session({ user: 'u03', w: 375, h: 812 });
  await phone.go('/documents/POL-IT-0012/versions', 'versions-timeline');
  await phone.page.getByRole('radio', { name: 'Side by side' }).click();
  await phone.shot('09-mobile-side-by-side-tabs', true);
  await phone.ctx.close();
}

// 4. psql as the application role: updating v3.1's summary fails. Then the hash on the lock tooltip.
if (step(4)) {
  const sql = "UPDATE ver.document_version SET change_summary_en = 'tampered' WHERE label = '3.1' AND document_id = (SELECT id FROM lib.document WHERE code = 'POL-IT-0012');";
  let result;
  try {
    // Superuser session switched to the application role: exactly the API's rights, under RLS for the nour tenant.
    result = execFileSync('docker', ['exec', 'epms-postgres-1', 'psql', '-U', 'postgres', '-d', 'epms', '-v', 'ON_ERROR_STOP=1',
      '-c', 'SET ROLE epms_app;', '-c', "SELECT set_config('app.tenant_id', (SELECT id::text FROM kernel.tenant WHERE slug = 'nour'), false);", '-c', sql],
    { encoding: 'utf8', stdio: 'pipe' });
  } catch (e) { result = `${e.stdout ?? ''}${e.stderr ?? ''}`; }
  writeFileSync(path.join(here, 'psql-immutability.txt'), `$ psql -U postgres (SET ROLE epms_app; app.tenant_id = nour) -c "${sql}"\n${result}`);
  console.log('psql:', result.trim().split('\n').pop());
  const { ctx, page, go, shot } = await session({ user: 'u07' });
  await go('/documents/POL-IT-0012/versions', 'versions-timeline');
  await item(page, 'v3.1').getByTestId('hash-lock').hover();
  await page.getByRole('tooltip').first().waitFor({ timeout: 5000 }).catch(() => {});
  await shot('10-hash-lock-tooltip');
  await ctx.close();
}

// 5. Restore v2.2 of STD-IS-0004 (no open revision): the editor opens with the old content and the same keys.
if (step(5)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents/STD-IS-0004/versions', 'versions-timeline');
  const restored = await page.locator('.tl-item[data-status="draft"]').count();
  if (!restored) {
    await shot('11-second-document-history');
    await item(page, 'v2.2').getByTestId('restore').click();
    await page.getByRole('dialog').waitFor();
    await shot('12-restore-confirm');
    await page.getByTestId('restore-confirm').click();
    await page.waitForURL(/\/documents\/STD-IS-0004\/edit$/, { timeout: 20000 });
  } else {
    console.log('v2.2 already restored: re-shooting the editor only');
    await page.goto(BASE + '/documents/STD-IS-0004/edit');
  }
  await page.getByTestId('editor-content').waitFor();
  await page.waitForTimeout(1500);
  await shot('13-restored-draft-in-editor');
  await page.getByRole('tab', { name: 'Change info' }).click();
  await page.getByTestId('change-info').waitFor();
  await shot('14-change-information-panel');
  await go('/documents/STD-IS-0004/versions', 'versions-timeline');
  await shot('15-history-with-restored-draft', true);
  await ctx.close();
}

// 6. VER-06: an employee only sees the published version.
if (step(6)) {
  const { ctx, page, go, shot } = await session({ user: 'u01' });
  await go('/documents/POL-IT-0012', 'doc-content');
  await page.getByRole('tab', { name: 'Versions' }).click();
  await page.getByTestId('version-timeline').waitFor();
  await shot('16-employee-sees-published-only');
  await ctx.close();
}

await browser.close();
