// Captures the M00 demo-script screenshots into qa/M00/screens.
//   node qa/M00/capture.mjs   (stack running at http://nour.localhost:5173)
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const out = path.join(path.dirname(fileURLToPath(import.meta.url)), 'screens');
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';

const browser = await chromium.launch();
async function shot(name, { user = 'u01', lang = 'en', theme = 'light', url = '/tasks', w = 1440, h = 900, act } = {}) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  await page.goto(BASE + url);
  await page.getByTestId('page-title').waitFor();
  await page.waitForTimeout(700);
  if (act) await act(page);
  await page.screenshot({ path: path.join(out, `${name}.png`) });
  console.log('saved', name);
  await ctx.close();
}

if (!process.env.ONLY_MOBILE) {
await shot('01-tasks-sara-en-light');
await shot('02-tasks-sara-ar-light', { lang: 'ar' });
await shot('03-tasks-sara-ar-dark', { lang: 'ar', theme: 'dark' });
await shot('04-tasks-sara-en-dark', { theme: 'dark' });
await shot('05-reem-policy-admin-en', { user: 'u05' });
await shot('06-avatar-dev-identities', { act: async (p) => { await p.getByTestId('avatar-menu').click(); await p.waitForTimeout(300); } });
await shot('07-design-kit-en-light', { url: '/dev/design-kit' });
await shot('08-design-kit-ar-dark', { url: '/dev/design-kit', lang: 'ar', theme: 'dark' });
await shot('09-design-kit-charts', { url: '/dev/design-kit', act: async (p) => { await p.locator('[data-section="charts"]').scrollIntoViewIfNeeded(); await p.waitForTimeout(900); } });
await shot('10-sample-create-toast', { user: 'u06', url: '/dev/sample', act: async (p) => {
  await p.getByRole('textbox', { name: 'Code', exact: true }).fill(`DEMO-${Date.now().toString(36).toUpperCase()}`);
  await p.getByRole('textbox', { name: 'Name', exact: true }).fill('Demo item');
  await p.getByRole('button', { name: 'Create' }).click();
  await p.getByText('Item created').waitFor();
} });
await shot('11-sample-validation-ar', { user: 'u06', url: '/dev/sample', lang: 'ar', act: async (p) => {
  await p.getByRole('button', { name: 'إنشاء' }).click();
  await p.waitForTimeout(800);
} });
await shot('12-sample-eicar-rejected', { user: 'u06', url: '/dev/sample', act: async (p) => {
  await p.getByRole('button', { name: 'Upload EICAR test file' }).click();
  await p.locator('[data-testid="file-status"][data-status="rejected"]').waitFor({ timeout: 30000 });
  await p.getByTestId('file-status').scrollIntoViewIfNeeded();
} });
await shot('13-sample-pdf-clean-audit', { user: 'u06', url: '/dev/sample', act: async (p) => {
  await p.getByTestId('file-input').setInputFiles({ name: 'policy.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n% demo\n%%EOF') });
  await p.locator('[data-testid="file-status"][data-status="clean"]').waitFor({ timeout: 30000 });
  await p.getByRole('button', { name: 'Verify chain' }).click();
  await p.getByTestId('audit-result').waitFor();
  await p.getByTestId('audit-result').scrollIntoViewIfNeeded();
} });
await shot('14-forbidden-deep-link', { url: '/audit' });
await shot('15-not-found', { url: '/no-such-page' });
await shot('16-command-palette', { act: async (p) => { await p.keyboard.press('Control+K'); await p.waitForTimeout(400); } });
}
await shot('17-mobile-en', { w: 390, h: 844 });
await shot('18-mobile-drawer-ar', { w: 390, h: 844, lang: 'ar', act: async (p) => {
  await p.getByRole('button', { name: /القائمة|menu/i }).first().click(); await p.waitForTimeout(400);
} });
await browser.close();
