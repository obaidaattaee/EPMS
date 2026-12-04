import { expect, type Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

export type Lang = 'en' | 'ar';
export type Theme = 'light' | 'dark';

/** Sets persona, language and theme before the app boots (same keys the app persists). */
export async function prime(page: Page, opts: { user?: string; lang?: Lang; theme?: Theme } = {}) {
  await page.addInitScript(({ user, lang, theme }) => {
    if (sessionStorage.getItem('e2e.primed')) return;
    sessionStorage.setItem('e2e.primed', '1');
    localStorage.setItem('epms.devUser', user);
    localStorage.setItem('epms.lang', lang);
    localStorage.setItem('epms.theme', theme);
  }, { user: opts.user ?? 'u01', lang: opts.lang ?? 'en', theme: opts.theme ?? 'light' });
}

export async function ready(page: Page) {
  await expect(page.getByTestId('tenant-name').first()).not.toBeEmpty();
}

export async function noHorizontalScroll(page: Page) {
  const { sw, cw } = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, cw: document.documentElement.clientWidth }));
  expect(sw, 'page must not scroll horizontally').toBeLessThanOrEqual(cw);
}

/** Zero serious/critical axe violations (M00-US-08, US-11). */
export async function axeClean(page: Page) {
  await page.waitForTimeout(600); // let entrance animations finish so colours are measured at rest
  const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze();
  const bad = results.violations.filter((v) => v.impact === 'serious' || v.impact === 'critical');
  expect(bad.map((v) => `${v.id}: ${v.nodes.slice(0, 3).map((n) => n.target.join(' ')).join(' | ')}`)).toEqual([]);
}
