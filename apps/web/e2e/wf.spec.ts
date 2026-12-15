import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, writeTemplateSections, type Lang, type Theme } from './helpers';

// M08 workflow and approval. Personas: u03 Noura (author), u04 Faisal (legal approver, seeded WT-2291 / WT-2288), u20 Nawaf (OPS head,
// first approver for new OPS drafts), u06 Omar (compliance, read-only viewer), u05 Reem (policy admin: designer), u14 Yousef (delegations).
// Tests that change data create their own drafts and workflows, so the seeded approvals stay as the demo expects.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;

async function open(page: Page, path: string) {
  await page.goto(path);
  await ready(page);
}

async function json<T>(r: Awaited<ReturnType<APIRequestContext['get']>>): Promise<T> {
  expect(r.ok(), `${r.status()} ${await r.text()}`).toBe(true);
  return (await r.json()) as T;
}

/** A new OPS policy draft by Noura with the required metadata (its first approver is the OPS head, Nawaf). */
async function draft(request: APIRequestContext, title: string) {
  const catalog = await json<{ categories: { id: string; key: string }[] }>(await request.get('/api/v1/lib/catalog', as('u03')));
  const categoryId = catalog.categories.find((c) => c.key === 'sec')!.id;
  const created = await json<{ code: string; documentId: string; versionId: string }>(await request.post('/api/v1/aut/drafts', {
    ...as('u03'),
    data: {
      typeCode: 'POL', start: 'template',
      meta: {
        titleEn: title, titleAr: 'سياسة اختبار المسار', categoryId, departmentCode: 'OPS', classification: 'internal', masterLanguage: 'en',
        custom: { risk_rating: 'medium', regulatory_reference: 'NCA ECC 2-1' },
      },
    },
  }));
  await writeTemplateSections(request, created.versionId);
  return created;
}

async function submit(request: APIRequestContext, versionId: string) {
  const effectiveDate = new Date(Date.now() + 30 * 86_400_000).toISOString().slice(0, 10);
  return json<{ instanceId: string }>(await request.post('/api/v1/wf/submissions', {
    ...as('u03'),
    data: { versionId, changeSummaryEn: 'First issue of the policy.', changeSummaryAr: 'الإصدار الأول من السياسة.', changeClass: 'major', effectiveDate },
  }));
}

/** The open task code of a user on an instance. */
async function taskCode(request: APIRequestContext, user: string, instanceId: string) {
  const mine = await json<{ items: { code: string; instanceId: string; mine: boolean }[] }>(await request.get('/api/v1/wf/tasks/mine', as(user)));
  return mine.items.find((t) => t.instanceId === instanceId && t.mine)!.code;
}

test.describe('approvals inbox', () => {
  test('shows my tasks most urgent first with the sidebar badge, and search filters', async ({ page }) => {
    await prime(page, { user: 'u04' });
    await open(page, '/approvals');
    await expect(page.getByTestId('wf-kpis')).toBeVisible();
    const rows = page.getByTestId('wf-row');
    await expect(rows.filter({ hasText: 'Acceptable Use Policy' })).toBeVisible();
    await expect(rows.first()).toContainText(/overdue/);
    await expect(page.locator('[data-nav="approvals"] [data-testid="nav-badge"]')).toHaveText(/^\d+$/);

    await page.getByTestId('wf-search').fill('POL-IT-0012');
    await expect(rows).toHaveCount(1);
    await page.getByTestId('wf-search').fill('zzz-nothing');
    await expect(rows).toHaveCount(0);
    await page.getByTestId('wf-search').fill('');
    await rows.filter({ hasText: 'Acceptable Use Policy' }).click();
    await expect(page).toHaveURL(/\/approvals\/WT-2291$/);
    await expect(page.getByTestId('task-header')).toContainText('Legal review');
  });

  test('a compliance viewer opens the task read-only; an employee gets not found', async ({ page }) => {
    await prime(page, { user: 'u06' });
    await open(page, '/approvals/WT-2291');
    await expect(page.getByTestId('recorded-decisions')).toBeVisible();
    await expect(page.getByTestId('dec-submit')).toHaveCount(0);

    const other = await page.context().browser()!.newContext();
    const p2 = await other.newPage();
    await prime(p2, { user: 'u01' });
    await p2.goto('/approvals/WT-2291');
    await expect(p2.getByRole('main')).toContainText(/Not available|not found|could not find/i);
    await other.close();
  });
});

test.describe('task decision', () => {
  test('summary, redline and comments; reject and return need a comment; approve records the decision and moves on', async ({ page, request }) => {
    const d = await draft(request, `E2E Approval Path ${uniq()}`);
    const { instanceId } = await submit(request, d.versionId);
    const code = await taskCode(request, 'u20', instanceId);

    await prime(page, { user: 'u20' });
    await open(page, `/approvals/${code}`);
    await expect(page.getByTestId('task-header')).toContainText(d.code);
    await expect(page.getByTestId('sla-box')).toBeVisible();

    await page.getByRole('tab', { name: /Comments/ }).click();
    await page.getByPlaceholder(/Add a comment/).fill('Clause 2 reads well.');
    await page.getByRole('button', { name: 'Post' }).click();
    await expect(page.getByText('Clause 2 reads well.')).toBeVisible();

    await page.getByRole('radio', { name: /Reject/ }).click();
    await page.getByTestId('dec-submit').click();
    await expect(page.getByText('A comment is required to reject or return.')).toBeVisible();

    await page.getByRole('radio', { name: /Approve/ }).click();
    await page.getByTestId('dec-submit').click();
    await expect(page.getByText('Decision recorded')).toBeVisible();
    await expect(page).toHaveURL(/\/approvals$/);

    // The author follows progress: the first step is done with Nawaf's decision.
    const author = await json<{ steps: { status: string; units: { tasks: { decision: string | null }[] }[] }[] }>(
      await request.get(`/api/v1/wf/tasks/${code}`, as('u03')));
    expect(author.steps[0]!.status).toBe('completed');
    expect(author.steps[0]!.units[0]!.tasks[0]!.decision).toBe('approve');
  });
});

test.describe('submit for approval', () => {
  test('the editor dialog lists blockers as you fill it, shows the route and submits; the editor then links to the task', async ({ page, request }) => {
    const d = await draft(request, `E2E Submit Dialog ${uniq()}`);
    await prime(page, { user: 'u03' });
    await open(page, `/documents/${d.code}/edit`);
    await page.getByTestId('submit-approval').click();
    const dialog = page.getByTestId('submit-dialog');
    await expect(dialog).toBeVisible();
    await expect(page.getByTestId('sub-blockers')).toContainText('Set the planned effective date.');
    await expect(page.getByTestId('route-preview')).toContainText('Policy — major change');
    await expect(page.getByTestId('submit-confirm')).toBeDisabled();

    await page.getByTestId('sub-class').selectOption('major');
    await page.getByTestId('sub-effective').fill(new Date(Date.now() + 40 * 86_400_000).toISOString().slice(0, 10));
    await page.getByTestId('sub-summary-en').fill('First issue of the operations policy.');
    await page.getByTestId('sub-fast').click();
    await page.getByTestId('sub-justification').fill('Too short');
    await expect(page.getByTestId('submit-confirm')).toBeDisabled();
    await page.getByTestId('sub-fast').click();
    await expect(page.getByTestId('sub-blockers')).toHaveCount(0);
    await page.getByTestId('submit-confirm').click();
    await expect(page.getByText(/Submitted to Policy — major change/)).toBeVisible();
    await expect(page).toHaveURL(new RegExp(`/documents/${d.code}$`));

    await open(page, `/documents/${d.code}/edit`);
    await expect(page.getByTestId('open-approval')).toBeVisible();
  });
});

test.describe('workflow designer', () => {
  test('add a parallel block, an invalid quorum blocks publish and outlines the node, then simulate', async ({ page, request }) => {
    const created = await json<{ id: string }>(await request.post('/api/v1/wf/templates', { ...as('u05'), data: { nameEn: `E2E Workflow ${uniq()}`, nameAr: 'مسار اختبار' } }));
    await prime(page, { user: 'u05' });
    await open(page, `/workflows/${created.id}`);
    await expect(page.getByTestId('wf-designer')).toBeVisible();
    await expect(page.getByTestId('draft-chip')).toBeVisible();

    const nodes = await page.getByTestId('wf-node').count();
    await page.getByTestId('wf-add').last().click();
    await page.getByTestId('wf-add-step').click();
    await page.getByTestId('wf-add').last().click();
    await page.getByTestId('wf-add-parallel').click();
    await expect(page.getByTestId('wf-node')).toHaveCount(nodes + 4); // step + parallel pill + 2 branches
    await page.getByTestId('rule').selectOption('quorum');
    await page.getByTestId('quorum-n').fill('3');

    await page.getByTestId('wf-publish').click();
    await page.getByTestId('wf-publish-confirm').click();
    await expect(page.getByTestId('wf-errors')).toContainText('Quorum is larger than the number of branches.');

    await page.getByTestId('quorum-n').fill('2');
    await page.getByTestId('wf-simulate-tab').click();
    await expect(page.getByTestId('sim-run')).toBeDisabled();
    await page.getByTestId('sim-doc').fill('POL-IT-0012');
    await page.getByTestId('sim-run').click();
    await expect(page.getByTestId('sim-result')).toContainText('POL-IT-0012');
  });
});

test.describe('delegations', () => {
  test('add on the profile, an overlapping one is refused, remove', async ({ page }) => {
    const start = new Date(Date.now() + (200 + Math.floor(Math.random() * 300)) * 86_400_000).toISOString().slice(0, 10);
    await prime(page, { user: 'u14' });
    await open(page, '/profile');
    const card = page.getByTestId('delegations');
    await expect(card).toBeVisible();
    const before = await card.getByTestId('dl-row').count();

    for (const attempt of [1, 2]) {
      await card.getByTestId('dl-add').click();
      const dialog = page.getByRole('dialog');
      await dialog.getByRole('combobox').click();
      await page.getByRole('combobox').last().fill('Turki');
      await page.getByRole('option', { name: /Turki/ }).first().click();
      await dialog.getByTestId('dl-from').fill(start);
      await dialog.getByTestId('dl-until').fill(start);
      await dialog.getByTestId('dl-save').click();
      if (attempt === 1) await expect(page.getByText('Delegation saved')).toBeVisible();
      else {
        await expect(dialog.getByTestId('dl-error')).toContainText('You already have a delegation for some of these days.');
        await dialog.getByRole('button', { name: 'Cancel' }).last().click();
      }
    }
    await expect(card.getByTestId('dl-row')).toHaveCount(before + 1);
    await card.getByTestId('dl-row').filter({ hasText: 'Turki' }).last().getByTestId('dl-remove').click();
    await page.getByTestId('dl-remove-confirm').click();
    await expect(card.getByTestId('dl-row')).toHaveCount(before);
  });
});

test.describe('accessibility', () => {
  for (const [lang, theme] of combos) {
    test(`approval screens are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u04', lang, theme });
      await open(page, '/approvals');
      await expect(page.getByTestId('wf-row').first()).toBeVisible();
      await axeClean(page);
      await open(page, '/approvals/WT-2291');
      await expect(page.getByTestId('task-header')).toBeVisible();
      await axeClean(page);
    });

    test(`workflow screens are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u05', lang, theme });
      await open(page, '/workflows');
      await expect(page.getByTestId('wf-template').first()).toBeVisible();
      await axeClean(page);
      await page.locator('tr[data-key="policy-major"]').click();
      await expect(page.getByTestId('wf-canvas')).toBeVisible();
      await axeClean(page);
    });
  }
});

test('phone: the inbox and the task page fit the screen', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await prime(page, { user: 'u04' });
  await open(page, '/approvals');
  await expect(page.getByTestId('wf-row').first()).toBeVisible();
  await noHorizontalScroll(page);
  await open(page, '/approvals/WT-2291');
  await expect(page.getByTestId('task-header')).toBeVisible();
  await noHorizontalScroll(page);
});
