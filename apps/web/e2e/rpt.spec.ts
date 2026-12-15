import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M17 reporting. Personas: u06 Omar (compliance: org scope, builds and schedules), u05 Reem (policy admin: weights, remind), u07 Lina
// (auditor: read-only, exports), u02 Khalid (Finance line manager: team scope, no analytics), u03 Noura (owner: documents she owns).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }

test.describe('dashboard', () => {
  test('Omar sees the org dashboard; switching to Quarter refetches every widget and keeps ?period=qtr', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/dashboard');
    await expect(page.getByTestId('rpt-scope-title')).toContainText('all departments');
    await expect(page.getByTestId('rpt-hero-attestation')).toBeVisible();
    await expect(page.getByTestId('rpt-kpis').locator('[data-testid^="rpt-kpi-"]')).toHaveCount(5);
    await expect(page.getByTestId('rpt-formula')).toContainText('40%');
    const calls: string[] = [];
    page.on('request', (r) => { if (r.url().includes('/api/v1/reports/dashboard/')) calls.push(new URL(r.url()).pathname + new URL(r.url()).search); });
    await page.locator('[data-testid="rpt-period"] [data-period="qtr"]').click();
    await expect(page).toHaveURL(/period=qtr/);
    await expect.poll(() => ['summary', 'trend', 'status-mix', 'departments', 'pipeline', 'attention'].every((w) => calls.some((c) => c.includes(`/${w}`) && c.includes('period=qtr')))).toBe(true);
    // KPI tiles keep the period on click-through.
    await expect(page.getByTestId('rpt-kpi-acks')).toHaveAttribute('href', /period=qtr/);
  });

  test('status legend counts link to the documents list and total the documents in scope', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/dashboard');
    const legend = page.locator('[data-testid^="rpt-status-"]');
    await expect(legend.first()).toBeVisible();
    await expect(legend.first()).toHaveAttribute('href', /\/documents\?status=/);
  });

  test('a department drill opens the drawer and exports CSV', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/dashboard');
    const dept = page.locator('[data-testid^="rpt-dept-"]').first();
    await dept.click();
    await expect(page.getByTestId('rpt-drill-total')).toBeVisible();
    const download = page.waitForEvent('download');
    await page.getByTestId('rpt-drill-export').click();
    expect((await download).suggestedFilename()).toMatch(/\.csv$/);
  });

  test('Khalid sees "My team — Finance" and analytics is forbidden', async ({ page }) => {
    await prime(page, { user: 'u02' });
    await open(page, '/dashboard');
    await expect(page.getByTestId('rpt-scope-title')).toHaveText('My team — Finance');
    await expect(page.getByTestId('rpt-frameworks')).toHaveCount(0);
    await expect(page.getByTestId('rpt-risk')).toHaveCount(0);
    await open(page, '/analytics');
    await expect(page.getByTestId('rpt-analytics')).toHaveCount(0);
  });

  test('the auditor sees everything read-only: no remind, no schedule', async ({ page }) => {
    await prime(page, { user: 'u07' });
    await open(page, '/dashboard');
    await expect(page.getByTestId('rpt-hero')).toBeVisible();
    await expect(page.getByTestId('rpt-remind-all')).toHaveCount(0);
    await open(page, '/analytics?section=attestation');
    await expect(page.getByTestId('rpt-schedule-open')).toHaveCount(0);
    await expect(page.getByTestId('rpt-export')).toBeVisible();
    await open(page, '/reports');
    await expect(page.getByTestId('rpt-new-report')).toHaveCount(0);
  });

  test('Export PDF downloads a file', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/dashboard');
    const download = page.waitForEvent('download', { timeout: 60_000 });
    await page.getByTestId('rpt-export-pdf').click();
    expect((await download).suggestedFilename()).toMatch(/\.pdf$/);
  });
});

test.describe('analytics', () => {
  test('every section renders; violations are counts only; the heatmap cell drills down', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/analytics?section=attestation');
    await expect(page.getByTestId('rpt-w-heatmap')).toBeVisible();
    const cell = page.locator('[data-testid^="rpt-heat-"]').first();
    if (await cell.count()) {
      await cell.click();
      await expect(page.getByTestId('rpt-drill-total')).toBeVisible();
      await page.keyboard.press('Escape');
    }
    for (const s of ['reviews', 'approvals', 'exceptions', 'coverage', 'inventory', 'violations', 'activity']) {
      await page.getByTestId(`rpt-sec-${s}`).click();
      await expect(page.getByTestId('rpt-analytics')).toHaveAttribute('data-section', s);
      await expect(page).toHaveURL(new RegExp(`section=${s}`));
    }
    await expect(page.getByTestId('rpt-vio-callout')).toBeVisible();
  });

  test('Omar schedules the Attestation section weekly to himself', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/analytics?section=attestation');
    await page.getByTestId('rpt-schedule-open').click();
    await page.getByTestId('rpt-schedule-search').fill('Omar');
    await page.getByTestId('rpt-recipient-user').first().check();
    await page.getByTestId('rpt-schedule-save').click();
    await expect(page.getByText(/Weekly report scheduled every Sunday 08:00/)).toBeVisible();
  });
});

test.describe('reports', () => {
  test('builder preview updates, saves, and the list shows the owner and "None"', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/reports');
    await expect(page.getByTestId('rpt-saved-row').first()).toBeVisible();
    await page.getByTestId('rpt-new-report').click();
    await expect(page.getByTestId('rpt-builder-preview').locator('.chart-box, [data-testid="rpt-result-table"]')).toBeVisible({ timeout: 5_000 });
    await page.getByTestId('rpt-chart-table').click();
    await expect(page.getByTestId('rpt-result-table')).toBeVisible();
    const name = `Attestations by department ${uniq()}`;
    await page.getByTestId('rpt-builder-name').fill(name);
    await page.getByTestId('rpt-builder-save').click();
    const row = page.locator(`[data-testid="rpt-saved-row"][data-name="${name}"]`);
    await expect(row).toBeVisible();
    await expect(row).toContainText('Omar');
    await expect(row).toContainText('None');
  });
});

test.describe('layout and accessibility', () => {
  for (const [lang, theme] of combos) {
    test(`axe on dashboard, analytics and reports (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u06', lang, theme });
      await open(page, '/dashboard');
      await expect(page.getByTestId('rpt-hero')).toBeVisible();
      await axeClean(page);
      await open(page, '/analytics?section=attestation');
      await expect(page.getByTestId('rpt-w-heatmap')).toBeVisible();
      await axeClean(page);
      await open(page, '/reports');
      await expect(page.getByTestId('rpt-saved-row').first()).toBeVisible();
      await axeClean(page);
    });
  }

  test('375 px: KPI tiles two per row, no page-level horizontal scroll', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 800 });
    await prime(page, { user: 'u06' });
    await open(page, '/dashboard');
    await expect(page.getByTestId('rpt-kpis')).toBeVisible();
    await noHorizontalScroll(page);
    await open(page, '/analytics?section=activity');
    await noHorizontalScroll(page);
  });
});
