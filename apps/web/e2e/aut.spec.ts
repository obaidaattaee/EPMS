import { expect, test, type APIRequestContext, type Browser, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M04 authoring. Personas: u03 author (Noura, IT), u19 author (Saad, co-author), u05 policy admin (Reem),
// u07 auditor (Lina: reads drafts, can't edit), u01 employee (Sara).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const uniq = () => Date.now().toString(36).toUpperCase().slice(-6);
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });

interface Draft { documentId: string; versionId: string; code: string }

async function createDraft(request: APIRequestContext, user: string, title: string, coAuthors: string[] = []): Promise<Draft> {
  const catalog = await (await request.get('/api/v1/lib/catalog', as(user))).json() as { categories: { id: string; key: string }[] };
  const r = await request.post('/api/v1/aut/drafts', {
    ...as(user),
    data: {
      typeCode: 'GDL', start: 'template',
      meta: { titleEn: title, titleAr: 'مسودة اختبار', categoryId: catalog.categories[0]!.id, departmentCode: 'IT', classification: 'internal', masterLanguage: 'en' },
    },
  });
  expect(r.status(), await r.text()).toBe(201);
  const d = await r.json() as Draft;
  if (coAuthors.length) {
    const ids = await Promise.all(coAuthors.map(async (u) => ((await (await request.get('/api/v1/me', as(u))).json()) as { userId: string }).userId));
    expect((await request.put(`/api/v1/aut/versions/${d.versionId}/coauthors`, { ...as(user), data: { userIds: ids } })).ok()).toBeTruthy();
  }
  return d;
}

const removeDraft = async (request: APIRequestContext, user: string, d: Draft) => {
  await request.delete(`/api/v1/lib/documents/${d.documentId}`, as(user));
};

/** Text of the first clause of section n (1-based), as the server's projection holds it. */
async function serverClause(request: APIRequestContext, user: string, code: string, number: string) {
  const v = await (await request.get(`/api/v1/aut/editor/${code}`, as(user))).json() as { clauses: { number: string; textPlain: string }[] };
  return v.clauses.find((c) => c.number === number)?.textPlain ?? '';
}

async function openEditor(page: Page, code: string) {
  await page.goto(`/documents/${code}/edit`);
  await ready(page);
  await expect(page.getByTestId('editor-content')).toBeVisible({ timeout: 20_000 });
  await expect(page.getByTestId('save-status')).not.toHaveAttribute('data-state', 'connecting', { timeout: 20_000 });
}

/** Puts the caret at the end of clause n.1 (the clause right after section n's heading). */
async function caretInClause(page: Page, section: number) {
  const clause = page.locator(`.epms-doc p[data-number="${section}.1"]`);
  await clause.click({ position: { x: 400, y: 8 } });
  await page.keyboard.press('End');
}

async function newContext(browser: Browser, user: string, lang: Lang = 'en') {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await ctx.newPage();
  await prime(page, { user, lang });
  return { ctx, page };
}

for (const [lang, theme] of combos) {
  test(`authoring screens ${lang}/${theme} are axe clean`, async ({ page, request }) => {
    await prime(page, { user: 'u05', lang, theme });
    await page.goto('/documents/new');
    await ready(page);
    await expect(page.getByTestId('step-type')).toBeVisible();
    await axeClean(page);
    await page.getByTestId('wizard-next').click();
    await expect(page.getByTestId('step-details')).toBeVisible();
    await axeClean(page);
    await page.getByTestId('wizard-discard').click();

    await page.goto('/doc-templates');
    await expect(page.getByTestId('template-editor')).toBeVisible({ timeout: 15_000 });
    await axeClean(page);
    await noHorizontalScroll(page);

    const d = await createDraft(request, 'u05', `E2E axe ${uniq()}`);
    try {
      await openEditor(page, d.code);
      await axeClean(page);
      await noHorizontalScroll(page);
    } finally { await removeDraft(request, 'u05', d); }
  });
}

test('wizard (EN): ID preview, title validation with focus, blank template → editor with guided sections', async ({ page, request }) => {
  await prime(page, { user: 'u03' });
  await page.goto('/documents');
  await ready(page);
  await page.getByTestId('new-document').click();
  await expect(page).toHaveURL(/\/documents\/new$/);
  await page.locator('[data-type="POL"]').click();
  await expect(page.getByTestId('template-sections')).toContainText('Purpose');
  await page.getByTestId('wizard-next').click();

  await page.getByTestId('department').selectOption('IT');
  await expect(page.getByTestId('id-preview')).toHaveText(/^POL-IT-\d{4}$/);
  const previewed = (await page.getByTestId('id-preview').textContent())!;
  await page.getByTestId('wizard-next').click();
  await expect(page.getByText('Enter a title so people can find this document.')).toBeVisible();
  await expect(page.getByTestId('title-en')).toBeFocused();

  const title = `E2E wizard ${uniq()}`;
  await page.getByTestId('title-en').fill(title);
  await page.getByTestId('category').selectOption({ index: 1 });
  await page.getByRole('radio', { name: 'Internal' }).click();
  const custom = page.getByTestId('custom-fields');
  if (await custom.count()) {
    for (const input of await custom.locator('input[aria-required="true"], input[required]').all()) await input.fill('NCA ECC-1');
    for (const select of await custom.locator('select').all()) await select.selectOption({ index: 1 });
  }
  await page.getByTestId('wizard-next').click();
  await expect(page.getByTestId('step-start')).toBeVisible();
  await expect(page.locator('[data-start="ai"]')).toBeDisabled();
  await expect(page.locator('[data-start="framework"]')).toBeDisabled();
  await page.getByTestId('wizard-next').click();

  await expect(page).toHaveURL(/\/documents\/POL-IT-\d{4}\/edit$/, { timeout: 20_000 });
  const code = page.url().split('/').at(-2)!;
  expect(code).toBe(previewed);
  await expect(page.getByTestId('editor-content')).toBeVisible({ timeout: 20_000 });
  await expect(page.locator('.epms-doc .epms-section')).toHaveCount(8);
  await expect(page.locator('.epms-doc .epms-guidance').first()).toContainText('Guidance');
  await expect(page.locator('.epms-doc .epms-lock')).toHaveCount(7);
  await expect(page.locator('.epms-doc .epms-lock').first()).toHaveAttribute('title', 'Required by the Policy template');
  // Selecting everything and deleting would remove the mandatory sections: blocked, with a message.
  await page.locator('.epms-doc p[data-number="1.1"]').click();
  await page.keyboard.press('Control+a');
  await page.keyboard.press('Backspace');
  await expect(page.getByText('This section is required by the Policy template and can’t be removed.')).toBeVisible();
  await expect(page.locator('.epms-doc .epms-section')).toHaveCount(8);
  const view = await (await request.get(`/api/v1/aut/editor/${code}`, as('u03'))).json() as { document: { id: string } };
  await request.delete(`/api/v1/lib/documents/${view.document.id}`, as('u03'));
});

test('wizard (AR): the whole flow works in Arabic and lands in the editor', async ({ page, request }) => {
  await prime(page, { user: 'u03', lang: 'ar' });
  await page.goto('/documents/new');
  await ready(page);
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl');
  await page.locator('[data-type="GDL"]').click();
  await page.getByTestId('wizard-next').click();
  await page.getByTestId('master-ar').click();
  await page.getByTestId('wizard-next').click();
  await expect(page.getByTestId('title-ar')).toBeFocused(); // Arabic master: the Arabic title is the required one
  await page.getByTestId('title-ar').fill(`دليل اختبار ${uniq()}`);
  await page.getByTestId('category').selectOption({ index: 1 });
  await page.getByTestId('department').selectOption('IT');
  await page.getByRole('radio', { name: 'داخلي' }).click();
  await page.getByTestId('wizard-next').click();
  await page.getByTestId('wizard-next').click();
  await expect(page).toHaveURL(/\/documents\/GDL-IT-\d{4}\/edit$/, { timeout: 20_000 });
  await expect(page.getByTestId('editor-content')).toBeVisible({ timeout: 20_000 });
  const code = page.url().split('/').at(-2)!;
  const view = await (await request.get(`/api/v1/aut/editor/${code}`, as('u03'))).json() as { document: { id: string; masterLanguage: string } };
  expect(view.document.masterLanguage).toBe('ar');
  await request.delete(`/api/v1/lib/documents/${view.document.id}`, as('u03'));
});

test('an employee is refused the wizard and the API', async ({ page }) => {
  await prime(page, { user: 'u01' });
  await page.goto('/documents/new');
  await expect(page.getByText('Not available for your role')).toBeVisible();
  const r = await page.request.post('/api/v1/aut/drafts', { ...as('u01'), data: { typeCode: 'POL', start: 'template', meta: {} } });
  expect(r.status()).toBe(403);
});

test('co-editing: two authors see each other and their edits merge; a comment with a mention reaches the other', async ({ browser, request }) => {
  const d = await createDraft(request, 'u03', `E2E co-edit ${uniq()}`, ['u19']);
  const noura = await newContext(browser, 'u03');
  const saad = await newContext(browser, 'u19');
  try {
    await openEditor(noura.page, d.code);
    await openEditor(saad.page, d.code);
    await expect(noura.page.getByTestId('presence').locator('.avatar')).toHaveCount(1, { timeout: 15_000 });
    await expect(noura.page.getByTestId('presence').locator('.avatar').first()).toHaveAttribute('title', 'Saad Al-Qarni');
    await expect(saad.page.getByTestId('presence').locator('.avatar').first()).toHaveAttribute('title', 'Noura Al-Harbi');

    await caretInClause(noura.page, 1);
    await noura.page.keyboard.type('Noura wrote the purpose.');
    await caretInClause(saad.page, 2);
    await saad.page.keyboard.type('Saad wrote the scope.');
    for (const p of [noura.page, saad.page]) {
      await expect(p.locator('.epms-doc p[data-number="1.1"]')).toContainText('Noura wrote the purpose.');
      await expect(p.locator('.epms-doc p[data-number="2.1"]')).toContainText('Saad wrote the scope.');
    }
    await saad.page.keyboard.press('Control+s');
    await expect.poll(() => serverClause(request, 'u03', d.code, '2.1'), { timeout: 15_000 }).toBe('Saad wrote the scope.');
    expect(await serverClause(request, 'u03', d.code, '1.1')).toBe('Noura wrote the purpose.');

    // Saad comments on Noura's clause and mentions her.
    await caretInClause(saad.page, 1);
    await saad.page.keyboard.press('Shift+Home');
    await saad.page.keyboard.press('Control+Alt+m');
    await expect(saad.page.getByTestId('comment-input')).toBeFocused();
    await saad.page.keyboard.type('Looks good @Nou');
    await saad.page.getByTestId('mention-option').filter({ hasText: 'Noura Al-Harbi' }).click();
    await saad.page.keyboard.press('Control+Enter');
    const card = saad.page.locator('[data-thread-card]').first();
    await expect(card).toContainText('§1.1');
    await expect(card).toContainText('@Noura Al-Harbi');
    await expect(saad.page.locator('.epms-doc span.epms-comment')).toHaveCount(1);
    await expect(noura.page.locator('[data-thread-card]').first()).toContainText('@Noura Al-Harbi', { timeout: 15_000 });
    await expect(noura.page.locator('.epms-doc span.epms-comment')).toHaveCount(1);
  } finally {
    await noura.ctx.close();
    await saad.ctx.close();
    await removeDraft(request, 'u03', d);
  }
});

test('crash recovery: closing the browser right after typing loses nothing', async ({ browser, request }) => {
  const d = await createDraft(request, 'u03', `E2E crash ${uniq()}`);
  try {
    const first = await newContext(browser, 'u03');
    await openEditor(first.page, d.code);
    await caretInClause(first.page, 1);
    await first.page.keyboard.type('Typed just before the crash.');
    await first.page.waitForTimeout(500);
    await first.ctx.close(); // no save, no goodbye

    const second = await newContext(browser, 'u03');
    await openEditor(second.page, d.code);
    await expect(second.page.locator('.epms-doc p[data-number="1.1"]')).toContainText('Typed just before the crash.');
    await second.ctx.close();
    await expect.poll(() => serverClause(request, 'u03', d.code, '1.1'), { timeout: 15_000 }).toBe('Typed just before the crash.');
  } finally { await removeDraft(request, 'u03', d); }
});

test('offline: a banner shows, typing continues, and the changes sync on reconnect', async ({ browser, request }) => {
  const d = await createDraft(request, 'u03', `E2E offline ${uniq()}`);
  const { ctx, page } = await newContext(browser, 'u03');
  try {
    await openEditor(page, d.code);
    await ctx.setOffline(true);
    await expect(page.getByTestId('offline-banner')).toBeVisible();
    await expect(page.getByTestId('save-status')).toHaveAttribute('data-state', 'offline');
    await caretInClause(page, 1);
    await page.keyboard.type('Written while offline.');
    await ctx.setOffline(false);
    await expect(page.getByTestId('offline-banner')).toBeHidden({ timeout: 20_000 });
    await page.keyboard.press('Control+s');
    await expect.poll(() => serverClause(request, 'u03', d.code, '1.1'), { timeout: 20_000 }).toBe('Written while offline.');
  } finally {
    await ctx.close();
    await removeDraft(request, 'u03', d);
  }
});

test('export: a branded PDF of the draft downloads', async ({ page, request }) => {
  const d = await createDraft(request, 'u03', `E2E export ${uniq()}`);
  try {
    await prime(page, { user: 'u03' });
    await openEditor(page, d.code);
    await page.getByTestId('export').click();
    const pdf = page.waitForResponse((r) => r.request().method() === 'GET' && /application\/pdf/.test(r.headers()['content-type'] ?? ''), { timeout: 60_000 });
    const download = page.waitForEvent('download', { timeout: 60_000 }).catch(() => null);
    await page.getByRole('menuitem', { name: 'PDF · English' }).click();
    const got = await Promise.race([pdf.then((r) => r.status()), download.then((x) => (x ? 200 : 0))]);
    expect(got).toBe(200);
  } finally { await removeDraft(request, 'u03', d); }
});

test('image: an uploaded picture is inserted only once it has an English and an Arabic description', async ({ page, request }) => {
  const d = await createDraft(request, 'u03', `E2E image ${uniq()}`);
  try {
    await prime(page, { user: 'u03' });
    await openEditor(page, d.code);
    await caretInClause(page, 1);
    // 1×1 PNG
    const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64');
    await page.getByTestId('image-file').setInputFiles({ name: 'network-diagram.png', mimeType: 'image/png', buffer: png });
    await expect(page.getByTestId('image-alt-en')).toHaveValue('network diagram', { timeout: 30_000 });
    await expect(page.getByTestId('image-alt-save')).toBeDisabled();
    await page.getByTestId('image-alt-ar').fill('مخطط الشبكة');
    await page.getByTestId('image-alt-save').click();
    const img = page.locator('.epms-doc img:not(.ProseMirror-separator)');
    await expect(img).toHaveAttribute('alt', 'network diagram');
    await expect.poll(async () => {
      const v = await (await request.get(`/api/v1/aut/editor/${d.code}`, as('u03'))).json() as { variant: { content: unknown } };
      return JSON.stringify(v.variant.content);
    }, { timeout: 40_000 }).toContain('"altAr":"مخطط الشبكة"');
  } finally { await removeDraft(request, 'u03', d); }
});

test('AI suggestion: Accept removes the mark, attributes it to me and the submit check clears', async ({ page, request }) => {
  const d = await createDraft(request, 'u03', `E2E AI ${uniq()}`);
  try {
    // Flag the first clause of section 1 as an AI suggestion through the guarded save (If-Match).
    const got = await request.get(`/api/v1/aut/editor/${d.code}`, as('u03'));
    const view = await got.json() as { variant: { content: { content: { type: string; content: { type: string; attrs?: Record<string, unknown> }[] }[] } } };
    const section = view.variant.content.content.find((n) => n.type === 'section')!;
    const clause = section.content.find((n) => n.type === 'clause')!;
    clause.attrs = { ...clause.attrs, stableKey: 'aiE2Eclse1', aiSuggested: true, aiInteractionId: 'e2e' };
    (clause as { content?: unknown }).content = [{ type: 'text', text: 'Staff must not paste confidential data into public AI tools.' }];
    const saved = await request.put(`/api/v1/aut/versions/${d.versionId}/variants/en`, { ...as('u03'), headers: { 'X-Dev-User': 'u03', 'If-Match': got.headers()['etag']! }, data: { content: view.variant.content } });
    expect(saved.status(), await saved.text()).toBe(200);

    await prime(page, { user: 'u03' });
    await openEditor(page, d.code);
    const bar = page.locator('[data-ai-for="aiE2Eclse1"]');
    await expect(bar).toBeVisible();
    await bar.getByRole('button', { name: 'Accept' }).click();
    await expect(page.getByText('Suggestion accepted and attributed to you')).toBeVisible();
    await expect(bar).toHaveCount(0);
    await expect.poll(async () => {
      const v = await (await request.get(`/api/v1/aut/editor/${d.code}`, as('u03'))).json() as { submitChecks: { key: string; ok: boolean }[]; variant: { content: unknown } };
      return { ai: JSON.stringify(v.variant.content).includes('"aiSuggested":true'), checks: v.submitChecks.every((c) => c.ok || c.key !== 'ai_resolved') };
    }, { timeout: 40_000 }).toEqual({ ai: false, checks: true });
  } finally { await removeDraft(request, 'u03', d); }
});

test('read-only: someone who may read drafts but not edit them sees the banner and no toolbar', async ({ page, request }) => {
  const d = await createDraft(request, 'u05', `E2E read-only ${uniq()}`);
  try {
    await prime(page, { user: 'u07' });
    await page.goto(`/documents/${d.code}/edit`);
    await ready(page);
    await expect(page.getByTestId('readonly-banner')).toHaveText('You can read this draft but not edit it.', { timeout: 20_000 });
    await expect(page.getByTestId('editor-content')).toHaveAttribute('contenteditable', 'false');
    await expect(page.getByRole('button', { name: /^Bold/ })).toHaveCount(0);
  } finally { await removeDraft(request, 'u05', d); }
});

test('New version on a published document opens a draft of the next version (GDL-IS-0003)', async ({ page }) => {
  await prime(page, { user: 'u05' });
  await page.goto('/documents/GDL-IS-0003');
  await ready(page);
  // The first run creates the draft; later runs open it.
  const action = page.getByTestId('open-editor').or(page.getByTestId('new-version'));
  await action.first().click();
  await expect(page).toHaveURL(/\/documents\/GDL-IS-0003\/edit$/);
  await expect(page.getByTestId('version-chip')).toContainText('draft', { timeout: 20_000 });
  await expect(page.getByTestId('editor-content')).toHaveAttribute('contenteditable', 'true');
});

test('a document under review opens read-only for its author (POL-IT-0012 v4.0)', async ({ page }) => {
  await prime(page, { user: 'u03' });
  await page.goto('/documents/POL-IT-0012/edit');
  await ready(page);
  await expect(page.getByTestId('version-chip')).toContainText('v4.0', { timeout: 20_000 });
  await expect(page.getByTestId('editor-content')).toHaveAttribute('contenteditable', 'false');
});
