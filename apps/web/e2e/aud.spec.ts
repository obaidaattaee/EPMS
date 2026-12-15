import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M18 audit and evidence. Personas: u06 Omar (compliance: full log, verify, export, packs, requests and approves access),
// u07 Lina (auditor: read-only, every read audited), u09 Abdullah (tenant admin: configuration/security/operator events only; approves access),
// u05 Reem (policy admin: packs, no audit log), u01 Sara (employee: personal evidence only).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }

test.describe('audit log', () => {
  test('Omar sees a green chain, volume bars, filters by action and opens the drawer with before → after and the hash pair', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/audit');
    await expect(page.getByTestId('aud-chain')).toHaveAttribute('data-ok', 'true');
    await expect(page.getByTestId('aud-row').first()).toBeVisible();
    await page.getByTestId('aud-filter-toggle').click();
    await page.getByTestId('aud-f-action').selectOption('document.publish');
    await page.getByTestId('aud-apply').click();
    const rows = page.getByTestId('aud-row');
    await expect(rows.first()).toContainText('document.publish');
    await rows.first().click();
    const drawer = page.getByTestId('aud-drawer');
    await expect(drawer).toContainText('document.publish');
    await expect(drawer.getByTestId('aud-diff')).toContainText('published');
    await expect(drawer).toContainText('SHA-256');
  });

  test('Verify now keeps the chain green and shows the toast', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/audit');
    await page.getByTestId('aud-verify').click();
    await expect(page.getByText(/Chain verified/)).toBeVisible();
    await expect(page.getByTestId('aud-chain')).toHaveAttribute('data-ok', 'true');
  });

  test('the Tenant Admin sees configuration and operator events only, with the Operator chip', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/audit');
    await expect(page.getByText(/Showing configuration and security events/)).toBeVisible();
    await expect(page.getByTestId('aud-table')).not.toContainText('document.read_restricted');
    await page.getByTestId('aud-filter-toggle').click();
    await page.getByLabel('Operator access only').check();
    await page.getByTestId('aud-apply').click();
    await expect(page.getByTestId('aud-operator').first()).toBeVisible();
    await expect(page.getByTestId('aud-export')).toHaveCount(0);
  });

  test('anchors tab lists daily anchors with a download', async ({ page }) => {
    await prime(page, { user: 'u07' });
    await open(page, '/audit?tab=anchors');
    await expect(page.getByTestId('an-table')).toBeVisible();
    const dl = page.waitForEvent('download');
    await page.getByTestId('an-download').first().click();
    expect((await dl).suggestedFilename()).toMatch(/^anchor-\d{4}-\d{2}-\d{2}\.json$/);
  });

  test('people without audit.view get the forbidden state', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/audit');
    await expect(page.getByText(/don.t have access|no access/i)).toBeVisible();
  });
});

test.describe('elevated access', () => {
  test('Omar requests 2 days of Restricted Finance for the auditor, the Tenant Admin approves, the auditor sees the banner', async ({ page, request }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/elevated-access');
    await page.getByTestId('el-request').click();
    const me = await (await request.get('/api/v1/me', { headers: { 'X-Dev-User': 'u07' } })).json();
    await page.getByTestId('el-grantee').fill(me.userId);
    await page.getByTestId('el-units').fill('FIN');
    await page.getByTestId('el-days').fill('2');
    await page.getByTestId('el-reason').fill(`E2E audit ${Date.now()}`);
    await page.getByTestId('el-submit').click();
    await expect(page.getByTestId('el-row').first()).toContainText('Pending');
    // The requester can't approve their own request.
    await expect(page.getByTestId('el-row').first().getByTestId('el-approve')).toHaveCount(0);

    await prime(page, { user: 'u09' });
    await open(page, '/elevated-access');
    await page.getByTestId('el-row').first().getByTestId('el-approve').click();
    await expect(page.getByTestId('el-row').first()).toContainText('Active');

    await prime(page, { user: 'u07' });
    await open(page, '/documents/POL-FN-0009');
    await expect(page.getByTestId('elevated-banner')).toBeVisible();
  });
});

test.describe('evidence packs', () => {
  test('Omar builds a framework pack, watches it run and downloads PDF and ZIP', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/evidence');
    await page.getByTestId('ev-framework').selectOption({ index: 1 });
    await page.getByTestId('ev-generate').click();
    const row = page.getByTestId('ev-row').first();
    await expect(row).toHaveAttribute('data-status', /queued|running|done/);
    await expect(row).toHaveAttribute('data-status', 'done', { timeout: 120_000 });
    await expect(row.getByTestId('ev-pdf')).toBeVisible();
    await expect(row.getByTestId('ev-zip')).toBeVisible();
  });

  test('presets prefill the scope and contents', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/evidence');
    await page.getByTestId('ev-presets').click();
    await page.getByRole('menuitem', { name: 'Campaign evidence' }).click();
    await expect(page.getByTestId('ev-campaign')).toBeVisible();
    await expect(page.getByTestId('ev-c-attestations')).toBeChecked();
    await expect(page.getByTestId('ev-c-versions')).not.toBeChecked();
  });

  test('Sara downloads her own evidence from My Acknowledgments', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/acknowledgments');
    await page.getByTestId('my-evidence-period').click();
    const popup = page.waitForEvent('popup');
    await page.getByTestId('my-evidence-go').click();
    await popup;
    await expect(page.getByText(/Your evidence is ready/)).toBeVisible();
  });
});

for (const [lang, theme] of combos) {
  test(`audit and evidence render in ${lang}/${theme} without axe violations`, async ({ page }) => {
    await prime(page, { user: 'u06', lang, theme });
    for (const path of ['/audit', '/evidence', '/elevated-access']) {
      await open(page, path);
      expect(await page.evaluate(() => document.documentElement.dir)).toBe(lang === 'ar' ? 'rtl' : 'ltr');
      await axeClean(page);
    }
  });
}

test('at 375 px the explorer shows time, actor and action, the drawer is full width, no horizontal scroll', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await prime(page, { user: 'u06' });
  await open(page, '/audit');
  await noHorizontalScroll(page);
  await expect(page.locator('th').filter({ hasText: 'IP' })).toBeHidden();
  await page.getByTestId('aud-row').first().click();
  const box = await page.getByTestId('aud-drawer').boundingBox();
  expect(box!.width).toBeGreaterThan(300);
  await open(page, '/evidence');
  await noHorizontalScroll(page);
});
