import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, writeTemplateSections, type Lang, type Theme } from './helpers';

// M09 publishing and distribution. Personas: u05 Reem (policy admin: publish and retire), u03 Noura (author), x07 Omar Tanaka (external
// contractor in IT contractors, Partner Portal). Approvers for new OPS drafts: u20 Nawaf, u04 Faisal, u06 Omar, u14 Yousef, u30 Ibrahim.
// Tests that publish or retire create and approve their own documents, so the seeded publications stay as the demo expects.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;
const APPROVERS = ['u20', 'u04', 'u06', 'u14', 'u30'];

async function open(page: Page, path: string) {
  await page.goto(path);
  await ready(page);
}

async function json<T>(r: Awaited<ReturnType<APIRequestContext['get']>>): Promise<T> {
  expect(r.ok(), `${r.status()} ${await r.text()}`).toBe(true);
  return (await r.json()) as T;
}

/** A new OPS policy by Noura, submitted and approved by every step of its workflow: an Approved version ready to publish. */
async function approvedDocument(request: APIRequestContext, title: string) {
  const catalog = await json<{ categories: { id: string; key: string }[] }>(await request.get('/api/v1/lib/catalog', as('u03')));
  const created = await json<{ code: string; documentId: string; versionId: string }>(await request.post('/api/v1/aut/drafts', {
    ...as('u03'),
    data: {
      typeCode: 'POL', start: 'template',
      meta: {
        titleEn: title, titleAr: 'سياسة اختبار النشر', categoryId: catalog.categories.find((c) => c.key === 'sec')!.id, departmentCode: 'OPS',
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
  for (let round = 0; round < 8; round++) {
    let decided = false;
    for (const user of APPROVERS) {
      const mine = await json<{ items: { taskId: string; instanceId: string; mine: boolean }[] }>(await request.get('/api/v1/wf/tasks/mine', as(user)));
      const task = mine.items.find((t) => t.instanceId === instanceId && t.mine);
      if (!task) continue;
      const r = await json<{ instanceStatus: string }>(await request.post(`/api/v1/wf/tasks/${task.taskId}/decision`, { ...as(user), data: { decision: 'approve' } }));
      decided = true;
      if (r.instanceStatus === 'approved') return created;
    }
    if (!decided) break;
  }
  throw new Error(`could not approve ${created.code}`);
}

/** Publishes through the API (Legal only: a small audience, no mass confirmation). */
async function publishToLegal(request: APIRequestContext, versionId: string) {
  return json<{ publicationId: string }>(await request.post('/api/v1/pub/publications', {
    ...as('u05'),
    data: {
      versionId, when: 'now', silent: false,
      audience: { rules: [{ mode: 'include', attr: 'org_unit', values: ['LEG'], includeDescendants: true }], dynamic: true },
      attestation: { required: true },
    },
  }));
}

async function setRule(page: Page, index: number, mode: 'include' | 'exclude', attr: string, value: string) {
  const row = page.getByTestId('rule-row').nth(index);
  await row.getByTestId('rule-mode').selectOption(mode);
  await row.getByTestId('rule-attr').selectOption(attr);
  await row.getByTestId('rule-add').click();
  const picker = page.getByTestId('rule-picker');
  const search = picker.getByRole('textbox');
  if (await search.count()) await search.fill(value);
  await picker.getByText(value, { exact: true }).click();
  await page.keyboard.press('Escape');
}

test.describe('publish wizard', () => {
  test('timing, the live audience count (everyone − interns + IT contractors), attestation, review with the mass box, publish', async ({ page, request }) => {
    const doc = await approvedDocument(request, `Publishing Wizard Policy ${uniq()}`);
    await prime(page, { user: 'u05' });
    await open(page, `/documents/${doc.code}`);
    await page.getByTestId('publish-btn').click();
    await expect(page.getByTestId('publish-wizard')).toBeVisible();

    // 1 · Timing: a major version cannot be silent.
    await expect(page.getByTestId('step-timing')).toBeVisible();
    await expect(page.getByTestId('pub-silent')).toBeDisabled();
    await page.getByTestId('pub-next').click();

    // 2 · Audience.
    await expect(page.getByTestId('step-audience')).toBeVisible();
    const first = page.getByTestId('rule-row').first();
    if ((await first.getByTestId('rule-attr').inputValue()) !== 'all') await first.getByTestId('rule-attr').selectOption('all');
    while ((await page.getByTestId('rule-row').count()) > 1) await page.getByTestId('rule-row').nth(1).getByTestId('rule-remove').click();
    await page.getByTestId('add-rule').click();
    await setRule(page, 1, 'exclude', 'employment_type', 'Intern');
    await page.getByTestId('add-rule').click();
    await setRule(page, 2, 'include', 'group', 'IT contractors');
    await expect(page.getByTestId('rule-delta').nth(1)).toHaveText('−46');
    await expect(page.getByTestId('rule-delta').nth(2)).toHaveText('+38');
    await expect(page.getByTestId('audience-total')).toHaveText(/^2,4\d\d$/);
    await expect(page.getByTestId('audience-donut')).toBeVisible();
    await page.getByTestId('pub-next').click();

    // 3 · Attestation.
    await expect(page.getByTestId('step-attestation')).toBeVisible();
    await expect(page.getByTestId('pub-required')).toBeChecked();
    await page.getByTestId('pub-due').fill('21');
    await page.getByTestId('pub-next').click();

    // 4 · Review: over 500 people, so the count must be confirmed first.
    await expect(page.getByTestId('step-review')).toBeVisible();
    await expect(page.getByTestId('mass-box')).toBeVisible();
    await expect(page.getByTestId('pub-submit')).toBeDisabled();
    await page.getByTestId('mass-confirm').check();
    await page.getByTestId('pub-submit').click();
    await expect(page.getByTestId('publish-done')).toBeVisible({ timeout: 30_000 });
    await expect(page.getByTestId('track-attestation')).toBeVisible();
  });

  test('a document with nothing approved shows the nothing-to-publish state', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/documents/POL-IT-0012/publish');
    await expect(page.locator('[data-state="empty"]')).toBeVisible();
  });

  test('people without the publish permission do not see Publish or Retire', async ({ page }) => {
    await prime(page, { user: 'u03' });
    await open(page, '/documents/POL-IT-0012');
    await expect(page.getByTestId('doc-header')).toBeVisible();
    await expect(page.getByTestId('publish-btn')).toHaveCount(0);
    await expect(page.getByTestId('retire-btn')).toHaveCount(0);
  });
});

test.describe('retire', () => {
  test('retire shows the pending chip with undo; undo keeps the document published', async ({ page, request }) => {
    const doc = await approvedDocument(request, `Publishing Retire Policy ${uniq()}`);
    await publishToLegal(request, doc.versionId);
    await prime(page, { user: 'u05' });
    await open(page, `/documents/${doc.code}`);
    await page.getByTestId('retire-btn').click();
    const modal = page.getByTestId('retire-modal');
    await expect(modal).toBeVisible();
    await expect(page.getByTestId('retire-affected')).toContainText(/\d/);
    await expect(page.getByTestId('retire-confirm')).toBeDisabled();
    await page.getByTestId('retire-reason').fill('Replaced by the new operations policy.');
    await page.getByTestId('retire-confirm').click();
    await expect(page.getByTestId('retire-pending')).toBeVisible();
    await page.getByTestId('retire-undo').click();
    await expect(page.getByTestId('retire-pending')).toHaveCount(0);
    await expect(page.getByTestId('retire-btn')).toBeVisible();
    const status = await json<{ current: unknown; retirement: unknown }>(await request.get(`/api/v1/pub/documents/${doc.documentId}/status`, as('u05')));
    expect(status.current).not.toBeNull();
    expect(status.retirement).toBeNull();
  });
});

test.describe('partner portal', () => {
  test('the external contractor sees the portal name and only the assigned documents', async ({ page, request }) => {
    await prime(page, { user: 'x07' });
    await open(page, '/library');
    await expect(page.locator('[data-testid="tenant-name"][data-portal]')).toBeVisible();
    await expect(page.getByTestId('partner-library')).toBeVisible();
    await expect(page.getByTestId('partner-doc')).toHaveCount(2);
    await expect(page.getByTestId('partner-doc').first()).toContainText('POL-IS-0001');
    await open(page, '/documents/POL-IT-0012');
    await expect(page.locator('[data-state="notFound"]')).toBeVisible();
    expect((await request.get('/api/v1/lib/documents/POL-IT-0012', as('x07'))).status()).toBe(404);
  });
});

test.describe('accessibility and layout', () => {
  for (const [lang, theme] of combos) {
    test(`wizard and partner portal are axe-clean in ${lang} ${theme}`, async ({ page }) => {
      await prime(page, { user: 'u05', lang, theme });
      // The seeded STD-PR-0002 has its v1.4 scheduled: the wizard opens on it with the schedule note.
      await open(page, '/documents/STD-PR-0002');
      await expect(page.getByTestId('pub-scheduled')).toBeVisible();
      await axeClean(page);
      // A second tab for the external contractor (each tab is primed once).
      const partner = await page.context().newPage();
      await prime(partner, { user: 'x07', lang, theme });
      await open(partner, '/library');
      await expect(partner.getByTestId('partner-library')).toBeVisible();
      await axeClean(partner);
      await noHorizontalScroll(partner);
    });
  }

  test('the wizard works on a phone', async ({ page, request }) => {
    const doc = await approvedDocument(request, `Publishing Phone Policy ${uniq()}`);
    await page.setViewportSize({ width: 375, height: 812 });
    await prime(page, { user: 'u05' });
    await open(page, `/documents/${doc.code}/publish`);
    await expect(page.getByTestId('publish-wizard')).toBeVisible();
    await page.getByTestId('pub-next').click();
    await expect(page.getByTestId('audience-total')).toBeVisible();
    await noHorizontalScroll(page);
    await axeClean(page);
  });
});
