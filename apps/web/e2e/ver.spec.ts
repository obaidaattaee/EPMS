import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M05 versions and compare. Personas: u05 policy admin (Reem: sees every version, may restore), u03 author (Noura),
// u07 auditor (Lina: history but no restore), u01 employee (Sara: the published version only, VER-06).
// Seed: POL-IT-0012 has 1.0 archived, 2.0 and 3.0 superseded, 3.1 published and 4.0 in review.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];

async function openVersions(page: Page, code = 'POL-IT-0012') {
  await page.goto(`/documents/${code}/versions`);
  await ready(page);
  await expect(page.getByTestId('versions-timeline')).toBeVisible({ timeout: 20_000 });
}

const item = (page: Page, label: string) => page.locator(`.tl-item[data-version="${label}"]`);

for (const [lang, theme] of combos) {
  test(`versions screen ${lang}/${theme} is axe clean, mirrored and has no horizontal scroll`, async ({ page }) => {
    await prime(page, { user: 'u05', lang, theme });
    await openVersions(page);
    await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr');
    await expect(page.locator('.diff-ins, ins').first()).toBeVisible();
    await axeClean(page);
    await page.getByRole('radio', { name: lang === 'ar' ? /جنب/ : 'Side by side' }).click();
    await expect(page.getByRole('table')).toBeVisible();
    await axeClean(page);
    await noHorizontalScroll(page);
  });
}

test('timeline: newest first with status, class and a lock on frozen versions; default compare is v3.1 → v4.0', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await openVersions(page);
  const labels = await page.locator('.tl-item').evaluateAll((els) => els.map((e) => (e as HTMLElement).dataset.version));
  expect(labels).toEqual(['v4.0', 'v3.1', 'v3.0', 'v2.0', 'v1.0']);
  await expect(item(page, 'v4.0')).toHaveAttribute('data-status', 'in_review');
  await expect(item(page, 'v3.1')).toHaveAttribute('data-status', 'published');
  await expect(item(page, 'v1.0')).toHaveAttribute('data-status', 'archived');
  await expect(page.getByTestId('compare-ab')).toHaveText('v3.1 → v4.0');
  // The pressed pick is filled (it was once invisible: background and text in the same colour).
  const pressed = item(page, 'v4.0').getByTestId('pick-b');
  await expect(pressed).toHaveAttribute('aria-pressed', 'true');
  const colours = await pressed.evaluate((el) => { const c = getComputedStyle(el); return [c.backgroundColor, c.color]; });
  expect(colours[0]).not.toBe('rgba(0, 0, 0, 0)');
  expect(colours[0]).not.toBe(colours[1]);
  await expect(item(page, 'v3.1').getByTestId('hash-lock')).toBeVisible();
  await expect(item(page, 'v4.0').getByTestId('hash-lock')).toHaveCount(0);
  // The reader-facing note of B, marked as an AI draft the author confirmed.
  await expect(page.getByText('AI draft · confirmed by author')).toBeVisible();
});

test('compare: picking A and B, swapping on the same pick, redline and side by side, EN and Arabic text', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await openVersions(page);
  await item(page, 'v2.0').getByTestId('pick-a').click();
  await expect(page.getByTestId('compare-ab')).toHaveText('v2.0 → v4.0');
  await expect(item(page, 'v2.0').getByTestId('pick-a')).toHaveAttribute('aria-pressed', 'true');
  // Choosing B's version as A swaps the two sides.
  await item(page, 'v4.0').getByTestId('pick-a').click();
  await expect(page.getByTestId('compare-ab')).toHaveText('v4.0 → v2.0');
  await item(page, 'v3.1').getByTestId('pick-a').click();
  await item(page, 'v4.0').getByTestId('pick-b').click();
  await expect(page.getByTestId('compare-ab')).toHaveText('v3.1 → v4.0');
  await expect(page.locator('del').first()).toBeVisible();
  await expect(page.locator('ins').first()).toBeVisible();
  await page.getByRole('radio', { name: 'Side by side' }).click();
  await expect(page.getByRole('table')).toBeVisible();
  await page.getByRole('radio', { name: 'ع' }).click();
  await expect(page.locator('[dir="rtl"]').filter({ hasText: /[؀-ۿ]/ }).first()).toBeVisible();
  // Changes only hides the unchanged clauses.
  await page.getByRole('radio', { name: 'Redline' }).click();
  await expect(page.getByTestId('redline')).toBeVisible();
  const all = await page.locator('[data-change]').count();
  await page.getByTestId('changes-only').check();
  await expect.poll(() => page.locator('[data-change]').count()).toBeLessThan(all);
});

test('restore: the admin sees Restore on superseded versions; a document with an open draft refuses with a clear message', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await openVersions(page);
  await expect(item(page, 'v3.1').getByTestId('restore')).toHaveCount(0);
  await expect(item(page, 'v4.0').getByTestId('restore')).toHaveCount(0);
  await item(page, 'v2.0').getByTestId('restore').click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toContainText('Restore v2.0 as a new draft?');
  await dialog.getByTestId('restore-confirm').click();
  // v4.0 is still in review, so no second draft may open.
  await expect(page.getByText(/already has a draft or a version in review/)).toBeVisible();
  await expect(page).toHaveURL(/\/versions$/);
});

test('VER-06: an employee sees only the published version, no compare link and no restore', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await page.goto('/documents/POL-IT-0012');
  await ready(page);
  await page.getByRole('tab', { name: 'Versions' }).click();
  await expect(page.getByTestId('versions-tab')).toBeVisible({ timeout: 15_000 });
  await expect(page.getByTestId('version-timeline').locator('.tl-item')).toHaveCount(1);
  await expect(page.getByTestId('version-timeline').locator('.tl-item')).toHaveAttribute('data-version', 'v3.1');
  await expect(page.getByTestId('compare-link')).toHaveCount(0);
  await openVersions(page);
  await expect(page.locator('.tl-item')).toHaveCount(1);
  await expect(page.getByTestId('restore')).toHaveCount(0);
});

test('the auditor reads the whole history but may not restore', async ({ page }) => {
  await prime(page, { user: 'u07' });
  await page.goto('/documents/POL-IT-0012');
  await ready(page);
  await page.getByRole('tab', { name: 'Versions' }).click();
  await expect(page.getByTestId('version-timeline').locator('.tl-item')).toHaveCount(5, { timeout: 15_000 });
  await page.getByTestId('compare-link').click();
  await expect(page).toHaveURL(/\/documents\/POL-IT-0012\/versions$/);
  await expect(page.getByTestId('versions-timeline')).toBeVisible();
  await expect(page.getByTestId('restore')).toHaveCount(0);
});

test('editor: change information is read-only once submitted (v4.0 in review)', async ({ page }) => {
  await prime(page, { user: 'u03' });
  await page.goto('/documents/POL-IT-0012/edit');
  await ready(page);
  await page.getByRole('tab', { name: 'Change info' }).click();
  await expect(page.getByTestId('change-info')).toContainText("This version was submitted; its change information can't change.", { timeout: 20_000 });
  await expect(page.getByTestId('ci-save')).toHaveCount(0);
  await expect(page.getByTestId('ci-summaryEn')).toBeDisabled();
});

test('an unknown document answers not found on the versions screen', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/documents/POL-XX-9999/versions');
  await ready(page);
  await expect(page.getByText('Back to the library')).toBeVisible({ timeout: 15_000 });
});

test('editor: clauses changed since the base version get a marker after a save (STD-IS-0002 next version)', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/documents/STD-IS-0002');
  await ready(page);
  await page.getByTestId('open-editor').or(page.getByTestId('new-version')).first().click();
  await expect(page).toHaveURL(/\/documents\/STD-IS-0002\/edit$/);
  const clause = page.locator('.epms-doc .epms-clause[data-key="c2-1"]');
  await expect(clause).toBeVisible({ timeout: 20_000 });
  await clause.click();
  await page.keyboard.press('End');
  await page.keyboard.type(` Reviewed ${Date.now().toString(36)}.`);
  await page.keyboard.press('Control+s');
  await expect(page.getByTestId('ver-marks-legend')).toContainText('changed since v1.6', { timeout: 20_000 });
  await expect.poll(() => clause.evaluate((el) => getComputedStyle(el, '::before').backgroundColor)).not.toBe('rgba(0, 0, 0, 0)');
  // The change information panel offers both classes with the next numbers.
  await page.getByRole('tab', { name: 'Change info' }).click();
  await expect(page.getByTestId('change-info')).toContainText('Next number: 2.0');
  await expect(page.getByTestId('change-info')).toContainText('Next number: 1.7');
});
