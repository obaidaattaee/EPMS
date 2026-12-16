import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M20 integrations & public API. Personas: u09 Abdullah (tenant admin: config.org, security, people import), u01 Sara (employee).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }

test.describe('connected apps', () => {
  test('Abdullah connects Teams: the secret is write-only and shows as saved afterwards', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/integrations?section=apps');
    await expect(page.locator('[data-section="apps"]')).toHaveAttribute('aria-current', 'page');
    const teams = page.locator('[data-testid="int-app"][data-kind="teams"]');
    await expect(teams).toBeVisible();
    await expect(page.locator('[data-testid="int-app"][data-kind="jira"]')).toBeVisible();
    await teams.getByTestId('int-app-open').click();
    const drawer = page.getByTestId('int-drawer');
    await expect(drawer).toHaveAttribute('data-kind', 'teams');
    await page.getByTestId('int-f-appId').fill('2f1c7a9e-0000-4000-8000-000000000001');
    await page.getByTestId('int-f-azureTenantId').fill('9a8b7c6d-0000-4000-8000-000000000002');
    await page.getByTestId('int-f-appPassword').fill(`e2e-${Date.now()}`);
    await page.getByTestId('int-save').click();
    await expect(page.getByText('Saved', { exact: true }).first()).toBeVisible();
    await expect(page.getByTestId('int-f-appPassword')).toHaveValue('');
    await expect(drawer.getByText('Saved — enter a new value to replace')).toBeVisible();
  });
});

test.describe('API clients and webhooks', () => {
  test('a new client shows its secret once, later only the last 4; rotate shows a new secret once', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/integrations?section=api');
    const name = `E2E client ${Date.now()}`;
    await page.getByTestId('int-api-new').click();
    await page.getByTestId('int-api-name').fill(name);
    // The plain tenant admin can only give a client access they hold (users.manage → directory.read); documents.read would be refused.
    await page.getByTestId('int-scope-directory.read').check();
    await page.getByTestId('int-api-create').click();
    const secret = (await page.getByTestId('int-secret-value').textContent())!.trim();
    expect(secret.length).toBeGreaterThan(8);
    await expect(page.getByText(/won.t be shown again/)).toBeVisible();
    await page.getByTestId('int-secret-done').click();
    const row = page.getByTestId('int-api-row').filter({ hasText: name });
    await expect(row.getByTestId('int-api-last4')).toHaveText(`••••••••${secret.slice(-4)}`);
    await expect(page.getByText(secret)).toHaveCount(0);

    await row.getByTestId('int-api-rotate').click();
    await page.getByTestId('confirm-ok').click();
    const rotated = (await page.getByTestId('int-secret-value').textContent())!.trim();
    expect(rotated).not.toBe(secret);
    await page.getByTestId('int-secret-done').click();
    await expect(row.getByTestId('int-api-last4')).toHaveText(`••••••••${rotated.slice(-4)}`);

    await row.getByTestId('int-api-revoke').click();
    await page.getByTestId('confirm-ok').click();
    await expect(row.getByTestId('int-api-revoked')).toBeVisible();
  });

  test('adds a webhook with a wildcard group, sees the signing secret once, sends a test and replays from the deliveries drawer', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/integrations?section=hooks');
    const url = `https://hooks.example.com/epms-${Date.now()}`;
    await page.getByTestId('int-hook-new').click();
    await page.getByTestId('int-hook-url').fill(url);
    await page.getByTestId('int-ev-exception.*').check();
    await expect(page.getByTestId('int-hook-events').locator('[data-testid^="int-ev-exception."]:not([data-testid="int-ev-exception.*"])').first()).toBeChecked();
    await page.getByTestId('int-hook-save').click();
    await expect(page.getByTestId('int-secret-value')).not.toBeEmpty();
    await page.getByTestId('int-secret-done').click();
    const row = page.getByTestId('int-hook-row').filter({ hasText: url });
    await expect(row).toContainText('exception.*');

    await row.getByTestId('int-hook-open').click();
    const drawer = page.getByTestId('int-deliveries');
    await expect(drawer).toBeVisible();
    await page.getByTestId('int-hook-test').click();
    await expect(page.getByText('Test event sent')).toBeVisible();
    await expect(drawer.getByTestId('int-dl-row').first()).toBeVisible();
    await page.keyboard.press('Escape');

    // The seeded webhook has failed deliveries in the last 14 days: replay them.
    const seeded = page.getByTestId('int-hook-row').filter({ has: page.locator('[data-testid="int-hook-replay"]:not([disabled])') }).first();
    await seeded.getByTestId('int-hook-replay').click();
    await page.getByTestId('int-hook-since').selectOption('336');
    await page.getByTestId('confirm-ok').click();
    await expect(page.getByText(/queued again/)).toBeVisible();
  });

  test('directory connectors list the four kinds and open the five-step wizard', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/integrations?section=directories');
    await expect(page.getByTestId('int-dir')).toHaveCount(4);
    await page.locator('[data-testid="int-dir"][data-kind="ldap"]').getByTestId('int-dir-configure').click();
    const wizard = page.getByTestId('int-dir-wizard');
    await expect(wizard).toHaveAttribute('data-kind', 'ldap');
    await expect(page.getByTestId('int-dir-f-port')).toHaveValue('636');
    for (let i = 0; i < 4; i++) await page.getByTestId('int-dir-next').click();
    await expect(page.getByTestId('int-dir-dry')).toBeVisible();
  });

  test('employees get the forbidden state', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/integrations');
    await expect(page.getByText(/don.t have access|no access/i)).toBeVisible();
    await open(page, '/hr-sync');
    await expect(page.getByText(/don.t have access|no access/i)).toBeVisible();
  });
});

test.describe('HR sync', () => {
  test('runs a sync and fixes a failed row with a manual override', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/hr-sync');
    await expect(page.getByTestId('hr-last')).toBeVisible();
    await expect(page.getByTestId('hr-source-line')).toContainText(/Source:/);
    await page.getByTestId('hr-run').click();
    await expect(page.getByText(/Sync started|already running/)).toBeVisible();

    await page.getByTestId('hr-f-status').selectOption('failed');
    const failed = page.getByTestId('hr-row').first();
    await expect(failed).toHaveAttribute('data-status', 'failed');
    await failed.getByTestId('hr-override').click();
    await expect(page.getByTestId('hr-override-modal')).toBeVisible();
    await page.getByTestId('hr-ov-managerEmail').fill('abdullah@nour.example');
    await page.getByTestId('hr-apply').click();
    await expect(page.getByText('Override applied')).toBeVisible();
  });

  test('the source drawer previews the first rows of the file', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/hr-sync');
    await page.getByTestId('hr-configure').click();
    await expect(page.getByTestId('hr-source')).toBeVisible();
    await page.getByTestId('hr-src-test').click();
    await expect(page.getByTestId('int-test-ok').or(page.getByTestId('int-test-fail'))).toBeVisible();
  });
});

test.describe('security › SCIM', () => {
  test('creates a SCIM token shown once, then revokes it', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/security?section=idp');
    const card = page.getByTestId('scim-card');
    await expect(card.getByTestId('scim-base')).toContainText('/scim/v2');
    const name = `E2E SCIM ${Date.now()}`;
    await page.getByTestId('scim-new').click();
    await page.getByTestId('scim-name').fill(name);
    await page.getByTestId('scim-create').click();
    const token = (await page.getByTestId('int-secret-value').textContent())!.trim();
    await page.getByTestId('int-secret-done').click();
    const row = card.getByTestId('scim-row').filter({ hasText: name });
    await expect(row).toContainText(token.slice(-4));
    await row.getByTestId('scim-revoke').click();
    await page.getByTestId('confirm-ok').click();
    await expect(row).toContainText('Revoked');
  });
});

for (const [lang, theme] of combos) {
  test(`integrations and HR sync render in ${lang}/${theme} without axe violations`, async ({ page }) => {
    await prime(page, { user: 'u09', lang, theme });
    for (const path of ['/integrations?section=apps', '/integrations?section=api', '/integrations?section=hooks', '/integrations?section=directories', '/hr-sync']) {
      await open(page, path);
      expect(await page.evaluate(() => document.documentElement.dir)).toBe(lang === 'ar' ? 'rtl' : 'ltr');
      await expect(page.locator('.skel')).toHaveCount(0);
      await axeClean(page);
    }
    // Secrets, URLs and client IDs stay left-to-right in Arabic.
    await open(page, '/integrations?section=api');
    const id = page.getByTestId('int-api-row').first().locator('.mono').first();
    if (await id.count()) await expect(id).toHaveAttribute('dir', 'ltr');
  });
}

for (const width of [1440, 375]) {
  test(`integrations and HR sync fit at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await prime(page, { user: 'u09', lang: width === 375 ? 'ar' : 'en' });
    await open(page, '/integrations?section=hooks');
    await expect(page.getByTestId('int-hooks')).toBeVisible();
    await noHorizontalScroll(page);
    if (width === 375) {
      // The section menu becomes a row of chips.
      expect(await page.locator('.secmenu').evaluate((el) => getComputedStyle(el).flexDirection)).toBe('row');
    }
    await open(page, '/hr-sync');
    await expect(page.getByTestId('hr-log')).toBeVisible();
    await noHorizontalScroll(page);
  });
}

test.describe('chat linking', () => {
  test('an invalid link token shows the expired state; the profile lists linked chat apps', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await page.goto('/link-chat?token=not-a-real-token');
    await page.getByTestId('link-chat-confirm').click();
    await expect(page.getByTestId('link-chat')).toContainText(/expired or is invalid/);
    await open(page, '/profile');
    await expect(page.getByTestId('chat-links')).toBeVisible();
  });
});
