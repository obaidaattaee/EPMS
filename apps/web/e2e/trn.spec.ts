import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, writeTemplateSections, type Lang, type Theme } from './helpers';

// M11 training and quizzes. Personas: u03 Noura (author/owner of POL-IT-0012), u01 Sara (FIN employee), u05 Reem (policy admin).
// The runner test approves and publishes its own document with a required quiz to Sara alone, so the seeded data stays as the demo expects.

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

async function draft(request: APIRequestContext, title: string) {
  const catalog = await json<{ categories: { id: string; key: string }[] }>(await request.get('/api/v1/lib/catalog', as('u03')));
  const created = await json<{ code: string; documentId: string; versionId: string }>(await request.post('/api/v1/aut/drafts', {
    ...as('u03'),
    data: {
      typeCode: 'POL', start: 'template',
      meta: {
        titleEn: title, titleAr: 'سياسة اختبار المعرفة', categoryId: catalog.categories.find((c) => c.key === 'sec')!.id, departmentCode: 'IT',
        classification: 'internal', masterLanguage: 'en', custom: { risk_rating: 'medium', regulatory_reference: 'NCA ECC 2-1' },
      },
    },
  }));
  await writeTemplateSections(request, created.versionId);
  return created;
}

const Q = (en: string, ar: string, options: [string, string, boolean][]) => ({
  id: null, type: 'single', textEn: en, textAr: ar, clauseKey: null, inBank: true,
  options: options.map(([oe, oa, c]) => ({ id: null, textEn: oe, textAr: oa, isCorrect: c })),
});

/** Noura's new policy with a two-question quiz (pass 100%, two attempts), approved and published to Sara with the quiz required. */
async function publishedWithQuiz(request: APIRequestContext) {
  const doc = await draft(request, `Knowledge Check Policy ${uniq()}`);
  await json(await request.put(`/api/v1/trn/versions/${doc.versionId}/quiz`, {
    ...as('u03'),
    data: {
      settings: { passMark: 100, attemptsAllowed: 2, randomize: false, drawFromBank: false, drawCount: null },
      questions: [
        Q('Within how long must a lost device be reported?', 'خلال كم يجب الإبلاغ عن فقدان جهاز؟', [['2 hours', 'ساعتان', true], ['2 days', 'يومان', false], ['A week', 'أسبوع', false]]),
        Q('May passwords be shared with a manager?', 'هل يجوز مشاركة كلمة المرور مع المدير؟', [['No', 'لا', true], ['Yes', 'نعم', false]]),
      ],
    },
  }));
  const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
  const { instanceId } = await json<{ instanceId: string }>(await request.post('/api/v1/wf/submissions', {
    ...as('u03'),
    data: { versionId: doc.versionId, changeSummaryEn: 'First issue of the policy.', changeSummaryAr: 'الإصدار الأول من السياسة.', changeClass: 'major', effectiveDate },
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
  expect(approved, `could not approve ${doc.code}`).toBe(true);
  await json(await request.post('/api/v1/pub/publications', {
    ...as('u05'),
    data: {
      versionId: doc.versionId, when: 'now', silent: false,
      audience: { rules: [{ mode: 'include', attr: 'user', values: [await userId(request, 'u01')] }], dynamic: true },
      attestation: { required: true, dueDays: 14, readProof: { scrollToEnd: false, minReadingSeconds: null, openAttachments: false }, quizRequired: true },
    },
  }));
  await expect.poll(async () => (await request.get(`/api/v1/att/documents/${doc.documentId}/my`, as('u01'))).status(), { timeout: 30_000 }).toBe(200);
  return doc;
}

async function answer(page: Page, picks: string[]) {
  const modal = page.getByTestId('quiz-modal');
  for (const text of picks) await modal.getByTestId('quiz-option').filter({ hasText: new RegExp(`^${text}$`) }).click();
}

test.describe('quiz builder', () => {
  test('a new draft starts empty, validates per question and becomes ready on save', async ({ page, request }) => {
    const doc = await draft(request, `Quiz Builder Policy ${uniq()}`);
    await prime(page, { user: 'u03' });
    await open(page, `/documents/${doc.code}/quiz`);
    await expect(page.getByTestId('quiz-builder')).toHaveAttribute('data-editable', 'true');
    await expect(page.getByTestId('quiz-status')).toHaveText('Not ready');
    await page.getByTestId('quiz-add-single').click();
    await page.getByTestId('quiz-save').click();
    await expect(page.getByTestId('quiz-errors').locator('[data-code="text_required"]')).toBeVisible();
    // Arabic is required (the template has an Arabic title, so the document is bilingual) — the Arabic fields open on error.
    const card = page.getByTestId('quiz-card').first();
    await card.getByTestId('quiz-text').fill('What is the minimum password length?');
    const opts = card.getByTestId('quiz-opt-text');
    await opts.nth(0).fill('12 characters'); await opts.nth(1).fill('6 characters'); await opts.nth(2).fill('No minimum');
    await page.getByTestId('quiz-save').click();
    const missing = await page.getByTestId('quiz-errors').locator('[data-code="missing_translation:ar"]').count();
    if (missing) {
      await card.getByTestId('quiz-text-ar').fill('ما الحد الأدنى لطول كلمة المرور؟');
      const ar = card.getByTestId('quiz-opt-text-ar');
      await ar.nth(0).fill('12 حرفًا'); await ar.nth(1).fill('6 أحرف'); await ar.nth(2).fill('لا حد أدنى');
      await page.getByTestId('quiz-save').click();
    }
    await expect(page.getByTestId('quiz-status')).toHaveText('Ready');
    await expect(page.getByTestId('quiz-errors')).toHaveCount(0);
    // Pass mark slider announces its value; settings persist.
    await page.getByTestId('quiz-pass').fill('90');
    await expect(page.getByTestId('quiz-pass')).toHaveAttribute('aria-valuetext', '90 percent');
    await page.getByTestId('quiz-attempts').selectOption('3');
    // Save is also disabled while the request is in flight, so wait for the save itself before reloading.
    const saved = page.waitForResponse((r) => r.request().method() === 'PUT' && r.url().includes('/quiz') && r.ok());
    await page.getByTestId('quiz-save').click();
    await saved;
    await expect(page.getByTestId('quiz-save')).toBeDisabled();
    await page.reload(); await ready(page);
    await expect(page.getByTestId('quiz-pass')).toHaveValue('90');
    await expect(page.getByTestId('quiz-attempts')).toHaveValue('3');
    // Preview runs the quiz without counting it.
    await page.getByTestId('quiz-preview').click();
    await answer(page, ['12 characters']);
    await page.getByTestId('quiz-submit').click();
    await expect(page.getByTestId('quiz-result')).toHaveAttribute('data-passed', 'true');
    await expect(page.getByText('Preview only: nothing was recorded.')).toBeVisible();
  });

  test('AI drafts wait for review on the next version; the published quiz is locked', async ({ page, request }) => {
    await prime(page, { user: 'u03' });
    await open(page, '/documents/POL-IT-0012/quiz');
    await expect(page.getByTestId('quiz-pending-ai')).toBeVisible();
    await expect(page.locator('[data-testid="quiz-card"][data-pending="true"]')).toHaveCount(2);
    await expect(page.getByTestId('quiz-accept')).toHaveCount(2);
    await expect(page.getByTestId('quiz-status')).toHaveText('Not ready');

    const lib = await json<{ document: { id: string } }>(await request.get('/api/v1/lib/documents/POL-IT-0012', as('u03')));
    const versions = await json<{ items: { version: { id: string; status: string } }[] }>(await request.get(`/api/v1/ver/documents/${lib.document.id}/versions`, as('u03')));
    const published = versions.items.map((i) => i.version).find((v) => v.status === 'published')!;
    await open(page, `/documents/POL-IT-0012/quiz?version=${published.id}`);
    await expect(page.getByTestId('quiz-locked')).toBeVisible();
    await expect(page.getByTestId('quiz-save')).toHaveCount(0);
    await expect(page.getByTestId('quiz-text').first()).toBeDisabled();
    await page.getByTestId('quiz-open-draft').click();
    await expect(page.getByTestId('quiz-pending-ai')).toBeVisible();
  });

  test('an employee cannot open the builder', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await page.goto('/documents/POL-IT-0012/quiz');
    await expect(page.getByText(/permission|not allowed|forbidden/i).first()).toBeVisible();
  });
});

test.describe('knowledge check', () => {
  test('fail with an attempt left, pass, acknowledge; the owner sees the statistics', async ({ page, request }) => {
    const doc = await publishedWithQuiz(request);
    await prime(page, { user: 'u01' });
    await open(page, `/documents/${doc.code}`);
    const panel = page.getByTestId('ack-panel');
    await expect(panel.getByTestId('rp-quiz')).toBeVisible();
    await panel.getByTestId('take-quiz').click();
    const modal = page.getByTestId('quiz-modal');
    await expect(modal).toHaveAttribute('data-view', 'questions');
    await expect(page.getByTestId('quiz-submit')).toBeDisabled();
    await answer(page, ['2 days', 'No']);
    await page.getByTestId('quiz-submit').click();
    await expect(page.getByTestId('quiz-result')).toHaveAttribute('data-passed', 'false');
    await expect(page.getByTestId('quiz-result')).toHaveAttribute('data-final', 'false');
    await expect(page.getByTestId('quiz-review-list')).toHaveCount(0); // answers are not revealed after a failure
    await page.getByTestId('quiz-retry').click();
    await expect(modal).toHaveAttribute('data-view', 'questions');
    await answer(page, ['2 hours', 'No']);
    await page.getByTestId('quiz-submit').click();
    await expect(page.getByTestId('quiz-result')).toHaveAttribute('data-passed', 'true');
    await expect(page.getByTestId('quiz-review-list')).toBeVisible();
    await page.getByTestId('quiz-continue').click();
    await expect(page.getByTestId('ack-modal')).toBeVisible();
    await page.getByTestId('ack-agree').check();
    await page.getByTestId('ack-submit').click();
    await expect(page.getByTestId('ack-done')).toBeVisible();

    // Owner: statistics on the published (locked) version.
    await page.evaluate(() => localStorage.setItem('epms.devUser', 'u03'));
    await open(page, `/documents/${doc.code}/quiz?version=${doc.versionId}`);
    await expect(page.getByTestId('quiz-locked')).toBeVisible();
    await page.getByTestId('quiz-stats-open').click();
    await expect(page.getByTestId('stat-attempts')).toContainText('2');
    await expect(page.getByTestId('stat-pass')).toContainText('100%'); // per person: Sara passed on her second attempt
    await expect(page.getByTestId('stat-avg')).toContainText('75%');
    await expect(page.locator('[data-testid="stat-q"][data-most-missed="true"]')).toContainText('lost device');
    await expect(page.getByTestId('stat-no-failures')).toBeVisible();
  });
});

test.describe('summary and FAQ', () => {
  test('the tab shows the summary, AI key points with their caption, FAQ and training', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/documents/POL-IT-0012');
    await page.getByRole('tab', { name: 'Summary & FAQ' }).click();
    const tab = page.getByTestId('learning-tab');
    await expect(tab.getByTestId('learning-summary')).not.toBeEmpty();
    await expect(tab.getByTestId('learning-ai-caption')).toBeVisible();
    await expect(tab.getByTestId('learning-faq')).toHaveCount(2);
    await tab.getByTestId('learning-faq').first().locator('summary').click();
    await expect(tab.getByTestId('learning-faq').first()).toHaveAttribute('open', '');
  });

  test('Arabic readers get the Arabic content', async ({ page }) => {
    await prime(page, { user: 'u01', lang: 'ar' });
    await open(page, '/documents/POL-IT-0012');
    await page.getByRole('tab', { name: 'الملخص والأسئلة الشائعة' }).click();
    await expect(page.getByTestId('learning-tab')).toHaveAttribute('data-lang', 'ar');
    await expect(page.getByTestId('learning-summary')).toContainText(/[؀-ۿ]/);
  });

  test('the builder works on a phone without horizontal scroll', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 });
    await prime(page, { user: 'u03' });
    await open(page, '/documents/POL-IT-0012/quiz');
    await expect(page.getByTestId('quiz-card').first()).toBeVisible();
    await noHorizontalScroll(page);
  });
});

test.describe('accessibility', () => {
  for (const [lang, theme] of combos) {
    test(`quiz builder, preview and summary are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u03', lang, theme });
      await open(page, '/documents/POL-IT-0012/quiz');
      await expect(page.getByTestId('quiz-card').first()).toBeVisible();
      await axeClean(page);
      await page.getByTestId('quiz-preview').click();
      await expect(page.getByTestId('quiz-modal')).toHaveAttribute('data-view', 'questions');
      await axeClean(page);
      await page.keyboard.press('Escape');
      await open(page, '/documents/POL-IT-0012');
      await page.getByRole('tab', { name: lang === 'ar' ? 'الملخص والأسئلة الشائعة' : 'Summary & FAQ' }).click();
      await expect(page.getByTestId('learning-tab')).toBeVisible();
      await axeClean(page);
    });
  }
});
