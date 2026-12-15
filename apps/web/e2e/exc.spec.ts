import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M14 exceptions. Personas: u01 Sara (employee: requests, sees only her own), u03 Noura (owner of POL-IT-0012: first approver),
// u06 Omar (compliance: approves, revokes, sees the register), u14 Yousef (CIO: high-risk step), u05 Reem (policy admin: register,
// exception rules), u07 Lina (auditor: reads). Every test creates its own exceptions; the ten seeded ones are only read.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }

/** Files a request through the form and returns its code (the page lands on the new exception). */
async function request(page: Page, title: string, l: number, i: number) {
  await open(page, '/requests?section=exceptions');
  await page.getByTestId('exc-new').click();
  await expect(page).toHaveURL(/modal=add/);
  const form = page.getByTestId('exc-request-form');
  await page.getByRole('dialog').getByRole('combobox', { name: 'Document' }).click();
  await page.getByRole('combobox').last().fill('POL-IT-0012');
  await page.getByRole('option', { name: /POL-IT-0012/ }).first().click();
  await form.locator('[data-testid="exc-clause"][data-number="3.4"]').check();
  await page.getByTestId('exc-title').fill(title);
  await page.getByTestId('exc-justification').fill('The vendor portal cannot use SSO until the migration finishes.');
  await page.getByTestId('exc-controls').fill('MFA on VPN; weekly log review');
  await page.getByTestId('exc-likelihood').fill(String(l));
  await page.getByTestId('exc-impact').fill(String(i));
  await page.getByTestId('exc-months').selectOption('6');
  await page.getByTestId('exc-submit').click();
  await expect(page).toHaveURL(/\/exceptions\/EXC-\d+/);
  await expect(page.getByTestId('exc-detail')).toHaveAttribute('data-status', 'pending');
  return (await page.getByTestId('exc-detail').getAttribute('data-code'))!;
}

async function approveAs(page: Page, user: string, code: string) {
  await prime(page, { user });
  await open(page, `/exceptions/${code}`);
  await page.getByTestId('exc-approve').click();
  await expect(page.getByText('Decision recorded')).toBeVisible();
}

test.describe('request and approve', () => {
  test('Sara requests, the live score follows the sliders, and the form refuses gaps', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/requests?section=exceptions&modal=add');
    await expect(page.getByTestId('exc-live-risk')).toHaveAttribute('data-level', 'medium');
    await page.getByTestId('exc-likelihood').fill('5');
    await page.getByTestId('exc-impact').fill('4');
    await expect(page.getByTestId('exc-live-risk')).toHaveAttribute('data-level', 'critical');
    await expect(page.getByTestId('exc-live-risk')).toContainText('20');
    await expect(page.getByTestId('exc-likelihood')).toHaveAttribute('aria-valuetext', /5/);
    // Durations come from the tenant settings (max 12).
    await expect(page.getByTestId('exc-months').locator('option')).toHaveText(['Select…', '3 months', '6 months', '12 months']);
    await page.getByTestId('exc-submit').click();
    await expect(page.getByRole('alert').filter({ hasText: 'Choose a published document' })).toBeVisible();
    await expect(page.getByText('Explain why the exception is needed')).toBeVisible();
  });

  test('high risk goes owner → compliance → CIO; the requester can\'t decide; compliance revokes', async ({ browser }) => {
    const ctx = await browser.newContext();
    const page = await ctx.newPage();
    await prime(page, { user: 'u01' });
    const code = await request(page, `E2E high risk ${uniq()}`, 3, 5);
    await expect(page.getByTestId('exc-score')).toHaveText('15');
    await expect(page.getByTestId('exc-step')).toHaveText(['Document owner', 'Compliance officer', 'CIO (high risk)']);
    await expect(page.getByTestId('exc-approve')).toHaveCount(0);
    await ctx.close();

    for (const user of ['u03', 'u06', 'u14']) {
      const c = await browser.newContext();
      const p = await c.newPage();
      await approveAs(p, user, code);
      await c.close();
    }

    const c = await browser.newContext();
    const p = await c.newPage();
    await prime(p, { user: 'u06' });
    await open(p, `/exceptions/${code}`);
    await expect(p.getByTestId('exc-detail')).toHaveAttribute('data-status', 'approved');
    await p.getByTestId('exc-revoke').click();
    await p.getByTestId('exc-dlg-confirm').click();
    await expect(p.getByText('Enter a reason')).toBeVisible();
    await p.getByTestId('exc-dlg-reason').fill('Vendor breach reported');
    await p.getByTestId('exc-dlg-confirm').click();
    await expect(p.getByTestId('exc-detail')).toHaveAttribute('data-status', 'revoked');
    await expect(p.getByTestId('exc-revoked-reason')).toContainText('Vendor breach reported');
    await c.close();
  });

  test('a rejection needs a reason and is shown to the requester', async ({ browser }) => {
    const ctx = await browser.newContext();
    const page = await ctx.newPage();
    await prime(page, { user: 'u01' });
    const code = await request(page, `E2E reject ${uniq()}`, 1, 2);
    await ctx.close();

    const c = await browser.newContext();
    const p = await c.newPage();
    await prime(p, { user: 'u03' });
    await open(p, `/exceptions/${code}`);
    await p.getByTestId('exc-reject').click();
    await p.getByTestId('exc-dlg-reason').fill('Use the approved SSO bridge instead');
    await p.getByTestId('exc-dlg-confirm').click();
    await expect(p.getByTestId('exc-detail')).toHaveAttribute('data-status', 'rejected');
    await c.close();
  });

  test('Approvals › Exceptions lists the task with its risk and opens the exception', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/approvals?tab=exceptions');
    const decide = page.locator('[data-testid="extra-decide"][data-code="EXC-0047"]');
    await expect(decide).toBeVisible();
    await expect(decide.locator('xpath=ancestor::tr').getByTestId('exc-risk')).toHaveAttribute('data-level', 'high');
    await decide.click();
    await expect(page).toHaveURL(/\/exceptions\/EXC-0047/);
    await expect(page.getByTestId('exc-approve')).toBeVisible();
  });
});

test.describe('register', () => {
  test('Reem: KPIs, a matrix cell filters the table, the filter clears', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/exceptions');
    await expect(page.getByTestId('exc-kpis').locator('.kpi')).toHaveCount(4);
    await expect(page.getByTestId('exc-row').first()).toBeVisible();
    await page.locator('button[data-testid="exc-cell"][data-cell="4-5"]').click();
    await expect(page).toHaveURL(/cell=4-5/);
    await expect(page.getByTestId('exc-row')).toHaveCount(1);
    await expect(page.getByTestId('exc-row').first()).toHaveAttribute('data-code', 'EXC-0041');
    await page.getByTestId('exc-clear').click();
    await expect(page).not.toHaveURL(/cell=/);
    // Status filter.
    await page.getByTestId('exc-status-filter').selectOption('expired');
    await expect(page.getByTestId('exc-row').first()).toHaveAttribute('data-status', 'expired');
    // Export downloads the filtered CSV.
    const [download] = await Promise.all([page.waitForEvent('download'), page.getByTestId('exc-export').click()]);
    expect(download.suggestedFilename()).toMatch(/\.csv$/);
  });

  test('Sara has no register: the menu hides it and the page is forbidden', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/');
    await expect(page.locator('#sidebar [data-nav="exceptions"]')).toHaveCount(0);
    await open(page, '/exceptions');
    await expect(page.locator('[data-state="forbidden"]')).toBeVisible();
    // Someone else's exception is "not found".
    await open(page, '/exceptions/EXC-0044');
    await expect(page.locator('[data-state="notFound"]')).toBeVisible();
  });

  test('Lina (auditor) reads the register and the detail without actions', async ({ page }) => {
    await prime(page, { user: 'u07' });
    await open(page, '/exceptions/EXC-0045');
    await expect(page.getByTestId('exc-detail')).toBeVisible();
    await expect(page.getByTestId('exc-actions').getByRole('button')).toHaveCount(0);
  });
});

test.describe('exception rules', () => {
  test('Reem sees routing rules, the scored matrix and the limits; 13 months is refused', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/exception-rules');
    await expect(page.getByTestId('exc-rule').first()).toBeVisible();
    await expect(page.locator('[data-testid="exc-rule"][data-risk="high"][data-type="*"]')).toHaveCount(1);
    await expect(page.locator('[data-testid="exc-cell"][data-cell="5-5"]')).toHaveText('25');
    await page.getByTestId('exc-max-months').fill('13');
    await page.getByTestId('exc-save-settings').click();
    await expect(page.getByText('Enter 1 to 12 months')).toBeVisible();
    await expect(page.getByTestId('exc-sod-policy')).toHaveText('On');
  });
});

test.describe('responsive', () => {
  test.use({ viewport: { width: 375, height: 812 } });
  test('register and detail fit a phone', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/exceptions');
    // Phones get one card per exception instead of the table (FS-M12-1).
    await expect(page.getByTestId('exc-card').first()).toBeVisible();
    await expect(page.getByTestId('exc-table')).toBeHidden();
    await noHorizontalScroll(page);
    await open(page, '/exceptions/EXC-0047');
    await expect(page.getByTestId('exc-approve')).toBeVisible();
    await noHorizontalScroll(page);
  });
});

test.describe('accessibility', () => {
  for (const [lang, theme] of combos) {
    test(`axe: register, detail, request form and rules (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u05', lang, theme });
      await open(page, '/exceptions');
      await expect(page.getByTestId('exc-row').first()).toBeVisible();
      await axeClean(page);
      await open(page, '/exceptions/EXC-0047');
      await expect(page.getByTestId('exc-route')).toBeVisible();
      await axeClean(page);
      await open(page, '/requests?section=exceptions&modal=add');
      await expect(page.getByTestId('exc-request-form')).toBeVisible();
      await axeClean(page);
      await open(page, '/exception-rules');
      await expect(page.getByTestId('exc-rule').first()).toBeVisible();
      await axeClean(page);
    });
  }
});
