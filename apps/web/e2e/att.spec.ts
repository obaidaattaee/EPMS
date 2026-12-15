import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, writeTemplateSections, type Lang, type Theme } from './helpers';

// M10 attestation and campaigns. Personas: u01 Sara Al-Qahtani (FIN employee with seeded requests), u02 Khalid Al-Otaibi (FIN manager, the
// "My team" persona), u05 Reem (policy admin: campaigns), u03 Noura (author). The acknowledge test approves and publishes its own document to
// FIN so the seeded requests stay as the demo expects; the decline test uses Sara's seeded POL-PR-0002.

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;
const APPROVERS = ['u20', 'u04', 'u06', 'u14', 'u30'];

async function userId(request: APIRequestContext, user: string): Promise<string> {
  return ((await (await request.get('/api/v1/me', as(user))).json()) as { userId: string }).userId;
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

async function open(page: Page, path: string) {
  await page.goto(path);
  await ready(page);
}

async function json<T>(r: Awaited<ReturnType<APIRequestContext['get']>>): Promise<T> {
  expect(r.ok(), `${r.status()} ${await r.text()}`).toBe(true);
  return (await r.json()) as T;
}

/**
 * A new POL document by Noura, approved through its workflow and published to Sara alone with "read to the end" only. The audience is one
 * person on purpose: specs share the demo tenant, and hundreds of e-mails here would dilute the 7-day bounce rate that ntf.spec checks.
 */
async function publishedToSara(request: APIRequestContext, title: string) {
  const catalog = await json<{ categories: { id: string; key: string }[] }>(await request.get('/api/v1/lib/catalog', as('u03')));
  const created = await json<{ code: string; documentId: string; versionId: string }>(await request.post('/api/v1/aut/drafts', {
    ...as('u03'),
    data: {
      typeCode: 'POL', start: 'template',
      meta: {
        titleEn: title, titleAr: 'سياسة اختبار الإقرار', categoryId: catalog.categories.find((c) => c.key === 'sec')!.id, departmentCode: 'IT',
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
  // Requests are created by the Pub.VersionPublished handler (a background job): wait until Sara has hers.
  await expect.poll(async () => (await request.get(`/api/v1/att/documents/${created.documentId}/my`, as('u01'))).status(), { timeout: 30_000 }).toBe(200);
  return created;
}

test.describe('acknowledge panel', () => {
  test('read to the end unlocks I acknowledge; the record is kept and shows in history', async ({ page, request }) => {
    const doc = await publishedToSara(request, `Attestation Panel Policy ${uniq()}`);
    await prime(page, { user: 'u01' });
    await open(page, `/documents/${doc.code}`);
    const panel = page.getByTestId('ack-panel');
    await expect(panel).toBeVisible();
    await expect(panel.getByTestId('rp-scroll')).toBeVisible();
    await expect(panel.getByTestId('rp-time')).toHaveCount(0); // only the conditions of the publication are shown
    // Scroll to the end of the clause list.
    await page.getByTestId('doc-content').evaluate((el) => el.scrollIntoView({ block: 'end' }));
    await page.mouse.wheel(0, 4000);
    await expect(panel.getByTestId('rp-scroll')).toHaveAttribute('data-met', 'true', { timeout: 15_000 });
    await expect(panel.getByTestId('ack-open')).toBeEnabled();
    await panel.getByTestId('ack-open').click();

    const modal = page.getByTestId('ack-modal');
    await expect(modal.getByTestId('ack-statement')).toContainText('(version 1.0)');
    await expect(page.getByTestId('ack-submit')).toBeDisabled();
    await page.getByTestId('ack-agree').check();
    await page.getByTestId('ack-submit').click();
    await expect(page.getByTestId('ack-done')).toBeVisible();

    await open(page, '/acknowledgments?section=history');
    await expect(page.getByTestId('my-history').locator(`[data-code="${doc.code}"]`)).toBeVisible();
  });

  test('decline needs a reason and notifies the owner', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/documents/POL-PR-0002');
    const panel = page.getByTestId('ack-panel');
    await expect(panel).toBeVisible();
    await expect(panel.getByTestId('ack-open')).toBeDisabled();
    await expect(panel.getByTestId('rp-hint')).toBeVisible();
    await panel.getByTestId('decline-open').click();
    await page.getByTestId('decline-reason').fill('Too short');
    await page.getByTestId('decline-submit').click();
    await expect(page.getByText(/at least 10 characters/)).toBeVisible();
    await page.getByTestId('decline-reason').fill('Clause 3.4 conflicts with tools my team needs');
    await page.getByTestId('decline-submit').click();
    await expect(page.getByText('Declined — the owner has been notified')).toBeVisible();
    await expect(page.getByTestId('ack-panel')).toHaveCount(0);
  });
});

test.describe('my acknowledgments', () => {
  test('ring, tiles, pending and history tabs, single evidence and my evidence PDF', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/acknowledgments');
    await expect(page.getByTestId('my-summary')).toBeVisible();
    await expect(page.getByTestId('my-pct')).toHaveText(/^\d+%$/);
    const pending = page.getByTestId('my-pending');
    await expect(pending.locator('[data-code="POL-IT-0012"]')).toHaveAttribute('data-status', 'overdue');
    await expect(pending.locator('[data-code="POL-HR-0003"] [data-testid="att-status"]')).toHaveAttribute('data-status', 'in_progress');
    await page.getByTestId('my-search').fill('Acceptable');
    await expect(pending.getByTestId('my-row')).toHaveCount(1);
    await page.getByTestId('my-search').fill('');
    await page.getByRole('tab', { name: /History/ }).click();
    await expect(page).toHaveURL(/section=history/);
    await expect(page.getByTestId('my-history').locator('[data-code="POL-FN-0005"]')).toBeVisible();
    const one = page.waitForEvent('download');
    await page.getByTestId('my-history').locator('[data-code="POL-FN-0005"]').getByTestId('one-evidence').click();
    expect((await one).suggestedFilename()).toBe('acknowledgment-POL-FN-0005.pdf');
    const all = page.waitForEvent('download');
    await page.getByTestId('my-evidence').click();
    expect((await all).suggestedFilename()).toBe('my-acknowledgments.pdf');
  });

  test('works on a phone without horizontal scroll', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 });
    await prime(page, { user: 'u01' });
    await open(page, '/acknowledgments');
    await expect(page.getByTestId('my-pending')).toBeVisible();
    await noHorizontalScroll(page);
  });
});

test.describe('campaigns', () => {
  test('cards and table; the detail shows the funnel, insight, departments and escalation', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/campaigns');
    await expect(page.getByTestId('cp-kpis')).toBeVisible();
    await expect(page.getByTestId('cp-card')).toHaveCount(3);
    await page.getByTestId('cp-card').filter({ hasText: 'Annual Code of Conduct 2026' }).click();
    await expect(page.getByTestId('cd-name')).toHaveText('Annual Code of Conduct 2026');
    await expect(page.getByTestId('funnel-step')).toHaveCount(4);
    await expect(page.getByTestId('funnel-insight')).toBeVisible();
    await expect(page.getByTestId('cd-dept').first()).toBeVisible();
    await expect(page.getByTestId('cd-person').first()).toBeVisible();
    await page.getByTestId('cd-escalate').click();
    await page.getByTestId('cd-escalate-confirm').click();
    await expect(page.getByText('Escalated to line managers')).toBeVisible();
  });

  test('new campaign validates, asks to confirm a big audience, and launches', async ({ page }) => {
    await prime(page, { user: 'u05' });
    await open(page, '/campaigns');
    await page.getByTestId('new-campaign').click();
    await page.getByTestId('cp-launch').click();
    await expect(page.getByText('Enter a name of at least 3 characters.')).toBeVisible();
    await expect(page.getByText('Choose at least one document.')).toBeVisible();
    await page.getByTestId('cp-name-en').fill(`Ethics refresher ${uniq()}`);
    await page.getByTestId('cp-doc-add').click();
    await page.getByTestId('cp-doc-list').getByText('POL-FN-0005').click(); // in no open campaign
    await page.keyboard.press('Escape');
    await expect(page.getByTestId('cp-doc-chip')).toHaveCount(1);
    await expect(page.getByTestId('cp-count')).toContainText(/2,4\d\d/);
    await page.getByTestId('cp-due').fill(new Date(Date.now() + 20 * 86_400_000).toISOString().slice(0, 10));
    await page.getByTestId('cp-launch').click();
    await expect(page.getByText('Confirm the number of people to continue.').first()).toBeVisible();
    await expect(page.getByTestId('cp-confirm')).toBeVisible();
    // Launch to a small group instead (specs share the tenant: no 2,480 e-mails): no confirmation needed under 500.
    await setRule(page, 0, 'include', 'group', 'Finance approvers');
    await expect(page.getByTestId('cp-count')).toContainText(/^\D*3\D*$/);
    await expect(page.getByTestId('cp-confirm')).toHaveCount(0);
    await page.getByTestId('cp-launch').click();
    await expect(page.getByText('Campaign launched')).toBeVisible({ timeout: 30_000 });
    await expect(page.getByTestId('cd-hero')).toBeVisible();
  });

  test('people without the permission do not see campaigns', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/campaigns');
    await expect(page.locator('[data-state="forbidden"]')).toBeVisible();
  });
});

test.describe('my team', () => {
  test('the manager sees the reporting line and reminds selected people', async ({ page }) => {
    await prime(page, { user: 'u02' });
    await open(page, '/team');
    await expect(page.getByTestId('team-ring')).toBeVisible();
    await expect(page.getByTestId('team-row').first()).toBeVisible();
    await page.getByTestId('team-search').fill('Sara Al-Qahtani');
    await expect(page.getByTestId('team-row')).toHaveCount(1);
    await page.getByTestId('team-row').first().getByRole('checkbox').check();
    await page.getByTestId('team-remind').click();
    await expect(page.getByText(/1 person will get a reminder/)).toBeVisible();
    await page.getByTestId('team-note').fill('Please finish before the audit.');
    await page.getByTestId('team-send').click();
    await expect(page.getByText('Reminder sent to 1 person')).toBeVisible();
  });

  test('an employee has no team view', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/team');
    await expect(page.locator('[data-state="forbidden"]')).toBeVisible();
  });
});

test.describe('accessibility', () => {
  for (const [lang, theme] of combos) {
    test(`attestation screens are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u01', lang, theme });
      await open(page, '/documents/POL-LG-0004');
      await expect(page.getByTestId('ack-panel')).toBeVisible();
      await axeClean(page);
      await open(page, '/acknowledgments');
      await expect(page.getByTestId('my-pending')).toBeVisible();
      await axeClean(page);
    });

    test(`campaign and team screens are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u05', lang, theme });
      await open(page, '/campaigns');
      await expect(page.getByTestId('cp-card').first()).toBeVisible();
      await axeClean(page);
      await page.getByTestId('cp-card').first().click();
      await expect(page.getByTestId('cd-funnel')).toBeVisible();
      await axeClean(page);
      await page.evaluate(() => localStorage.setItem('epms.devUser', 'u02'));
      await open(page, '/team');
      await expect(page.getByTestId('team-row').first()).toBeVisible();
      await axeClean(page);
    });
  }
});
