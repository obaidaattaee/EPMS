// Captures the M01 demo-script screenshots into qa/M01/screens.
//   node qa/M01/capture.mjs   (stack running at http://nour.localhost:5173, API on :8080)
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const out = path.join(path.dirname(fileURLToPath(import.meta.url)), 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';

const browser = await chromium.launch();
async function shot(name, { user = 'u09', lang = 'en', theme = 'light', url = '/users', w = 1440, h = 900, full = false, act, wait = 'page-title' } = {}) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  await page.goto(BASE + url);
  await page.getByTestId(wait).first().waitFor();
  await page.waitForTimeout(900);
  if (act) await act(page);
  await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full });
  console.log('saved', name);
  await ctx.close();
}

// 1. Sign-in page
await shot('01-login-en-light', { user: '', url: '/login', wait: 'sso-btn' });
await shot('02-login-ar-dark', { user: '', url: '/login', lang: 'ar', theme: 'dark', wait: 'sso-btn' });
await shot('03-login-ip-blocked', { user: '', url: '/login?error=ip_not_allowed', wait: 'ip-blocked' });
// 2–3. Menus by role
await shot('04-sara-employee-menu', { user: 'u01', url: '/tasks' });
await shot('05-external-vendor-menu', { user: 'u10', url: '/tasks' });
// 4. Users
await shot('06-users-en', { url: '/users', wait: 'user-kpis' });
await shot('07-users-invite-modal', { url: '/users', wait: 'user-kpis', act: async (p) => {
  await p.getByTestId('invite-user').click();
  await p.getByTestId('user-name-en').fill('Demo Invitee');
  await p.getByTestId('user-email').fill('demo.invitee@nour.example');
  await p.waitForTimeout(400);
} });
await shot('08-users-effective-permissions', { url: '/users', wait: 'user-kpis', act: async (p) => {
  await p.getByRole('row').nth(1).getByRole('button', { name: 'Effective permissions' }).click();
  await p.getByTestId('effective-permissions').waitFor();
  await p.waitForTimeout(500);
} });
await shot('09-users-ar-dark', { url: '/users', lang: 'ar', theme: 'dark', wait: 'user-kpis' });
await shot('10-users-375', { url: '/users', w: 375, h: 812, wait: 'user-kpis', full: true });
// 5. Roles
await shot('11-roles-editor', { url: '/roles', wait: 'role-editor' });
await shot('12-roles-compare-matrix', { url: '/roles', wait: 'role-editor', act: async (p) => {
  await p.getByText('Compare roles', { exact: true }).click();
  await p.getByTestId('role-matrix').waitFor();
  await p.waitForTimeout(500);
} });
await shot('13-roles-sod-off-reason', { url: '/roles', wait: 'role-editor', act: async (p) => {
  await p.getByTestId('sod-card').scrollIntoViewIfNeeded();
  await p.getByTestId('sod-switch').click();
  await p.getByTestId('sod-reason').fill('Small team during the audit window');
  await p.waitForTimeout(400);
} });
await shot('14-roles-ar', { url: '/roles', lang: 'ar', wait: 'role-editor' });
// 6. Import users with an assignment rule
const csv = 'email,name_en,org_unit_code\n' + [1, 2, 3].map((i) => `capture.${Date.now().toString(36)}.${i}@nour.example,Capture ${i},${i === 3 ? 'HR' : 'FIN'}`).join('\n') + '\nbad-email,Bad Row,FIN\n';
await shot('16b-import-done', { url: '/user-import', wait: 'uimp-next', act: async (p) => {
  await p.getByTestId('uimp-next').click();
  await p.locator('input[type=file]').setInputFiles({ name: 'users.csv', mimeType: 'text/csv', buffer: Buffer.from(csv) });
  await p.waitForFunction(() => !document.querySelector('[data-testid=uimp-next]')?.hasAttribute('disabled'), null, { timeout: 30000 });
  await p.getByTestId('uimp-next').click();
  await p.getByTestId('uimp-next').click();
  await p.getByTestId('uimp-add-rule').click();
  await p.getByLabel('Value').selectOption('FIN');
  await p.getByLabel('Role', { exact: true }).selectOption('manager');
  await p.getByLabel('Default role for new users').selectOption('employee');
  await p.waitForTimeout(300);
  await p.screenshot({ path: path.join(out, '15-import-rules.png') });
  await p.getByTestId('uimp-next').click();
  await p.getByTestId('uimp-counts').waitFor();
  await p.waitForTimeout(500);
  await p.screenshot({ path: path.join(out, '16-import-dry-run.png') });
  await p.getByTestId('uimp-next').click();
  await p.getByTestId('uimp-commit').click();
  await p.getByText('Import finished').waitFor({ timeout: 60000 });
  await p.waitForTimeout(400);
  console.log('saved 15-import-rules, 16-import-dry-run');
} });
// 7. Security
await shot('17-security-idps', { url: '/security?section=idp', wait: 'idp-section' });
await shot('18-security-idp-wizard', { url: '/security?section=idp', wait: 'idp-section', act: async (p) => {
  await p.getByTestId('idp-add').click();
  await p.waitForTimeout(500);
} });
await shot('19-security-ip-lockout-warning', { url: '/security?section=sess', wait: 'policy-sess', act: async (p) => {
  await p.getByTestId('ip-allowlist').fill('10.20.0.0/16');
  await p.getByTestId('lockout-warning').waitFor();
} });
await shot('20-security-mfa-ar-dark', { url: '/security?section=mfa', lang: 'ar', theme: 'dark', wait: 'policy-mfa' });
// 8. Profile
await shot('21-profile-en', { user: 'u05', url: '/profile', wait: 'pref-save', full: true });
await shot('22-profile-ar', { user: 'u05', url: '/profile', lang: 'ar', wait: 'pref-save' });

await browser.close();
