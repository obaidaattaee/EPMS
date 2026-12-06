import { expect, test, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M03 library & search. Personas: u01 employee (Sara), u03 author (Noura, IT), u05 policy admin (Reem),
// u06 compliance (Omar, not in "Finance approvers", so POL-FN-0009 is invisible to him).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => Date.now().toString(36).toUpperCase().slice(-6);

async function open(page: Page, path: string, probe: string) {
  await page.goto(path);
  await ready(page);
  await expect(page.getByTestId(probe).first()).toBeVisible({ timeout: 15_000 });
}

for (const [lang, theme] of combos) {
  test(`library screens ${lang}/${theme} are axe clean and mirrored`, async ({ page }) => {
    await prime(page, { user: 'u05', lang, theme });
    for (const [path, probe] of [
      ['/library', 'library-table'], ['/search?q=password', 'search-results'], ['/documents/POL-IT-0012', 'doc-content'],
      ['/documents', 'documents-table'], ['/import', 'imp-step-0'],
    ] as const) {
      await open(page, path, probe);
      await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr');
      await axeClean(page);
    }
    await page.goto('/documents/POL-IT-0012');
    await page.getByRole('tab').nth(1).click();
    await expect(page.getByTestId('related-list')).toBeVisible();
    await axeClean(page);
  });
}

test('library: "Applicable to me" hides retired documents; "All I can access" shows them; a category tile filters', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await open(page, '/library', 'library-table');
  const table = page.getByTestId('library-table');
  await expect(table.locator('tr[data-code="POL-IT-0012"]')).toBeVisible();
  await expect(table.locator('tr[data-code="POL-IT-0004"]')).toHaveCount(0);
  await page.getByRole('radio', { name: 'All I can access' }).click();
  await expect(table.locator('tr[data-code="POL-IT-0004"]')).toBeVisible();
  await page.getByTestId('category-tiles').locator('[data-category="fin"]').click();
  await expect(page.getByTestId('category-tiles').locator('[data-category="fin"]')).toHaveAttribute('aria-pressed', 'true');
  await expect(table.locator('tr[data-code="POL-FN-0005"]')).toBeVisible();
  await expect(table.locator('tr[data-code="POL-IT-0012"]')).toHaveCount(0);
});

test('library: search by ID, toggle a favourite, save and re-apply a view', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await open(page, '/library', 'library-table');
  await page.getByRole('radio', { name: 'All I can access' }).click();
  await page.getByTestId('list-search').fill('POL-IS-0001');
  const row = page.getByTestId('library-table').locator('tr[data-code="POL-IS-0001"]');
  await expect(row).toBeVisible();
  await expect(page.getByTestId('library-table').locator('tbody tr')).toHaveCount(1);
  const star = row.getByTestId(/^fav-/);
  const was = await star.getAttribute('aria-pressed');
  const flipped = was === 'true' ? 'false' : 'true';
  await star.click();
  await expect(star).toHaveAttribute('aria-pressed', flipped);
  await star.click(); // back to the seeded state
  await expect(star).toHaveAttribute('aria-pressed', was!);

  const name = `E2E view ${uniq()}`;
  await page.getByTestId('saved-views').click();
  await page.getByRole('menuitem', { name: 'Save view' }).click();
  await page.getByLabel('View name').fill(name);
  await page.getByTestId('save-view-confirm').click();
  await page.getByTestId('list-search').fill('');
  await page.getByTestId('saved-views').click();
  await page.getByRole('menuitem', { name, exact: true }).click();
  await expect(page.getByTestId('list-search')).toHaveValue('POL-IS-0001');
  await page.getByTestId('saved-views').click();
  await page.getByRole('menuitem', { name: `Delete view ${name}` }).click();
  await expect(page.getByText('View deleted')).toBeVisible();
});

test('search: Arabic normalization finds the AUP, and a clause hit deep-links to the highlighted clause', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await open(page, `/search?q=${encodeURIComponent('سياسه الاستخدام')}`, 'search-results');
  await expect(page.getByTestId('search-results').locator('[data-code="POL-IT-0012"]')).toBeVisible();

  await open(page, '/search?q=lost%20stolen%20devices%20reported', 'search-results');
  const hit = page.getByTestId('search-results').locator('[data-code="POL-IT-0012"]');
  await expect(hit.locator('mark').first()).toBeVisible();
  await expect(hit).toContainText('Clause 3.5');
  await hit.getByRole('link').click();
  await expect(page).toHaveURL(/\/documents\/POL-IT-0012#c3\.5$/);
  await expect(page.locator('[id="c3.5"]')).toHaveClass(/bg-\[var\(--feature\)\]/);
  await expect(page.locator('[id="c3.5"]')).toBeInViewport();
});

test('search: facets narrow results and live in the URL', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await open(page, '/search?q=policy', 'search-results');
  const typeFacet = page.locator('[data-facet="type"]');
  await typeFacet.getByRole('checkbox').first().check();
  await expect(page).toHaveURL(/type=/);
  await expect(page.getByTestId('search-count')).toBeVisible();
});

test('restricted: a compliance officer outside the assignment never sees POL-FN-0009', async ({ page }) => {
  await prime(page, { user: 'u06' });
  await page.goto('/search?q=Delegation%20of%20Authority');
  await ready(page);
  await expect(page.getByText('No results')).toBeVisible();
  await page.goto('/documents/POL-FN-0009');
  await ready(page);
  await expect(page.getByText('Document not found')).toBeVisible();
  await page.goto('/documents/POL-IT-0012');
  await page.getByRole('tab').nth(1).click();
  await expect(page.getByTestId('related-list')).not.toContainText('POL-FN-0009');
});

test('document page: retired banner, related labels with inverses, attachments, copy link', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  await prime(page, { user: 'u01' });
  await open(page, '/documents/POL-IT-0004', 'doc-header');
  await expect(page.getByTestId('retired-banner')).toBeVisible();
  await page.getByRole('tab').nth(1).click();
  await expect(page.getByTestId('related-list').locator('[data-rel="superseded_by"]')).toBeVisible();

  await open(page, '/documents/POL-IT-0012', 'doc-content');
  await page.getByRole('tab').nth(1).click();
  for (const label of ['implements', 'supports', 'references', 'supersedes']) await expect(page.getByTestId('related-list').locator(`[data-rel="${label}"]`)).toBeVisible();
  await page.getByRole('tab').nth(2).click();
  await expect(page.getByTestId('attachments')).toContainText('Approved software list.xlsx');
  await page.getByTestId('copy-link').click();
  await expect(page.getByText('Link copied')).toBeVisible();
  await expect(page.getByTestId('frameworks')).toContainText('CSCF');
});

test('document page: the Arabic reading language switches the title and text', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await open(page, '/documents/POL-IT-0012', 'doc-content');
  await page.getByRole('radio', { name: 'العربية' }).click();
  await expect(page.getByTestId('doc-header').locator('h2')).toHaveText('سياسة الاستخدام المقبول');
  await expect(page.getByTestId('doc-content')).toContainText('ساعتين');
});

test('documents: status tiles filter, a draft is created and deleted (BR-13 confirm)', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await open(page, '/documents', 'documents-table');
  await page.getByTestId('status-tiles').locator('[data-status="retired"]').click();
  await expect(page.getByTestId('documents-table').locator('tbody tr')).toHaveCount(1);
  await expect(page.getByTestId('documents-table').locator('tr[data-code="POL-IT-0004"]')).toBeVisible();
  await page.getByTestId('status-tiles').locator('[data-status="retired"]').click();

  // "New document" opens the M04 wizard; the draft itself is created through the API here (the wizard has its own tests).
  await page.getByTestId('new-document').click();
  await expect(page).toHaveURL(/\/documents\/new$/);
  const catalog = await (await page.request.get('/api/v1/lib/catalog', { headers: { 'X-Dev-User': 'u05' } })).json();
  const created = await page.request.post('/api/v1/aut/drafts', { headers: { 'X-Dev-User': 'u05' }, data: {
    typeCode: 'GDL', start: 'template',
    meta: { titleEn: `E2E draft ${uniq()}`, categoryId: catalog.categories[0].id, departmentCode: 'IT', classification: 'internal', masterLanguage: 'en' },
  } });
  expect(created.status()).toBe(201);
  await page.goto(`/documents/${(await created.json()).code}`);
  await expect(page).toHaveURL(/\/documents\/GDL-IT-\d+/);
  const code = page.url().split('/').pop()!;
  await open(page, '/documents', 'documents-table');
  await page.getByTestId('list-search').fill(code);
  await page.getByTestId(`delete-${code}`).click();
  await expect(page.getByRole('dialog')).toContainText('Only drafts that were never approved can be deleted.');
  await page.getByTestId('confirm-ok').click();
  await expect(page.getByText('Draft deleted')).toBeVisible();
  await expect(page.getByTestId(`delete-${code}`)).toHaveCount(0);
});

test('documents: an author sees only their own and their department\'s documents, and no delete on approved ones', async ({ page }) => {
  await prime(page, { user: 'u03' });
  await open(page, '/documents', 'documents-table');
  const rows = page.getByTestId('documents-table').locator('tbody tr');
  await expect(rows.first()).toBeVisible();
  for (const code of await rows.evaluateAll((trs) => trs.map((tr) => tr.getAttribute('data-code') ?? ''))) expect(code).toMatch(/-IT-|-IS-/);
  await expect(page.getByTestId('delete-PRC-IT-0014')).toHaveCount(0);
});

test('bulk import: dry run shows errors and warnings, then imports the valid rows as drafts', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await open(page, '/import', 'imp-step-0');
  const id = uniq();
  const csv = [
    '"Title (English)","Title (Arabic)","Type code *","Category *","Department code *","Owner e-mail *","Classification","Effective date"',
    `"E2E Guide ${id} A","دليل ${id}","GDL","ops","OPS","sara.alqahtani@nour.example","internal","2025-01-01"`,
    `"E2E Guide ${id} B","","GDL","ops","OPS","sara.alqahtani@nour.example","internal","2025-01-01"`,
    `"E2E Guide ${id} C","دليل ج","GDL","ops","OPS","nobody@nowhere.example","internal","2025-01-01"`,
  ].join('\n');
  await page.getByTestId('imp-sheet').setInputFiles({ name: 'legacy.csv', mimeType: 'text/csv', buffer: Buffer.from(csv, 'utf8') });
  await expect(page.getByTestId('imp-validate')).toBeEnabled({ timeout: 30_000 });
  await page.getByTestId('imp-validate').click();
  await expect(page.getByTestId('imp-counts')).toBeVisible({ timeout: 30_000 });
  await expect(page.locator('[data-count="ok"]')).toHaveText('1');
  await expect(page.locator('[data-count="warn"]')).toHaveText('1');
  await expect(page.locator('[data-count="err"]')).toHaveText('1');
  await expect(page.getByTestId('imp-issues').locator('[data-code="owner_not_found"]')).toBeVisible();
  await expect(page.getByTestId('imp-issues').locator('[data-code="arabic_title_missing"]')).toBeVisible();
  await page.getByTestId('imp-commit').click();
  await expect(page.getByText('Import complete')).toBeVisible({ timeout: 60_000 });
  await open(page, '/documents', 'documents-table');
  await page.getByTestId('list-search').fill(`E2E Guide ${id}`);
  await expect(page.getByTestId('documents-table').locator('tbody tr')).toHaveCount(2);
});

test('⌘K: typing a document ID suggests it and opens the document', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await open(page, '/library', 'library-table');
  await page.keyboard.press('Control+K');
  await page.getByRole('dialog').getByRole('combobox').fill('POL-IT-0012');
  await page.getByRole('option', { name: /POL-IT-0012 · Acceptable Use Policy/ }).click();
  await expect(page).toHaveURL(/\/documents\/POL-IT-0012$/);
});

test('library and document page at 375 px: stacked cards, no horizontal page scroll', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await prime(page, { user: 'u01' });
  await open(page, '/library', 'library-cards');
  await noHorizontalScroll(page);
  await open(page, '/documents/POL-IT-0012', 'doc-content');
  await noHorizontalScroll(page);
  await open(page, '/search?q=password', 'search-results');
  await noHorizontalScroll(page);
});
