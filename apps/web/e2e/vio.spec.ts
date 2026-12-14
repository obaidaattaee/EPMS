import { expect, test, type Browser, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M16 speak-up. Personas: u01 Sara (employee: reports, named or anonymous), u08 Majed (investigator: intake lead on every new case),
// u06 Omar (compliance: no case access), plus a second browser context with no identity at all for the public follow-up page.
// Every test files its own reports; the six seeded cases are only read. Serial: the newest case in Majed's list is the one just filed.
test.describe.configure({ mode: 'serial' });

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }

/** Files a report through the My Requests modal and returns the key shown on the receipt. */
async function report(page: Page, text: string, anonymous = true, doc?: string) {
  await open(page, `/requests?section=reports&modal=report${doc ? `&doc=${doc}` : ''}`);
  const form = page.getByTestId('vio-report-form');
  await expect(form).toBeVisible();
  const anon = page.getByTestId('vio-anon');
  await expect(anon).toBeChecked();
  if (!anonymous) await anon.uncheck();
  await page.getByTestId('vio-category').selectOption({ label: 'Data misuse' });
  if (doc) await expect(page.getByTestId('vio-doc')).toHaveValue(doc);
  await page.getByTestId('vio-what').fill(text);
  await page.getByTestId('vio-submit').click();
  await expect(page.getByTestId('vio-receipt')).toBeVisible();
  const key = (await page.getByTestId('vio-key').textContent())!.trim();
  expect(key).toMatch(/^VC-[0-9A-Z]{4}-[0-9A-Z]{4}$/);
  return key;
}

/** A fresh context with no identity, primed only for language and theme; collects every request host it makes. */
async function publicPage(browser: Browser, lang: Lang = 'en', theme: Theme = 'light') {
  const ctx = await browser.newContext();
  const page = await ctx.newPage();
  await page.addInitScript(({ lang, theme }) => { localStorage.setItem('epms.lang', lang); localStorage.setItem('epms.theme', theme); localStorage.removeItem('epms.devUser'); }, { lang, theme });
  const hosts = new Set<string>();
  page.on('request', (r) => hosts.add(new URL(r.url()).host));
  return { ctx, page, hosts };
}

async function followUp(page: Page, key: string) {
  await page.goto('/speak-up/follow-up');
  await page.getByTestId('vio-pub-key-input').fill(key);
  await page.getByTestId('vio-pub-open').click();
  await expect(page.getByTestId('vio-pub-case')).toBeVisible();
}

test.describe('report and follow up', () => {
  test('Sara reports anonymously from a policy; it is not in her list; the key opens it with no sign-in and no third-party calls', async ({ page, browser }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/documents/POL-IT-0012');
    await page.getByTestId('doc-report-concern').click();
    await expect(page).toHaveURL(/section=reports.*modal=report.*doc=POL-IT-0012/);
    const text = `USB copy ${uniq()}`;
    const key = await report(page, text, true, 'POL-IT-0012');
    await page.getByTestId('vio-receipt-close').click();
    await expect(page.getByTestId('my-reports')).toBeVisible();
    await expect(page.getByTestId('my-report-row').filter({ hasText: key })).toHaveCount(0);

    const pub = await publicPage(browser);
    await followUp(pub.page, key.toLowerCase());
    await expect(pub.page.getByTestId('vio-pub-case')).toHaveAttribute('data-status', 'new');
    await expect(pub.page.getByTestId('vio-stepper')).toHaveAttribute('data-current', 'new');
    // Nothing leaves the origin: no fonts, analytics or CDNs on the public page.
    expect([...pub.hosts].filter((h) => h !== new URL(pub.page.url()).host)).toEqual([]);
    await pub.ctx.close();
  });

  test('a wrong key gets the same neutral message', async ({ browser }) => {
    const pub = await publicPage(browser);
    await pub.page.goto('/speak-up/follow-up');
    await pub.page.getByTestId('vio-pub-key-input').fill('VC-AAAA-AAAA');
    await pub.page.getByTestId('vio-pub-open').click();
    await expect(pub.page.getByText(/did not open a case|Too many attempts/)).toBeVisible();
    await pub.ctx.close();
  });

  test('a named report shows in My reports with its status', async ({ page }) => {
    await prime(page, { user: 'u01' });
    const key = await report(page, `Named ${uniq()}`, false);
    await page.getByTestId('vio-receipt-close').click();
    const row = page.getByTestId('my-report-row').filter({ hasText: key });
    await expect(row).toBeVisible();
    await expect(row.getByTestId('vio-status')).toHaveAttribute('data-status', 'new');
  });
});

test.describe('case workspace', () => {
  test('Majed triages, writes to the reporter and keeps a private note; the reporter sees the message, never the note; closing needs a finding', async ({ page, browser }) => {
    await prime(page, { user: 'u01' });
    const text = `Workspace ${uniq()}`;
    const key = await report(page, text);

    const lead = await browser.newPage();
    await prime(lead, { user: 'u08' });
    await open(lead, '/cases');
    await expect(lead.getByTestId('vio-kpis')).toBeVisible();
    await lead.getByTestId('vio-case-row').filter({ hasText: `-${key.slice(-2)}` }).first().click();
    await expect(lead.getByTestId('vio-description')).toHaveText(text);
    await expect(lead.getByTestId('vio-case')).toHaveAttribute('data-status', 'new');

    await lead.getByTestId('vio-to-triage').click();
    await lead.getByTestId('vio-status-confirm').click();
    await expect(lead.getByTestId('vio-case')).toHaveAttribute('data-status', 'triage');
    const message = `Can you say when? ${uniq()}`;
    await lead.getByTestId('vio-message').fill(message);
    await lead.getByTestId('vio-send').click();
    await expect(lead.getByTestId('vio-msg').filter({ hasText: message })).toBeVisible();
    await lead.getByRole('tab', { name: /Team notes/ }).click();
    const note = `Private ${uniq()}`;
    await lead.getByTestId('vio-note-input').fill(note);
    await lead.getByTestId('vio-add-note').click();
    await expect(lead.getByTestId('vio-note').filter({ hasText: note })).toBeVisible();

    const pub = await publicPage(browser);
    await followUp(pub.page, key);
    await expect(pub.page.getByTestId('vio-pub-msg').filter({ hasText: message })).toBeVisible();
    await expect(pub.page.getByText(note)).toHaveCount(0);
    await pub.page.getByTestId('vio-pub-message').fill('Last Tuesday, around 4 pm.');
    await pub.page.getByTestId('vio-pub-send').click();
    await expect(pub.page.getByTestId('vio-pub-msg').filter({ hasText: 'Last Tuesday' })).toHaveAttribute('data-side', 'reporter');

    await lead.reload();
    await expect(lead.getByTestId('vio-msg').filter({ hasText: 'Last Tuesday' })).toHaveAttribute('data-side', 'reporter');
    await lead.getByTestId('vio-to-investigating').click();
    await lead.getByTestId('vio-status-confirm').click();
    await expect(lead.getByTestId('vio-case')).toHaveAttribute('data-status', 'investigating');
    await lead.getByTestId('vio-to-closed_sub').click();
    await expect(lead.getByTestId('vio-status-confirm')).toBeDisabled();
    await lead.getByTestId('vio-finding-input').fill('Confirmed from the access logs.');
    await lead.getByTestId('vio-status-confirm').click();
    await expect(lead.getByTestId('vio-case')).toHaveAttribute('data-status', 'closed_sub');
    await expect(lead.getByTestId('vio-finding')).toContainText('Confirmed');

    await pub.page.reload();
    await expect(pub.page.getByTestId('vio-pub-case')).toHaveAttribute('data-status', /^closed/);
    await expect(pub.page.getByTestId('vio-pub-message')).toHaveCount(0);
    await pub.ctx.close();
    await lead.close();
  });

  test('compliance has no case screens even by URL', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/tasks');
    await expect(page.locator('#sidebar [data-nav="cases"]')).toHaveCount(0);
    await page.goto('/cases');
    await expect(page.getByTestId('vio-cases')).toHaveCount(0);
    await page.goto('/cases/CASE-0001');
    await expect(page.getByTestId('vio-case')).toHaveCount(0);
  });
});

test.describe('accessibility and layout', () => {
  for (const [lang, theme] of combos) {
    test(`cases, case, report form and follow-up are axe-clean · ${lang} ${theme}`, async ({ page, browser }) => {
      await prime(page, { user: 'u08', lang, theme });
      await open(page, '/cases');
      await expect(page.getByTestId('vio-case-row').first()).toBeVisible();
      await axeClean(page);
      await open(page, '/cases/CASE-0001');
      await expect(page.getByTestId('vio-case')).toBeVisible();
      await axeClean(page);
      await open(page, '/requests?section=reports&modal=report');
      await expect(page.getByTestId('vio-report-form')).toBeVisible();
      await axeClean(page);
      const pub = await publicPage(browser, lang, theme);
      await pub.page.goto('/speak-up/follow-up');
      await expect(pub.page.getByTestId('vio-pub-key')).toBeVisible();
      await axeClean(pub.page);
      await pub.ctx.close();
    });
  }

  test('375 px: follow-up, report page and case list fit the screen', async ({ page, browser }) => {
    await page.setViewportSize({ width: 375, height: 812 });
    await prime(page, { user: 'u08' });
    await open(page, '/cases');
    await expect(page.getByTestId('vio-case-row').first()).toBeVisible();
    await noHorizontalScroll(page);
    const pub = await publicPage(browser);
    await pub.page.setViewportSize({ width: 375, height: 812 });
    await pub.page.goto('/speak-up/report');
    await expect(pub.page.getByTestId('vio-report-form')).toBeVisible();
    await noHorizontalScroll(pub.page);
    await followUp(pub.page, 'VC-7K2P-91');
    await noHorizontalScroll(pub.page);
    await pub.ctx.close();
  });
});
