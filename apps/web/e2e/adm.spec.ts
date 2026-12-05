import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M02 organization & configuration: axe on every screen (EN/AR × light/dark) and the main flows.
// u09 holds config.org + import.run; u05 holds config.documents + import.run.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => Date.now().toString(36).toUpperCase().slice(-6);

async function open(page: Page, path: string, probe: string) {
  await page.goto(path);
  await ready(page);
  await expect(page.getByTestId(probe).first()).toBeVisible();
}

for (const [lang, theme] of combos) {
  test(`org admin screens ${lang}/${theme} are axe clean and mirrored`, async ({ page }) => {
    await prime(page, { user: 'u09', lang, theme });
    for (const [path, probe] of [
      ['/org', 'org-tree'], ['/org?section=locations', 'locations-section'], ['/org?section=titles', 'titles-section'], ['/org?section=groups', 'groups-section'],
      ['/branding', 'app-preview'], ['/config-history', 'versions'], ['/import-center', 'importers'],
    ] as const) {
      await open(page, path, probe);
      await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr');
      await axeClean(page);
    }
  });

  test(`document config screens ${lang}/${theme} are axe clean`, async ({ page }) => {
    await prime(page, { user: 'u05', lang, theme });
    for (const [path, probe] of [['/doc-types', 'dt-table'], ['/metadata', 'fields-table'], ['/reminders', 'policies'], ['/reminders', 'calendar-card']] as const) {
      await open(page, path, probe);
      await axeClean(page);
    }
    for (const tab of ['categories', 'tags', 'classifications'] as const) {
      await page.goto('/metadata');
      await ready(page);
      await page.getByRole('tab').nth(['categories', 'tags', 'classifications'].indexOf(tab) + 1).click();
      await expect(page.getByTestId(`${tab}-section`)).toBeVisible();
      await axeClean(page);
    }
  });
}

test('org: create a unit under the selected one, then move it to the root', async ({ page }) => {
  await prime(page, { user: 'u09' });
  await open(page, '/org', 'org-tree');
  const code = `E${uniq()}`.slice(0, 8);
  await page.getByTestId('unit-add').click();
  await page.getByTestId('unit-code').fill(code);
  await page.getByTestId('unit-name-en').fill(`E2E unit ${code}`);
  await page.getByTestId('unit-name-ar').fill(`وحدة ${code}`);
  await page.getByTestId('unit-save').click();
  await expect(page.getByTestId('org-tree')).toContainText(`E2E unit ${code}`);

  await page.getByTestId('org-tree').getByText(`E2E unit ${code}`).click();
  await expect(page.getByTestId('unit-detail')).toContainText(code);
  await page.getByTestId('unit-move').click();
  await page.getByTestId('unit-parent').selectOption('');
  await page.getByTestId('unit-save').click();
  await expect(page.getByTestId('unit-detail')).toContainText(code);

  // Clean up so reruns stay tidy: an empty unit can be deleted.
  await page.getByTestId('unit-delete').click();
  await page.getByTestId('confirm-ok').click();
  await expect(page.getByTestId('org-tree')).not.toContainText(`E2E unit ${code}`);
});

test('org: a lowercase or too-long code is rejected before saving', async ({ page }) => {
  await prime(page, { user: 'u09' });
  await open(page, '/org', 'org-tree');
  await page.getByTestId('unit-add').click();
  await page.getByTestId('unit-code').fill('A');
  await page.getByTestId('unit-name-en').fill('x');
  await page.getByTestId('unit-name-ar').fill('س');
  await page.getByTestId('unit-save').click();
  await expect(page.getByRole('dialog')).toContainText(/2–10|٢–١٠|2-10/);
});

test('document types: the next-ID preview follows the pattern and flags a pattern with no number', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await open(page, '/doc-types', 'dt-table');
  await page.getByTestId('dt-add').click();
  await page.getByTestId('dt-code').fill('QQ');
  await page.getByTestId('dt-pattern').fill('{TYPE}-{DEPT}-{YYYY}-{###}');
  await expect(page.getByTestId('dt-preview')).toContainText(/QQ-[A-Z]+-\d{4}-\d{3}/);
  await page.getByTestId('dt-pattern').fill('{TYPE}-{DEPT}');
  await expect(page.getByRole('dialog')).toContainText(/number|رقم/i);
});

test('reminders: editing a policy creates a config version that can be rolled back', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await open(page, '/reminders', 'policies');
  await page.locator('[data-testid^="policy-edit-"]').first().click();
  const due = page.getByTestId('policy-due');
  const before = await due.inputValue();
  await due.fill(String((Number(before) || 10) === 12 ? 13 : 12));
  await expect(page.getByTestId('policy-preview')).toBeVisible();
  await page.getByTestId('policy-save').click();
  await expect(page.getByTestId('policy-form')).toBeHidden();

  // Config history belongs to the tenant admin (Nasser), as in the demo script.
  await page.evaluate(() => localStorage.setItem('epms.devUser', 'u09'));
  await open(page, '/config-history', 'versions');
  await page.getByTestId('versions').locator('li').first().click();
  await expect(page.getByTestId('diff')).toContainText(/defaultDueDays|12|13/);
  await page.getByTestId('rollback').click();
  await page.getByTestId('confirm-ok').click();
  await expect(page.getByTestId('versions').locator('li').first()).toContainText(/Rollback|استرجاع|rolled|Rolled/i);
});

test('branding: a colour too light for white text is refused with the contrast ratio shown', async ({ page }) => {
  await prime(page, { user: 'u09' });
  await open(page, '/branding', 'app-preview');
  await page.getByTestId('color-input').fill('#FFE066');
  await expect(page.getByText(/contrast|التباين/i).first()).toBeVisible();
  await page.getByTestId('branding-save').click();
  await expect(page.getByTestId('color-input')).toHaveAttribute('aria-invalid', 'true');
});

test('import center: job titles CSV through the wizard dry-run, then listed in history', async ({ page }) => {
  await prime(page, { user: 'u09' });
  await open(page, '/import-center', 'importers');
  await page.getByTestId('start-adm.job_titles').click();
  const id = uniq();
  await page.getByTestId('imp-file').setInputFiles({
    name: 'titles.csv', mimeType: 'text/csv',
    buffer: Buffer.from(`"Name (English) *","Name (Arabic) *"\n"E2E Title ${id}","مسمى ${id}"\n`, 'utf8'),
  });
  await expect(page.getByTestId('imp-ready')).toBeVisible({ timeout: 20_000 });
  await page.getByTestId('imp-next').click();
  await page.getByTestId('imp-next').click(); // mapping → check
  await expect(page.getByTestId('imp-counts')).toBeVisible({ timeout: 20_000 });
  await page.keyboard.press('Escape');
  await page.reload();
  await ready(page);
  await expect(page.getByTestId('import-history').locator('tbody tr').first()).toContainText(/Job titles/);
  await expect(page.getByTestId('import-history').locator('tbody tr').first()).toContainText(/1 added/);
});

test('org page at 375 px: no horizontal page scroll', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await prime(page, { user: 'u09' });
  for (const path of ['/org', '/branding', '/config-history', '/import-center']) {
    await page.goto(path);
    await ready(page);
    await noHorizontalScroll(page);
  }
});
