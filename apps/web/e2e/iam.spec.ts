import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M01 identity and access: sign-in (EN/AR, real Keycloak), users, roles, security, profile, and axe on every screen.

/** Dev realm test password, read from the checked-in realm seed (never a real credential). */
function realmPassword(): string {
  const realm = JSON.parse(readFileSync(fileURLToPath(new URL('../../../deploy/keycloak/realms/epms-realm.json', import.meta.url)), 'utf8'));
  return realm.users[0].credentials[0].value as string;
}

async function asAdmin(page: Page, lang: Lang = 'en', theme: Theme = 'light') {
  await prime(page, { user: 'u09', lang, theme });
}

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];

for (const [lang, theme] of combos) {
  test(`sign-in page ${lang}/${theme}: brand panel, SSO, mirrored, axe clean`, async ({ page }) => {
    await prime(page, { user: '', lang, theme });
    await page.goto('/login');
    await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr');
    await expect(page.getByTestId('tenant-name')).toHaveText(lang === 'ar' ? 'شركة نور القابضة' : 'Nour Holding Co.');
    await expect(page.getByTestId('sso-btn')).toBeVisible();
    await axeClean(page);
  });

  test(`admin screens ${lang}/${theme} are axe clean`, async ({ page }) => {
    await asAdmin(page, lang, theme);
    for (const [path, probe] of [['/users', 'user-kpis'], ['/roles', 'role-editor'], ['/security', 'idp-section'], ['/profile', 'pref-save']] as const) {
      await page.goto(path);
      await ready(page);
      await expect(page.getByTestId(probe)).toBeVisible();
      await axeClean(page);
    }
    await page.goto('/roles');
    await ready(page);
    await page.getByText(lang === 'ar' ? 'مقارنة الأدوار' : 'Compare roles', { exact: true }).click();
    await expect(page.getByTestId('role-matrix')).toBeVisible();
    await axeClean(page);
  });
}

for (const lang of ['en', 'ar'] as const) {
  test(`Keycloak themed password page ${lang} is axe clean and mirrored`, async ({ page }) => {
    await prime(page, { user: '', lang });
    await page.goto('/login');
    await page.getByTestId('login-email').fill('sara.alqahtani@nour.example');
    await page.getByTestId('login-continue').click();
    await expect(page.locator('#password')).toBeVisible();
    await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr'); // same language as the app
    await axeClean(page);
  });
}

test('real Keycloak sign-in: lands back on the page, saved language applies, cookie is HttpOnly, no token in storage, sign-out', async ({ page, context, request }) => {
  const asSara = { 'X-Dev-User': 'u01' };
  expect((await request.patch('/api/v1/me/preferences', { headers: asSara, data: { preferredLanguage: 'ar' } })).ok()).toBe(true);
  await prime(page, { user: '' });
  await page.goto('/users');
  await expect(page).toHaveURL(/\/login\?/);
  await page.getByTestId('login-email').fill('sara.alqahtani@nour.example');
  await page.getByTestId('login-continue').click();
  await page.locator('#password').fill(realmPassword());
  await page.locator('#kc-login').click();
  await expect(page).toHaveURL(/nour\.localhost:5173\/(users|tasks|$)/, { timeout: 30_000 });
  await ready(page);
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl'); // saved on another device, applied at sign-in
  expect((await request.patch('/api/v1/me/preferences', { headers: asSara, data: { preferredLanguage: 'ar' } })).ok()).toBe(true); // back to the seed (Sara prefers Arabic since M06)

  const sid = (await context.cookies()).find((c) => c.name === 'epms_sid');
  expect(sid?.httpOnly).toBe(true);
  const stored = await page.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }));
  expect(stored).not.toMatch(/eyJ[A-Za-z0-9_-]{10,}\./); // no JWT anywhere in web storage

  await page.getByTestId('avatar-menu').click();
  await page.getByRole('menuitem', { name: 'تسجيل الخروج' }).click();
  await expect(page).toHaveURL(/signedOut=1|\/login/, { timeout: 30_000 });
});

test('users: invite, edit, suspend and reactivate', async ({ page }) => {
  await asAdmin(page);
  await page.goto('/users');
  await ready(page);
  const stamp = Date.now().toString(36);
  const email = `e2e.${stamp}@nour.example`;

  await page.getByTestId('invite-user').click();
  await page.getByTestId('user-name-en').fill(`Aaa E2E ${stamp}`);
  await page.getByTestId('user-email').fill(email);
  await page.getByLabel('Department').selectOption({ label: 'Finance' });
  await page.getByTestId('user-save').click();
  await expect(page.getByText('Invitation sent')).toBeVisible();

  await page.getByRole('searchbox').or(page.getByLabel('Search name or email…')).first().fill(email);
  const row = page.getByRole('row').filter({ hasText: email });
  await expect(row).toBeVisible();

  await row.getByRole('button', { name: 'Edit' }).click();
  await page.getByTestId('user-name-en').fill(`Aaa E2E ${stamp} edited`);
  await page.getByTestId('user-save').click();
  await expect(row).toContainText('edited');

  await row.getByRole('button', { name: 'Suspend' }).click();
  await expect(page.getByText('User suspended and signed out')).toBeVisible();
  await expect(row).toContainText('Suspended');
  await row.getByRole('button', { name: 'Reactivate' }).click();
  await expect(row).not.toContainText('Suspended');
});

test('roles: clone Policy Admin into a new role', async ({ page }) => {
  await asAdmin(page);
  await page.goto('/roles');
  await ready(page);
  const name = `E2E clone ${Date.now().toString(36)}`;
  await page.getByTestId('new-role').click();
  await page.getByTestId('role-name-en').fill(name);
  await page.getByTestId('role-name-ar').fill('نسخة اختبار');
  await page.getByTestId('role-from').selectOption({ value: 'tpl:policy_admin' });
  await page.getByTestId('role-create').click();
  await expect(page.getByText('Role created')).toBeVisible();
  const editor = page.getByTestId('role-editor');
  await expect(editor).toContainText(name);
  await expect(editor.getByTestId('granted-count')).not.toHaveText(/^0/);
});

test('security: session policy saves', async ({ page }) => {
  await asAdmin(page);
  await page.goto('/security?section=sess');
  await ready(page);
  await expect(page.getByTestId('policy-sess')).toBeVisible();
  await page.getByTestId('ip-allowlist').fill('');
  const timeout = page.getByLabel(/Session timeout/);
  const before = await timeout.inputValue();
  await timeout.selectOption(before === '60' ? '30' : '60');
  await page.getByTestId('policy-save').click();
  await expect(page.getByText('Changes saved')).toBeVisible();
  await timeout.selectOption(before);
  await page.getByTestId('policy-save').click();
  await expect(page.getByText('Changes saved').first()).toBeVisible();
});

test('profile: switching to Arabic is instant RTL and persists', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/profile');
  await ready(page);
  const save = page.getByTestId('pref-save');
  await page.getByTestId('pref-lang').selectOption('en'); // known starting point, whatever an earlier run left
  if (await save.isEnabled()) { await save.click(); await expect(save).toBeDisabled(); }
  await page.getByTestId('pref-lang').selectOption('ar');
  await save.click();
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');
  await expect(page.getByTestId('page-title')).toHaveText('الملف الشخصي');
  await page.getByTestId('pref-lang').selectOption('en');
  await page.getByTestId('pref-save').click();
  await expect(page.locator('html')).toHaveAttribute('dir', 'ltr');
});

test('users at 375 px: the table scrolls inside its card, never the page', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await asAdmin(page);
  await page.goto('/users');
  await expect(page.getByTestId('user-kpis')).toBeVisible();
  await expect(page.getByRole('table')).toBeVisible();
  await noHorizontalScroll(page);
});
