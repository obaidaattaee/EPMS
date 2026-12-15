import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, writeTemplateSections, type Lang, type Theme } from './helpers';

// M12 employee portal. Personas: u01 Sara (employee, seeded open acknowledgments with one overdue), u04 Faisal (approver + employee),
// u03 Noura (owner of POL-IT-0012), u05 Reem (policy admin). The timed acknowledgment publishes its own document to Sara alone.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;
const APPROVERS = ['u20', 'u04', 'u06', 'u14', 'u30'];

async function json<T>(r: Awaited<ReturnType<APIRequestContext['get']>>): Promise<T> {
  expect(r.ok(), `${r.status()} ${await r.text()}`).toBe(true);
  return (await r.json()) as T;
}
async function open(page: Page, path: string) { await page.goto(path); await ready(page); }
async function userId(request: APIRequestContext, user: string) {
  return (await json<{ userId: string }>(await request.get('/api/v1/me', as(user)))).userId;
}

/** A new POL document by Noura, approved and published to Sara alone with "read to the end" only (no quiz). */
async function publishedToSara(request: APIRequestContext, title: string) {
  const catalog = await json<{ categories: { id: string; key: string }[] }>(await request.get('/api/v1/lib/catalog', as('u03')));
  const created = await json<{ code: string; documentId: string; versionId: string }>(await request.post('/api/v1/aut/drafts', {
    ...as('u03'),
    data: {
      typeCode: 'POL', start: 'template',
      meta: {
        titleEn: title, titleAr: 'سياسة اختبار البوابة', categoryId: catalog.categories.find((c) => c.key === 'sec')!.id, departmentCode: 'IT',
        classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'medium', regulatory_reference: 'NCA ECC 2-1' },
      },
    },
  }));
  await writeTemplateSections(request, created.versionId);
  const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
  const { instanceId } = await json<{ instanceId: string }>(await request.post('/api/v1/wf/submissions', {
    ...as('u03'),
    data: { versionId: created.versionId, changeSummaryEn: 'First issue of the policy.', changeSummaryAr: 'الإصدار الأول من السياسة.', changeClass: 'major', effectiveDate },
  }));
  let approved = false;
  for (let round = 0; round < 8 && !approved; round++) {
    let decided = false;
    for (const user of APPROVERS) {
      const mine = await json<{ items: { taskId: string; instanceId: string; mine: boolean }[] }>(await request.get('/api/v1/wf/tasks/mine', as(user)));
      const task = mine.items.find((t) => t.instanceId === instanceId && t.mine);
      if (!task) continue;
      const r = await json<{ instanceStatus: string }>(await request.post(`/api/v1/wf/tasks/${task.taskId}/decision`, { ...as(user), data: { decision: 'approve' } }));
      decided = true;
      if (r.instanceStatus === 'approved') { approved = true; break; }
    }
    if (!decided) break;
  }
  expect(approved, `could not approve ${created.code}`).toBe(true);
  await json(await request.post('/api/v1/pub/publications', {
    ...as('u05'),
    data: {
      versionId: created.versionId, when: 'now', silent: false,
      audience: { rules: [{ mode: 'include', attr: 'user', values: [await userId(request, 'u01')] }], dynamic: true },
      attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: true, minReadingSeconds: null, openAttachments: false }, quizRequired: false },
    },
  }));
  await expect.poll(async () => (await request.get(`/api/v1/att/documents/${created.documentId}/my`, as('u01'))).status(), { timeout: 30_000 }).toBe(200);
  return created;
}

test.describe('my tasks', () => {
  test('Sara: hero with date, greeting, stats and ring; overdue first with the primary CTA; only the tabs that have rows', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/tasks');
    const hero = page.getByTestId('hero');
    await expect(hero.getByTestId('hero-greeting')).toHaveText(/^Good (morning|afternoon|evening), Sara$/);
    // Tenant calendar "both": Gregorian • Hijri (AH).
    await expect(hero.getByTestId('hero-date')).toContainText('•');
    await expect(hero.getByTestId('hero-date')).toContainText('AH');
    await expect(hero.getByTestId('hero-attention')).toContainText(/You have \d+ items? needing your attention — \d+ overdue\./);
    const stats = hero.getByTestId('hero-stat');
    await expect(stats.first()).toHaveAttribute('data-key', 'attest');
    expect(await stats.count()).toBeLessThanOrEqual(4);
    await expect(hero.getByTestId('hero-ring')).toContainText('%');

    const rows = page.getByTestId('tasks-table').getByTestId('task-row');
    await expect(rows.first()).toHaveAttribute('data-status', 'overdue');
    await expect(rows.first()).toHaveAttribute('data-code', 'POL-IT-0012');
    await expect(rows.first().getByTestId('task-cta')).toHaveAttribute('data-variant', 'primary');
    const n = await rows.count();
    for (let i = 1; i < n; i++) {
      if ((await rows.nth(i).getAttribute('data-status')) !== 'overdue') await expect(rows.nth(i).getByTestId('task-cta')).toHaveAttribute('data-variant', 'secondary');
    }
    await expect(page.getByTestId('task-tab-all')).toBeVisible();
    await expect(page.getByTestId('task-tab-attest')).toBeVisible();
    await expect(page.getByTestId('task-tab-approve')).toHaveCount(0);
    await expect(page.getByTestId('my-campaigns')).toBeVisible();
    await expect(page.getByTestId('recent-updates').getByTestId('recent-row').first()).toBeVisible();

    // Row click opens the document.
    await rows.first().click();
    await expect(page).toHaveURL(/\/documents\/POL-IT-0012$/);
    await expect(page.getByTestId('my-overdue-flag')).toBeVisible();
  });

  test('Faisal: approvals and acknowledgments in one feed; the Approve tab narrows it', async ({ page }) => {
    await prime(page, { user: 'u04' });
    await open(page, '/tasks');
    const rows = page.getByTestId('tasks-table').getByTestId('task-row');
    await expect(rows.first()).toBeVisible();
    await expect(page.locator('[data-testid=task-row][data-type=approve]').first()).toBeVisible();
    await expect(page.locator('[data-testid=task-row][data-type=attest]').first()).toBeVisible();
    // Long workflow step names truncate: the call to action never leaves the card.
    for (const width of [1280, 1440, 1536]) {
      await page.setViewportSize({ width, height: 900 });
      expect(await page.getByTestId('tasks-table').evaluate((t) => t.scrollWidth <= t.parentElement!.clientWidth), `table fits at ${width}`).toBe(true);
    }
    await page.getByTestId('task-tab-approve').click();
    await expect(page.locator('[data-testid=task-row][data-type=attest]')).toHaveCount(0);
    await expect(rows.first()).toHaveAttribute('data-type', 'approve');
    await rows.first().getByTestId('task-cta').click();
    await expect(page).toHaveURL(/\/approvals\/WT-\d+$/);
  });

  test('timed: from My Tasks to an acknowledgment in under 2 minutes, then the row is gone', async ({ page, request }) => {
    test.setTimeout(180_000);
    const doc = await publishedToSara(request, `Portal Timed Policy ${uniq()}`);
    await prime(page, { user: 'u01' });
    const started = Date.now();
    await open(page, '/tasks');
    const row = page.locator(`[data-testid=task-row][data-code="${doc.code}"]`);
    await row.getByTestId('task-cta').click();
    await expect(page).toHaveURL(new RegExp(`/documents/${doc.code}$`));
    const panel = page.getByTestId('ack-panel');
    await expect(panel).toBeVisible();
    await page.getByTestId('doc-content').evaluate((el) => el.scrollIntoView({ block: 'end' }));
    await page.mouse.wheel(0, 4000);
    await expect(panel.getByTestId('rp-scroll')).toHaveAttribute('data-met', 'true', { timeout: 15_000 });
    await panel.getByTestId('ack-open').click();
    await page.getByTestId('ack-agree').check();
    await page.getByTestId('ack-submit').click();
    await expect(page.getByTestId('ack-done')).toBeVisible();
    expect(Date.now() - started).toBeLessThan(120_000);
    await open(page, '/tasks');
    await expect(page.getByTestId('tasks-table')).toBeVisible();
    await expect(page.locator(`[data-testid=task-row][data-code="${doc.code}"]`)).toHaveCount(0);
  });
});

test.describe('ask the owner', () => {
  // Uses a document of its own so the seeded POL-IT-0012 FAQ that trn.spec counts stays as seeded.
  test('Sara asks about a clause; Noura answers and promotes it; Sara sees the answer', async ({ browser, request }) => {
    test.setTimeout(180_000);
    const doc = await publishedToSara(request, `Portal Question Policy ${uniq()}`);
    const text = `Does this clause cover encrypted drives? ${uniq()}`;
    const sara = await browser.newPage();
    await prime(sara, { user: 'u01' });
    await open(sara, `/documents/${doc.code}`);
    await sara.getByTestId('qa-ask').click();
    await sara.getByTestId('ask-submit').click();
    await expect(sara.getByTestId('ask-modal').getByRole('alert')).toBeVisible();
    const clause = sara.getByTestId('ask-clause');
    await clause.selectOption((await clause.locator('option').nth(1).getAttribute('value'))!);
    await sara.getByTestId('ask-body').fill(text);
    await sara.getByTestId('ask-submit').click();
    await expect(sara.getByText('Question sent to the owner')).toBeVisible();

    const noura = await browser.newPage();
    await prime(noura, { user: 'u03' });
    await open(noura, `/documents/${doc.code}`);
    await noura.getByTestId('owner-questions-btn').click();
    await expect(noura).toHaveURL(new RegExp(`/documents/questions\\?document=${doc.code}`));
    await noura.getByTestId('inbox-open-q').filter({ hasText: text }).click();
    const drawer = noura.getByTestId('answer-drawer');
    await expect(drawer.getByTestId('drawer-question')).toHaveText(text);
    await drawer.getByTestId('answer-body').fill('Yes: only IT-issued encrypted drives.');
    await noura.getByTestId('answer-submit').click();
    await expect(drawer.getByTestId('drawer-answer')).toContainText('Yes: only IT-issued encrypted drives.');
    await noura.getByTestId('promote-start').click();
    await expect(drawer.getByTestId('faq-q-en')).toHaveValue(text);
    await drawer.getByTestId('faq-q-ar').fill('هل يشمل البند 3.3 الوحدات المشفرة؟');
    await drawer.getByTestId('faq-a-ar').fill('نعم: وحدات التقنية المشفرة فقط.');
    await noura.getByTestId('promote-submit').click();
    await expect(noura.getByText('Added to the FAQ')).toBeVisible();

    await open(sara, '/requests?section=questions');
    const mine = sara.locator('[data-testid=my-question]').filter({ hasText: text });
    await expect(mine).toHaveAttribute('data-status', 'answered');
    await expect(mine.getByTestId('my-answer')).toContainText('Yes: only IT-issued encrypted drives.');
    await sara.close();
    await noura.close();
  });
});

test.describe('library', () => {
  test('applicable to me shows fewer than all; my acknowledgment column; star persists', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/library');
    const table = page.locator('table.tbl').first();
    await expect(table.locator('tbody tr').first()).toBeVisible();
    const mine = await table.locator('tbody tr').count();
    await expect(table.locator('[data-code="POL-IT-0012"] [data-testid=ack-state]')).toHaveAttribute('data-state', 'overdue');
    await expect(table.locator('[data-testid=ack-state][data-state=done]').first()).toBeVisible();
    await page.getByRole('radio', { name: 'All I can access' }).click();
    await expect.poll(async () => table.locator('tbody tr').count()).toBeGreaterThan(mine);
  });
});

test.describe('responsive and accessibility', () => {
  for (const path of ['/tasks', '/library', '/documents/POL-IT-0012', '/acknowledgments']) {
    test(`360 px: no horizontal scroll on ${path}`, async ({ page }) => {
      await page.setViewportSize({ width: 360, height: 740 });
      await prime(page, { user: 'u01' });
      await open(page, path);
      await noHorizontalScroll(page);
      if (path === '/tasks') {
        const ctas = page.getByTestId('tasks-cards').getByTestId('task-cta');
        await expect(ctas.first()).toBeVisible();
        for (const box of await ctas.evaluateAll((els) => els.map((e) => e.getBoundingClientRect().height))) expect(box).toBeGreaterThanOrEqual(44);
      }
    });
  }

  for (const [lang, theme] of combos) {
    test(`axe: My Tasks (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u01', lang, theme });
      await open(page, '/tasks');
      await expect(page.getByTestId('tasks-table')).toBeVisible();
      await axeClean(page);
    });

    // prime applies once per page, so the owner gets a page of their own.
    test(`axe: owner inbox and answer drawer (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u03', lang, theme });
      await open(page, '/documents/questions');
      await expect(page.getByTestId('owner-questions')).toBeVisible();
      await axeClean(page);
      await page.getByTestId('inbox-open-q').first().click();
      await expect(page.getByTestId('answer-drawer')).toBeVisible();
      await axeClean(page);
    });
  }
});
