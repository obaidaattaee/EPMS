import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, type Lang, type Theme } from './helpers';

// M19 operator console (apps/operator on :5174). Dev operator identity via X-Dev-Operator: the image is built with
// VITE_DEV_ROUTES=true and the API runs with DevAuth (CI/E2E stacks only). Same Playwright project, its own origin.
const OPERATOR = process.env.EPMS_E2E_OPERATOR_URL ?? 'http://operator.localhost:5174';
const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];

test.use({ baseURL: OPERATOR, extraHTTPHeaders: { 'X-Dev-Operator': 'faris' } });

async function prime(page: Page, lang: Lang = 'en', theme: Theme = 'light') {
  await page.addInitScript(({ lang, theme }) => {
    localStorage.setItem('epms.devOperator', 'faris');
    localStorage.setItem('epms.lang', lang);
    localStorage.setItem('epms.theme', theme);
  }, { lang, theme });
}
const ready = (page: Page) => expect(page.getByTestId('page-title')).not.toBeEmpty();

test('tenants: eight seeded tenants, the charts and the hero stats; usage only', async ({ page }) => {
  await prime(page);
  await page.goto('/tenants');
  await ready(page);
  expect(await page.getByTestId('op-tenant-row').count()).toBeGreaterThanOrEqual(8);
  await expect(page.getByTestId('op-hero-stats')).not.toContainText('—');
  await expect(page.getByRole('img', { name: 'Users by region' })).toBeVisible();
  await page.locator('[data-testid="op-tenant-row"][data-slug="nour"]').click();
  await expect(page).toHaveURL(/\/tenants\/[0-9a-f-]{36}$/);
  await expect(page.getByTestId('op-kpis')).toBeVisible();
});

test('wizard: a taken subdomain blocks Next; a new one provisions the tenant', async ({ page }) => {
  const slug = `e2e${Date.now().toString(36)}`;
  await prime(page);
  await page.goto('/tenants/new');
  await ready(page);
  await page.getByTestId('op-new-name').fill(`E2E ${slug}`);
  await page.getByTestId('op-new-legal').fill(`E2E ${slug} LLC`);
  await page.getByTestId('op-new-next').click();
  await page.getByTestId('op-region-ksa').click();
  await page.getByTestId('op-new-next').click();
  await page.getByTestId('op-plan-enterprise').click();
  await page.getByTestId('op-new-next').click();
  await page.getByTestId('op-new-sub').fill('nour');
  await expect(page.getByTestId('op-sub-status')).toHaveAttribute('data-state', 'taken');
  await expect(page.getByTestId('op-new-next')).toBeDisabled();
  await page.getByTestId('op-new-sub').fill('operator');
  await expect(page.getByTestId('op-sub-status')).toHaveAttribute('data-state', 'reserved');
  await page.getByTestId('op-new-sub').fill(slug);
  await expect(page.getByTestId('op-sub-status')).toHaveAttribute('data-state', 'available');
  await page.getByTestId('op-new-admin').fill(`admin@${slug}.example`);
  await page.getByTestId('op-new-next').click();
  await page.getByTestId('op-new-next').click();
  await expect(page.getByTestId('op-new-done')).toContainText('Tenant created', { timeout: 120_000 });
});

test('flags: turning AI assistant off for Nour asks a reason and hides Ask AI in the tenant', async ({ page, browser }) => {
  await prime(page);
  await page.goto('/tenants');
  await page.locator('[data-testid="op-tenant-row"][data-slug="nour"]').click();
  const sw = page.getByTestId('op-flag-ai.assistant');
  const wasOn = await sw.isChecked();
  await sw.click();
  await page.getByTestId('op-flag-reason').fill('E2E flag check');
  await page.getByTestId('op-flag-confirm').click();
  await expect(page.locator('[data-flag="ai.assistant"]').getByTestId('op-override')).toBeVisible();
  const tenant = await browser.newPage({ baseURL: 'http://nour.localhost:5173' });
  await tenant.addInitScript(() => { localStorage.setItem('epms.devUser', 'u06'); });
  await tenant.goto('/tasks');
  if (wasOn) await expect(tenant.locator('button.ai-glow')).toHaveCount(0);
  await tenant.close();
  // Put it back.
  await page.getByTestId('op-flag-ai.assistant').click();
  await page.getByTestId('op-flag-reason').fill('E2E restore');
  await page.getByTestId('op-flag-confirm').click();
});

test('terminate: Start termination stays disabled until the name matches exactly', async ({ page }) => {
  await prime(page);
  await page.goto('/tenants');
  await page.locator('[data-testid="op-tenant-row"][data-slug="horizon"]').click();
  await page.getByTestId('op-terminate').click();
  await expect(page).toHaveURL(/modal=term/);
  await page.getByTestId('op-term-name').fill('horizon');
  await expect(page.getByTestId('op-term-start')).toBeDisabled();
  await page.keyboard.press('Escape');
});

test('access: a new request appears as pending; the tenant approves it elsewhere (ten.spec)', async ({ page }) => {
  await prime(page);
  await page.goto('/access');
  await ready(page);
  await page.getByTestId('op-access-new').click();
  await page.getByTestId('op-access-send').click();
  await expect(page.getByText(/at least 10 characters/)).toBeVisible();
  await page.getByTestId('op-access-tenant').selectOption({ label: 'Nour Holding Co.' });
  await page.getByTestId('op-access-reason').fill('Support ticket #4471 — slow search');
  await page.getByTestId('op-access-send').click();
  await expect(page.locator('[data-testid="op-access-row"][data-status="pending"]').first()).toBeVisible();
});

test('health: services with 90 daily bars and the incidents list', async ({ page }) => {
  await prime(page);
  await page.goto('/health');
  await expect(page.getByTestId('op-health-banner')).toBeVisible();
  await expect(page.getByTestId('op-service')).toHaveCount(6);
  await expect(page.getByTestId('op-service').first().locator('.uptime i')).toHaveCount(90);
});

for (const [lang, theme] of combos) {
  test(`operator screens pass axe and fit 375 px (${lang}, ${theme})`, async ({ page }) => {
    await prime(page, lang, theme);
    for (const path of ['/tenants', '/tenants/new', '/plans', '/access', '/health']) {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(path);
      await ready(page);
      await axeClean(page);
      await page.setViewportSize({ width: 375, height: 800 });
      await noHorizontalScroll(page);
    }
  });
}
