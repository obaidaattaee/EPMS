import { expect, test } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];

for (const [lang, theme] of combos) {
  for (const width of [1440, 375]) {
    test(`shell ${lang}/${theme} @${width}px: renders, mirrors and never scrolls sideways`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await prime(page, { lang, theme });
      await page.goto('/tasks');
      await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr');
      expect(await page.evaluate(() => document.documentElement.classList.contains('dark'))).toBe(theme === 'dark');
      await expect(page.getByTestId('page-title')).toHaveText(lang === 'ar' ? 'مهامي' : 'My Tasks');
      if (width >= 1024) {
        await ready(page);
        await expect(page.locator('#sidebar [data-testid=tenant-name]')).toHaveText(lang === 'ar' ? 'شركة نور القابضة' : 'Nour Holding Co.');
        const side = (await page.locator('#sidebar').boundingBox())!;
        expect(lang === 'ar' ? side.x > 1000 : side.x === 0).toBeTruthy();
      } else {
        await expect(page.locator('#sidebar')).toBeHidden();
        await page.getByRole('button', { name: lang === 'ar' ? 'القائمة' : 'Menu' }).click();
        await expect(page.getByRole('dialog')).toBeVisible();
        await page.keyboard.press('Escape');
        await expect(page.getByRole('dialog')).toBeHidden();
      }
      await noHorizontalScroll(page);
    });
  }
}

test('employee sees exactly the employee menu; policy admin sees authoring and setup', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await page.goto('/tasks');
  await ready(page);
  const groups = () => page.locator('#sidebar [data-group]').evaluateAll((els) => els.map((e) => (e as HTMLElement).dataset.group));
  expect(await groups()).toEqual(['g.work', 'g.knowledge', 'g.me']);
  await expect(page.locator('#sidebar [data-nav] > span.truncate')).toHaveText(['My Tasks', 'Policy Library', 'My Acknowledgments', 'My Requests']);
  // My Tasks carries the open-task count (M12).
  await expect(page.locator('#sidebar [data-nav="tasks"]')).toHaveText(/^My Tasks\d+$/);
  await expect(page.getByRole('button', { name: 'Ask AI' })).toHaveCount(0);
  await page.getByTestId('avatar-menu').click();
  await page.locator('[data-identity="u05"]').click();
  await expect.poll(groups).toEqual(['g.work', 'g.knowledge', 'g.me', 'g.authoring', 'g.compliance', 'g.setup']);
});

test('language toggle is instant and keeps route and open modal', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/dev/design-kit');
  await ready(page);
  await page.getByTestId('open-modal').click();
  await expect(page).toHaveURL(/modal=dk-example/);
  await expect(page.getByRole('dialog', { name: 'Example modal' })).toBeVisible();
  // The header sits under the modal; toggle programmatically and time until <html dir> flips (M00-US-07: within 100 ms).
  const ms = await page.evaluate(() => new Promise<number>((resolve) => {
    const t0 = performance.now();
    new MutationObserver((_m, mo) => { mo.disconnect(); resolve(performance.now() - t0); })
      .observe(document.documentElement, { attributes: true, attributeFilter: ['dir'] });
    (document.querySelector('[data-testid=lang-toggle]') as HTMLButtonElement).click();
  }));
  expect(ms).toBeLessThan(100);
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');
  await expect(page.getByRole('dialog', { name: 'نافذة تجريبية' })).toBeVisible();
  await expect(page).toHaveURL(/\/dev\/design-kit\?modal=dk-example/);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toBeHidden();
  await expect(page.getByTestId('open-modal')).toBeFocused();
  await expect(page).not.toHaveURL(/modal=/);
});

test('modal deep link opens on load', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/dev/design-kit?modal=dk-example');
  await expect(page.getByRole('dialog', { name: 'Example modal' })).toBeVisible();
});

test('keyboard path: skip link → sidebar → header → main, focus visible', async ({ page }) => {
  await prime(page);
  await page.goto('/tasks');
  await ready(page);
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to main content' })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.locator('#sidebar [data-nav="tasks"]')).toBeFocused();
  expect(await page.evaluate(() => getComputedStyle(document.activeElement!).outlineStyle)).not.toBe('none');
  for (let i = 0; i < 4; i++) await page.keyboard.press('Tab');
  await expect(page.getByRole('textbox', { name: 'Search' })).toBeFocused();
  await page.getByRole('link', { name: 'Skip to main content' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#main')).toBeFocused();
});

test('Ctrl K opens the command palette and navigates', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/tasks');
  await ready(page);
  await page.keyboard.press('Control+k');
  await page.getByPlaceholder('Type a page name or search…').fill('Documents');
  await page.getByRole('option', { name: 'Documents', exact: true }).click();
  await expect(page).toHaveURL(/\/documents$/);
});

test('deep link without the permission shows the forbidden state and the API refuses too', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await page.goto('/audit');
  await expect(page.getByText('Not available for your role')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Go to my home page' })).toBeVisible();
  const api = await page.request.get('/api/v1/kernel/audit/verify', { headers: { 'X-Dev-User': 'u01' } });
  expect(api.status()).toBe(403);
});

test('unknown route shows not found', async ({ page }) => {
  await prime(page);
  await page.goto('/no-such-page');
  await expect(page.locator('#main').getByText('Page not found')).toBeVisible();
});

test('fonts are served locally, never from Google', async ({ page }) => {
  const external: string[] = [];
  page.on('request', (r) => { if (/fonts\.(googleapis|gstatic)\.com/.test(r.url())) external.push(r.url()); });
  await prime(page, { lang: 'ar' });
  await page.goto('/tasks');
  await ready(page);
  await page.evaluate(() => document.fonts.ready);
  expect(external).toEqual([]);
  expect(await page.evaluate(() => document.fonts.check('16px Almarai'))).toBe(true);
});

for (const [lang, theme] of combos) {
  test(`axe: shell and design kit ${lang}/${theme}: no serious or critical violations`, async ({ page }) => {
    await prime(page, { user: 'u05', lang, theme });
    await page.goto('/tasks');
    await ready(page);
    await axeClean(page);
    await page.goto('/dev/design-kit');
    await expect(page.locator('[data-section="misc"]')).toBeVisible();
    await axeClean(page);
  });
}
