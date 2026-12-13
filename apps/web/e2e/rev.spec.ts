import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M13 review and lifecycle. Personas: u05 Reem (policy admin: sees all, records any, reminds), u03 Noura (author: her own documents only),
// u06 Omar (compliance: legal holds), u07 (auditor: reads holds), u01 Sara (employee: no reviews). Seeded open cycles used here and nowhere
// else in the suite: POL-HR-0008 or POL-HR-0010 (No change), POL-RK-0001 (Retire + Undo), POL-OP-0003 (frequency).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }
const row = (page: Page, code: string) => page.locator(`[data-testid="rev-row"][data-code="${code}"]`);

test.describe('reviews dashboard', () => {
  test('Reem: KPIs, calendar and the list; a day filters the list and the arrow keys move between days', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/reviews');
    await expect(page.getByTestId('rev-kpis').locator('.kpi')).toHaveCount(4);
    await expect(page.getByTestId('rev-table')).toBeVisible();
    // Overdue first: the first row is overdue (red), the escalated one carries the escalation chip.
    await expect(page.getByTestId('rev-row').first().getByTestId('rev-due')).toHaveAttribute('data-days', /^-/);
    await expect(row(page, 'PRC-IS-0007').getByTestId('rev-stage')).toHaveAttribute('data-stage', 'escalated');
    await expect(page.getByTestId('rev-remind')).toBeVisible();

    const day = page.locator('[data-testid="rev-heatmap"] button.has').first();
    const date = await day.getAttribute('data-date');
    const count = Number(await day.getAttribute('data-count'));
    await day.click();
    await expect(page).toHaveURL(new RegExp(`date=${date}`));
    await expect(day).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByTestId('rev-row')).toHaveCount(count);
    await page.getByTestId('rev-clear-date').click();
    await expect(page).not.toHaveURL(/date=/);

    // Keyboard: the selected (or today's) square is the tab stop; ArrowDown moves one day.
    await day.focus();
    await page.keyboard.press('ArrowDown');
    const next = await page.evaluate(() => (document.activeElement as HTMLElement | null)?.dataset.date);
    expect(next).toBe(new Date(Date.parse(`${date}T00:00:00Z`) + 86_400_000).toISOString().slice(0, 10));
  });

  test('No change: the date moves forward and the row leaves the window', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/reviews');
    // Either spare seeded review (a re-run finds the first already recorded).
    await expect(page.getByTestId('rev-table')).toBeVisible();
    const code = (await row(page, 'POL-HR-0008').getByTestId('rev-record').count()) ? 'POL-HR-0008' : 'POL-HR-0010';
    await row(page, code).getByTestId('rev-record').click();
    await expect(page).toHaveURL(/modal=outcome/);
    const modal = page.getByTestId('rev-outcome-modal');
    await expect(modal.getByRole('radio')).toHaveCount(4);
    await page.getByTestId('rev-o-notes').fill('Still accurate; references checked.');
    await page.getByTestId('rev-o-save').click();
    await expect(page.getByText(/Review recorded — next review on/)).toBeVisible();
    await expect(row(page, code)).toHaveCount(0);
  });

  test('Retire needs a note, then Undo brings the review back', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/reviews');
    await row(page, 'POL-RK-0001').getByTestId('rev-record').click();
    await page.getByRole('radio', { name: /Retire/ }).check({ force: true });
    await page.getByTestId('rev-o-save').click();
    await expect(page.getByTestId('rev-outcome-modal').getByText("Add a note — it's needed to retire.")).toBeVisible();
    await page.getByTestId('rev-o-notes').fill('Replaced by the enterprise risk standard.');
    await page.getByTestId('rev-o-save').click();
    // More than 500 people acknowledged it → type the number (BR-24).
    const mass = page.getByTestId('rev-o-mass');
    if (await mass.isVisible({ timeout: 2000 }).catch(() => false)) {
      const n = (await page.getByText(/Type [\d,]+ to confirm/).textContent())!.match(/[\d,]+/)![0].replace(/,/g, '');
      await mass.fill(n);
      await page.getByTestId('rev-o-save').click();
    }
    await expect(page.getByText('Document retired. Undo available for 10 minutes.')).toBeVisible();
    await expect(row(page, 'POL-RK-0001').getByTestId('rev-stage')).toHaveAttribute('data-stage', 'pending-retire');
    await page.getByRole('button', { name: 'Undo' }).click();
    await expect(page.getByText('Retirement undone')).toBeVisible();
    await expect(row(page, 'POL-RK-0001').getByTestId('rev-record')).toBeVisible();
  });

  test('Remind owners confirms how many were reminded', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/reviews');
    await page.getByTestId('rev-remind').click();
    await expect(page.getByText(/Reminders? sent to \d+ owners?/)).toBeVisible();
  });

  test('Noura sees only her documents and cannot remind; Sara has no Reviews at all', async ({ browser }) => {
    const noura = await browser.newPage();
    await prime(noura, { user: 'u03' });
    await open(noura, '/reviews');
    await expect(noura.getByTestId('rev-table')).toBeVisible();
    const owners = await noura.getByTestId('rev-row').locator('td:nth-child(2)').allInnerTexts();
    expect(owners.length).toBeGreaterThan(0);
    expect(new Set(owners.map((o) => o.trim())).size).toBe(1);
    await expect(noura.getByTestId('rev-remind')).toHaveCount(0);
    await noura.close();

    const sara = await browser.newPage();
    await prime(sara, { user: 'u01' });
    await open(sara, '/tasks');
    await expect(sara.locator('#sidebar [data-nav="reviews"]')).toHaveCount(0);
    await sara.goto('/reviews');
    await expect(sara.locator('[data-state="forbidden"]')).toBeVisible();
    await sara.close();
  });

  test('document page: review card and Change frequency', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/documents/POL-OP-0003');
    const card = page.getByTestId('rev-summary');
    await expect(card).toBeVisible();
    await card.getByTestId('rev-p-frequency').click();
    await page.getByTestId('rev-f-months').fill('24');
    await expect(page.getByTestId('rev-frequency-modal').getByText(/Next review:/)).toBeVisible();
    await page.getByTestId('rev-f-reason').fill('Stable operating policy.');
    await page.getByTestId('rev-f-save').click();
    await expect(page.getByText('Review frequency updated')).toBeVisible();
    await expect(card.getByTestId('rev-frequency')).toContainText('Every 24 months');
    await expect(card.getByTestId('rev-frequency')).toContainText('custom frequency');
  });
});

test.describe('legal holds', () => {
  test('Omar places a hold on a document and releases it with a reason', async ({ page }) => {
    const name = `E2E hold ${uniq()}`;
    await prime(page, { user: 'u06' });
    await open(page, '/legal-holds');
    await page.getByTestId('hold-place').click();
    await page.getByTestId('hold-name').fill(name);
    await page.getByTestId('hold-ref').fill('POL-LG-0009');
    await page.getByTestId('hold-reason').fill('Preserve the destruction policy for the inquiry.');
    await page.getByTestId('hold-save').click();
    await expect(page.getByText('Legal hold placed')).toBeVisible();
    const held = page.getByTestId('hold-row').filter({ hasText: name });
    await expect(held).toHaveAttribute('data-active', 'true');

    await held.getByTestId('hold-release').click();
    await page.getByTestId('hold-release-reason').fill('short');
    await page.getByTestId('hold-release-confirm').click();
    await expect(page.getByText('Give a reason of at least 10 characters.')).toBeVisible();
    await page.getByTestId('hold-release-reason').fill('Inquiry closed by the regulator.');
    await page.getByTestId('hold-release-confirm').click();
    await expect(page.getByText('Hold released')).toBeVisible();
    await page.getByTestId('hold-f-released').click();
    await expect(page.getByTestId('hold-row').filter({ hasText: name })).toHaveAttribute('data-active', 'false');
  });

  test('the auditor reads holds but cannot place or release them', async ({ page }) => {
    await prime(page, { user: 'u07' });
    await open(page, '/legal-holds');
    await expect(page.getByTestId('hold-kpis').locator('.kpi')).toHaveCount(4);
    await expect(page.getByTestId('hold-place')).toHaveCount(0);
    await expect(page.getByTestId('hold-release')).toHaveCount(0);
  });
});

test.describe('responsive and accessibility', () => {
  for (const path of ['/reviews', '/legal-holds']) {
    test(`360 px: no horizontal scroll on ${path}`, async ({ page }) => {
      await page.setViewportSize({ width: 360, height: 780 });
      await prime(page, { user: path === '/reviews' ? 'u05' : 'u06' });
      await open(page, path);
      await expect(page.locator('.page-title')).toBeVisible();
      await noHorizontalScroll(page);
      if (path === '/reviews') {
        // The call to action stays inside the card: nothing scrolls sideways inside the table either.
        const button = page.getByTestId('rev-record').first();
        await button.scrollIntoViewIfNeeded();
        await expect(button).toBeInViewport({ ratio: 1 });
        await expect(page.getByTestId('rev-row').first().getByTestId('rev-due-compact')).toBeVisible();
        expect(await page.getByTestId('rev-table').evaluate((t) => t.scrollWidth <= t.parentElement!.clientWidth)).toBe(true);
      }
    });
  }

  for (const [lang, theme] of combos) {
    test(`axe: reviews and the outcome modal (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u05', lang, theme });
      await open(page, '/reviews');
      await expect(page.getByTestId('rev-heatmap')).toBeVisible();
      await axeClean(page);
      await page.getByTestId('rev-record').first().click();
      await expect(page.getByTestId('rev-outcome-modal')).toBeVisible();
      await axeClean(page);
    });

    test(`axe: legal holds and Place hold (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u06', lang, theme });
      await open(page, '/legal-holds');
      await expect(page.getByTestId('hold-table')).toBeVisible();
      await axeClean(page);
      await page.getByTestId('hold-place').click();
      await expect(page.getByTestId('hold-modal')).toBeVisible();
      await axeClean(page);
    });
  }
});
