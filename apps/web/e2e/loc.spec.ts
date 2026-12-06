import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M06 bilingual content. Personas: u05 policy admin (Reem: edits every document), u06 compliance (Omar: reviews), u07 auditor (Lina: reads
// the grid, never writes), u01 employee (Sara: prefers Arabic). Seed: POL-IT-0012 v4.0 (in review) flags 3.2, 3.4 and the new 3.5 in Arabic;
// PRC-IS-0007 (published) has its last two Arabic clauses outdated; STD-IT-0011 has no Arabic variant.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const uniq = () => Date.now().toString(36).toUpperCase().slice(-6);

interface Draft { documentId: string; versionId: string; code: string }
interface Node { type: string; attrs?: Record<string, unknown>; content?: Node[]; text?: string }

async function openGrid(page: Page, code: string, lang: Lang = 'ar') {
  await page.goto(`/documents/${code}/translate?lang=${lang}`);
  await ready(page);
  await expect(page.getByTestId('translate-page').or(page.getByTestId('translate-empty'))).toBeVisible({ timeout: 20_000 });
}

const row = (page: Page, key: string) => page.getByTestId(`row-${key}`);

/** A guideline draft that lists Arabic, with every master clause written (template clauses start empty). */
async function bilingualDraft(request: APIRequestContext, user = 'u05'): Promise<Draft> {
  const catalog = await (await request.get('/api/v1/lib/catalog', as(user))).json() as { categories: { id: string }[] };
  const r = await request.post('/api/v1/aut/drafts', {
    ...as(user),
    data: { typeCode: 'GDL', start: 'template', meta: { titleEn: `E2E translation ${uniq()}`, titleAr: 'دليل ترجمة اختباري', categoryId: catalog.categories[0]!.id, departmentCode: 'IT', classification: 'internal', masterLanguage: 'en' } },
  });
  expect(r.status(), await r.text()).toBe(201);
  const d = await r.json() as Draft;
  const doc = await request.get(`/api/v1/lib/documents/${d.documentId}`, as(user));
  const patch = await request.patch(`/api/v1/lib/documents/${d.documentId}`, { headers: { 'X-Dev-User': user, 'If-Match': doc.headers().etag ?? '' }, data: { languages: ['en', 'ar'] } });
  expect(patch.ok(), await patch.text()).toBeTruthy();
  let n = 0;
  await editMaster(request, d.versionId, (clause) => { clause.content = [{ type: 'text', text: `Rule number ${++n} applies to every employee.` }]; }, user);
  return d;
}

/** Rewrites master clauses through the editor's save endpoint (the same path a browser save takes). `pick` limits which clauses change. */
async function editMaster(request: APIRequestContext, versionId: string, change: (clause: Node, index: number) => void, user = 'u05', pick?: (index: number) => boolean) {
  const cur = await request.get(`/api/v1/aut/versions/${versionId}/variants/en`, as(user));
  const body = await cur.json() as { variant: { content: Node } };
  let i = 0;
  const walk = (node: Node) => {
    if (node.type === 'clause') { const idx = i++; if (!pick || pick(idx)) change(node, idx); }
    node.content?.forEach(walk);
  };
  walk(body.variant.content);
  const put = await request.put(`/api/v1/aut/versions/${versionId}/variants/en`, { headers: { 'X-Dev-User': user, 'If-Match': cur.headers().etag ?? '' }, data: { content: body.variant.content } });
  expect(put.ok(), await put.text()).toBeTruthy();
}

const removeDraft = (request: APIRequestContext, d: Draft) => request.delete(`/api/v1/lib/documents/${d.documentId}`, as('u05'));

for (const [lang, theme] of combos) {
  test(`translation grid and reader banners ${lang}/${theme} are axe clean, mirrored and have no horizontal scroll`, async ({ page }) => {
    await prime(page, { user: 'u05', lang, theme });
    await openGrid(page, 'POL-IT-0012');
    await expect(page.locator('html')).toHaveAttribute('dir', lang === 'ar' ? 'rtl' : 'ltr');
    await expect(row(page, 'c3-2')).toBeVisible();
    await axeClean(page);
    await noHorizontalScroll(page);
    // Banner B on a published document whose Arabic is out of date.
    await page.goto('/documents/PRC-IS-0007');
    await ready(page);
    await page.getByTestId('read-ar').click();
    await expect(page.getByTestId('banner-b')).toBeVisible({ timeout: 20_000 });
    await axeClean(page);
  });
}

test('read-only grid of a version in review: only the clauses whose master changed are flagged, with a mini redline', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await openGrid(page, 'POL-IT-0012');
  await expect(page.getByTestId('tr-locked')).toBeVisible();
  await expect(page.getByTestId('tr-sub')).toHaveText('POL-IT-0012 · v4.0 · EN → AR');
  await expect(row(page, 'c3-2')).toHaveAttribute('data-state', 'outdated');
  await expect(row(page, 'c3-4')).toHaveAttribute('data-state', 'outdated');
  await expect(row(page, 'c3-5')).toHaveAttribute('data-state', 'untranslated');
  await expect(row(page, 'c3-5')).toHaveAttribute('data-change', 'added');
  const flagged = await page.locator('[data-row]').evaluateAll((els) => els.filter((e) => (e as HTMLElement).dataset.state !== 'current').map((e) => e.getAttribute('data-testid')));
  expect(flagged).toEqual(['row-c3-2', 'row-c3-4', 'row-c3-5']);
  await expect(row(page, 'c3-2').getByTestId('master-diff').locator('ins, .diff-ins').first()).toBeVisible();
  await expect(page.getByTestId('tr-input')).toHaveCount(0);
  await expect(page.getByTestId('mark-current')).toBeDisabled();
  // Filter pills.
  await page.getByRole('radio', { name: /^Flagged/ }).click();
  await expect(page.locator('[data-row]')).toHaveCount(3);
  await page.getByRole('radio', { name: /^Untranslated/ }).click();
  await expect(page.locator('[data-row]')).toHaveCount(1);
});

test('the auditor reads the grid but has no actions; the employee cannot open it', async ({ page, browser }) => {
  await prime(page, { user: 'u07' });
  await openGrid(page, 'POL-IT-0012');
  await expect(row(page, 'c3-2')).toBeVisible();
  await expect(page.getByTestId('confirm')).toHaveCount(0);
  await expect(page.getByTestId('mark-updated')).toHaveCount(0);
  await expect(page.getByTestId('tr-input')).toHaveCount(0);

  const ctx = await browser.newContext();
  const sara = await ctx.newPage();
  await prime(sara, { user: 'u01' });
  await sara.goto('/documents/POL-IT-0012/translate?lang=ar');
  await ready(sara);
  await expect(sara.getByTestId('translate-page')).toHaveCount(0);
  await ctx.close();
});

test('reader: banner B with "updated in English" per clause, and notice A with the Arabic pill disabled', async ({ page, browser, request }) => {
  expect((await request.patch('/api/v1/me/preferences', { ...as('u01'), data: { preferredLanguage: 'ar' } })).ok()).toBe(true); // the seed value
  // Sara prefers Arabic: PRC-IS-0007 opens in Arabic with banner B and links on the outdated clauses only.
  await prime(page, { user: 'u01', lang: 'ar' });
  await page.goto('/documents/PRC-IS-0007');
  await ready(page);
  await expect(page.getByTestId('banner-b')).toBeVisible({ timeout: 20_000 });
  await expect(page.getByTestId('outdated-link')).toHaveCount(2);
  await page.getByTestId('outdated-link').first().getByRole('button').click();
  await expect(page.getByTestId('outdated-master').first()).toHaveAttribute('lang', 'en');
  await expect(page.getByTestId('outdated-master').first()).toBeVisible();
  // English hides the banner.
  await page.getByTestId('read-en').click();
  await expect(page.getByTestId('banner-b')).toHaveCount(0);

  // STD-IT-0011 has no Arabic: notice A and a disabled Arabic pill.
  const ctx = await browser.newContext();
  const omar = await ctx.newPage();
  await prime(omar, { user: 'u06' });
  await omar.goto('/documents/STD-IT-0011');
  await ready(omar);
  await expect(omar.getByTestId('read-ar')).toBeDisabled({ timeout: 20_000 });
  await ctx.close();
});

test('start, translate and mark current; master edits flag only changed clauses; confirm, update and remove resolve them (BR-19)', async ({ page, request }) => {
  test.setTimeout(150_000);
  const d = await bilingualDraft(request);
  try {
    await prime(page, { user: 'u05' });
    // The editor header shows Arabic as missing and opens the grid.
    await page.goto(`/documents/${d.code}/edit`);
    await ready(page);
    await expect(page.getByTestId('tr-chip-ar')).toBeVisible({ timeout: 20_000 });
    await page.getByTestId('open-translation').click();
    await expect(page.getByTestId('translate-empty')).toBeVisible();

    // Start: every row untranslated, status in progress, mark current blocked.
    await page.getByTestId('start-translation').click();
    await expect(page.getByTestId('translate-page')).toBeVisible();
    await expect(page.getByTestId('tr-status')).toContainText(/out of date|In progress/);
    const rows = page.locator('[data-row]');
    const total = await rows.count();
    expect(total).toBeGreaterThan(4);
    await expect(page.locator('[data-row][data-state="untranslated"]')).toHaveCount(total);
    await expect(page.getByTestId('tr-br19')).toBeVisible();
    await expect(page.getByTestId('mark-current')).toBeDisabled();

    // Translate every row: type, leave the field (saves), mark updated.
    for (let i = 0; i < total; i++) {
      const r = rows.nth(i);
      const input = r.getByTestId('tr-input');
      await input.fill(`ترجمة البند ${i + 1}`);
      await input.blur();
      await expect(r.getByTestId('mark-updated')).toBeEnabled();
      await r.getByTestId('mark-updated').click();
      await expect(r).toHaveAttribute('data-state', 'current');
    }
    await expect(page.getByTestId('tr-br19')).toHaveCount(0);
    await expect(page.getByTestId('tr-pct')).toHaveText('100%');
    await page.getByTestId('mark-current').click();
    await expect(page.getByTestId('tr-status')).toHaveText('Current');

    // Master edits: whitespace only on clause 1, a real change on clause 2 and on clause 3.
    await editMaster(request, d.versionId, (c, i) => {
      c.content = [{ type: 'text', text: i === 0 ? 'Rule  number 1 applies to every   employee.' : `Rule number ${i + 1} applies to every employee and contractor.` }];
    }, 'u05', (i) => i < 3);
    await page.reload();
    await ready(page);
    await expect(page.locator('[data-row][data-state="outdated"]')).toHaveCount(2, { timeout: 20_000 });
    await expect(page.getByTestId('tr-status')).toHaveText('2 clauses out of date');
    const [firstKey, secondKey] = await page.locator('[data-row][data-state="outdated"]').evaluateAll((els) => els.map((e) => e.getAttribute('data-testid')!));
    const first = page.getByTestId(firstKey!);
    const secondRow = page.getByTestId(secondKey!);
    await expect(first.getByTestId('master-diff')).toContainText('contractor');
    await expect(page.getByTestId('mark-current')).toBeDisabled();

    // Mark updated needs an edit; confirm unchanged doesn't.
    await expect(first.getByTestId('mark-updated')).toBeDisabled();
    await first.getByTestId('confirm').click();
    await expect(first).toHaveAttribute('data-state', 'current');
    await secondRow.getByTestId('tr-input').fill('ترجمة محدّثة تشمل المتعاقدين');
    await secondRow.getByTestId('tr-input').blur();
    await secondRow.getByTestId('mark-updated').click();
    await expect(secondRow).toHaveAttribute('data-state', 'current');

    // A clause removed from the master: remove it from the translation too.
    const cur = await request.get(`/api/v1/aut/versions/${d.versionId}/variants/en`, as('u05'));
    const body = await cur.json() as { variant: { content: Node } };
    let removedKey = '';
    // The last section's clause goes (its heading stays).
    const prune = (doc: Node): boolean => {
      const section = [...(doc.content ?? [])].reverse().find((n) => n.type === 'section' && n.content?.some((c) => c.type === 'clause'));
      if (!section) return false;
      const idx = section.content!.findIndex((c) => c.type === 'clause');
      removedKey = String(section.content![idx]!.attrs!.stableKey);
      section.content!.splice(idx, 1);
      return true;
    };
    expect(prune(body.variant.content)).toBeTruthy();
    const put = await request.put(`/api/v1/aut/versions/${d.versionId}/variants/en`, { headers: { 'X-Dev-User': 'u05', 'If-Match': cur.headers().etag ?? '' }, data: { content: body.variant.content } });
    expect(put.ok(), await put.text()).toBeTruthy();
    await page.reload();
    await ready(page);
    const removed = row(page, removedKey);
    await expect(removed).toHaveAttribute('data-change', 'removed', { timeout: 20_000 });
    await removed.getByTestId('remove').click();
    await expect(row(page, removedKey)).toHaveCount(0);

    // Every flag resolved: current again only after the explicit mark.
    await expect(page.getByTestId('tr-br19')).toHaveCount(0);
    await expect(page.getByTestId('tr-status')).toHaveText('In progress');
    await page.getByTestId('mark-current').click();
    await expect(page.getByTestId('tr-status')).toHaveText('Current');
  } finally { await removeDraft(request, d); }
});

test('Arabic interface: the grid swaps its columns while each column keeps the direction of its own language', async ({ page }) => {
  await prime(page, { user: 'u05', lang: 'ar' });
  await openGrid(page, 'POL-IT-0012');
  const master = row(page, 'c3-2').getByTestId('cell-master');
  const translation = row(page, 'c3-2').getByTestId('cell-translation');
  await expect(master).toHaveAttribute('dir', 'ltr');
  await expect(translation).toHaveAttribute('dir', 'rtl');
  const [m, t] = await Promise.all([master.boundingBox(), translation.boundingBox()]);
  expect(m!.x).toBeGreaterThan(t!.x); // RTL: the master column sits on the right
});

test('keyboard: Alt+Down moves to the next flagged clause', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await openGrid(page, 'POL-IT-0012');
  await page.locator('[data-row]').first().focus();
  await page.keyboard.press('Alt+ArrowDown');
  await expect(row(page, 'c3-2')).toBeFocused();
  await page.keyboard.press('Alt+ArrowDown');
  await expect(row(page, 'c3-4')).toBeFocused();
  await page.keyboard.press('Alt+ArrowUp');
  await expect(row(page, 'c3-2')).toBeFocused();
});

test('mobile: one column at a time with a master toggle', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await prime(page, { user: 'u05' });
  await openGrid(page, 'POL-IT-0012');
  await expect(page.getByTestId('toggle-master')).toBeVisible();
  await expect(row(page, 'c3-2').getByTestId('cell-master')).toBeVisible();
  await page.getByTestId('toggle-master').click();
  await expect(row(page, 'c3-2').getByTestId('cell-master')).toBeHidden();
  await noHorizontalScroll(page);
});
