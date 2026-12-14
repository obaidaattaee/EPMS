import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M15 frameworks & mapping. Personas: u06 Omar (compliance: manages frameworks and every mapping), u07 Lina (auditor: reads),
// u03 Noura (owner: maps her own documents from the editor), u01 Sara (employee: no access). Writes go to frameworks created here,
// except one AI suggestion that is accepted; the seeded numbers (CSCF 72%, 54 controls) are only read.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => `${Date.now().toString(36).slice(-4)}${Math.random().toString(36).slice(2, 4)}`.toUpperCase();
const fixture = (name: string) => fileURLToPath(new URL(`../../../backend/tests/fixtures/frameworks/${name}`, import.meta.url));

async function open(page: Page, url: string) { await page.goto(url); await ready(page); }

test.describe('frameworks', () => {
  test('the seeded frameworks show readiness from the mockup', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/frameworks');
    const cscf = page.locator('[data-testid="cmp-fw-card"][data-short="CSCF"]');
    await expect(cscf).toContainText('72%');
    await expect(cscf.getByTestId('cmp-fw-controls')).toContainText('54');
    await expect(page.locator('[data-testid="cmp-fw-card"][data-short="QMS"]')).toHaveAttribute('data-active', 'false');

    await cscf.getByTestId('cmp-fw-open').click();
    await expect(page.getByTestId('cmp-framework')).toBeVisible();
    await expect(page.getByTestId('cmp-fw-chips')).toContainText('28');
    await page.getByRole('tab', { name: 'Version change log' }).click();
    await expect(page).toHaveURL(/tab=changes/);
    await expect(page.getByTestId('cmp-change')).toHaveCount(3);
    await page.getByRole('tab', { name: 'Domains' }).click();
    await expect(page.getByTestId('cmp-domain')).toHaveCount(5);
  });

  test('add a framework, a domain and an English-only control, then deactivate it', async ({ page }) => {
    const short = `E2E${uniq()}`;
    await prime(page, { user: 'u06' });
    await open(page, '/frameworks');
    await page.getByTestId('cmp-add').click();
    await page.getByTestId('cmp-f-name-en').fill(`E2E framework ${short}`);
    await page.getByTestId('cmp-f-authority').fill('E2E authority');
    await page.getByTestId('cmp-f-version').fill('1.0');
    const shortField = page.getByLabel('Short code');
    if (await shortField.count()) await shortField.fill(short);
    await page.getByTestId('cmp-add-save').click();
    await expect(page).toHaveURL(/\/frameworks\/[0-9a-f-]{36}/);

    await page.getByTestId('cmp-add-control').click();
    await page.getByTestId('cmp-ctl-code').fill('CCS-1-1');
    await page.getByRole('dialog').getByLabel('New domain name').fill('Governance');
    await page.getByTestId('cmp-ctl-title').fill('Cloud governance policy');
    await page.getByTestId('cmp-ctl-save').click();
    const row = page.locator('[data-testid="cmp-ctl-row"][data-code="CCS-1-1"]');
    await expect(row).toBeVisible();
    await expect(row.getByTestId('cmp-no-arabic')).toBeVisible();

    await open(page, '/frameworks');
    const card = page.locator('[data-testid="cmp-fw-card"]', { hasText: short });
    await card.getByTestId('cmp-fw-active').click();
    await expect(page.getByRole('dialog')).toContainText('Mappings are kept');
    await page.getByTestId('cmp-fw-deactivate').click();
    await expect(card).toHaveAttribute('data-active', 'false');
  });

  test('the import wizard maps CSV columns and blocks a file with errors', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/frameworks/import');
    await page.getByRole('radio', { name: /CSV/ }).check({ force: true });
    await page.getByTestId('cmp-imp-file').setInputFiles(fixture('cloud-controls.csv'));
    await expect(page.getByTestId('cmp-imp-map')).toBeVisible({ timeout: 30_000 });
    await page.getByTestId('cmp-imp-next').click();
    await expect(page.getByTestId('cmp-imp-validate')).toBeVisible();
    await expect(page.getByTestId('cmp-imp-errors')).toContainText('2');
    await expect(page.getByTestId('cmp-imp-noar')).toHaveText('1');
    await expect(page.getByTestId('cmp-imp-save')).toBeDisabled();
  });
});

test.describe('coverage', () => {
  test('heatmap cell opens the framework filtered by its domain', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/coverage');
    const cell = page.getByTestId('cmp-heat-cell').first();
    await expect(cell).toContainText('92%');
    await cell.click();
    await expect(page).toHaveURL(/\/frameworks\/[0-9a-f-]{36}\?domain=/);
    await expect(page.getByTestId('cmp-ctl-row')).toHaveCount(12);
  });

  test('gaps, cross-framework and AI suggestions; accepting one maps it', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/coverage?section=gaps');
    await expect(page.getByTestId('cmp-gap-control').first()).toBeVisible();
    await open(page, '/coverage?section=cross');
    await expect(page.getByTestId('cmp-eq-row')).toHaveCount(4);
    await open(page, '/coverage?section=ai');
    const row = page.getByTestId('cmp-ai-row').filter({ has: page.getByTestId('cmp-ai-accept') }).first();
    await row.getByTestId('cmp-ai-accept').click();
    await expect(page.getByTestId('cmp-ai-row').filter({ hasText: 'Mapped' }).first()).toBeVisible();
  });

  test('the auditor reads everything and changes nothing', async ({ page }) => {
    await prime(page, { user: 'u07' });
    await open(page, '/frameworks');
    await expect(page.getByTestId('cmp-add')).toHaveCount(0);
    await expect(page.getByTestId('cmp-fw-active').first()).toBeDisabled();
    await open(page, '/coverage?section=cross');
    await expect(page.getByTestId('cmp-eq-row').first()).toBeVisible();
    await expect(page.getByTestId('cmp-eq-add')).toHaveCount(0);
    await expect(page.getByTestId('cmp-eq-remove')).toHaveCount(0);
    await open(page, '/controls/CSC-2-2');
    await expect(page.getByTestId('cmp-control-doc')).toHaveCount(2);
    const download = page.waitForEvent('download');
    await page.getByTestId('cmp-pack-csv').click();
    expect((await download).suggestedFilename()).toMatch(/CSC-2-2.*\.csv$/);
  });

  test('an employee has no frameworks or coverage', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/coverage');
    await expect(page.getByTestId('cmp-coverage-page')).toHaveCount(0);
    await expect(page.locator('#sidebar')).not.toContainText('Coverage');
  });
});

test.describe('editor mapping', () => {
  test('an owner maps a clause of her draft and removes it', async ({ page }) => {
    await prime(page, { user: 'u03' });
    await open(page, '/documents/POL-IT-0015/edit');
    await page.getByRole('tab', { name: 'Mapping' }).click();
    const panel = page.getByTestId('cmp-mapping-panel');
    await expect(panel).toBeVisible();
    const before = await panel.getByTestId('cmp-map-card').count();
    await panel.getByTestId('cmp-map-add').click();
    const dialog = page.getByRole('dialog');
    await dialog.getByTestId('cmp-map-clause').selectOption({ index: 1 });
    await dialog.getByRole('combobox', { name: 'Control' }).click();
    await page.getByRole('combobox').last().fill('ITC-A-02');
    await page.getByRole('option', { name: /ITC-A-02/ }).first().click();
    await dialog.getByTestId('cmp-map-save').click();
    await expect(panel.getByTestId('cmp-map-card')).toHaveCount(before + 1);
    const card = panel.getByTestId('cmp-map-card').filter({ hasText: 'ITC-A-02' });
    await expect(card).toContainText('§1.1');
    await card.getByTestId('cmp-map-remove').click();
    await expect(panel.getByTestId('cmp-map-card')).toHaveCount(before);
  });
});

test.describe('quality', () => {
  for (const [lang, theme] of combos) {
    test(`frameworks, coverage and control pages are accessible (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u06', lang, theme });
      for (const url of ['/frameworks', '/coverage', '/coverage?section=ai', '/controls/CSC-2-3']) {
        await open(page, url);
        await axeClean(page);
        await noHorizontalScroll(page);
      }
    });
  }

  test('coverage and a framework fit a phone', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 });
    await prime(page, { user: 'u06' });
    for (const url of ['/frameworks', '/coverage', '/coverage?section=gaps', '/controls/CSC-2-2']) {
      await open(page, url);
      await noHorizontalScroll(page);
    }
  });
});
