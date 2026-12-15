import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M19 tenant side. Persona u09 Abdullah (tenant admin: config.org, operator_access.approve); u01 Sara (employee).
// Operator calls go to the tenantless /api/v1/operator/* with the dev operator identity (DevAuth stacks only).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const op = { headers: { 'X-Dev-Operator': 'faris' } };

async function open(page: Page, path: string) { await page.goto(path); await ready(page); }

async function nourId(request: APIRequestContext) {
  const r = await request.get('/api/v1/operator/tenants?q=nour', op);
  expect(r.ok(), await r.text()).toBe(true);
  return ((await r.json()) as { items: { id: string; slug: string }[] }).items.find((x) => x.slug === 'nour')!.id;
}

test.describe('subscription', () => {
  test('shows the plan, the fixed region and four quota cards that match the API', async ({ page, request }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/subscription');
    await expect(page.getByTestId('ten-plan')).toBeVisible();
    await expect(page.getByTestId('ten-region')).toContainText('fixed');
    await expect(page.getByTestId('ten-quota')).toHaveCount(4);
    const api = await (await request.get('/api/v1/tenant/subscription', { headers: { 'X-Dev-User': 'u09' } })).json() as { quotas: { kind: string; pct: number }[] };
    for (const q of api.quotas) {
      const level = q.pct >= 100 ? 'blocked' : q.pct >= 80 ? 'warn' : 'ok';
      await expect(page.locator(`[data-testid="ten-quota"][data-kind="${q.kind}"]`)).toHaveAttribute('data-level', level);
    }
  });

  test('80% and 100%: the banner warns, then blocks inviting while reading and acknowledging keep working', async ({ page, request }) => {
    const id = await nourId(request);
    const plans = await (await request.get('/api/v1/operator/plans', op)).json() as { id: string; code: string; userLimit: number | null; isActive: boolean }[];
    const detail = await (await request.get(`/api/v1/operator/tenants/${id}`, op)).json() as { tenant: { planId: string }; kpis: { activeUsers: number } };
    const original = detail.tenant.planId;
    const base = plans.find((p) => p.id === original)!;
    const users = detail.kpis.activeUsers;
    // A plan version whose user limit puts Nour at ~85 %, then one at 100 %.
    const version = async (limit: number) => (await (await request.put(`/api/v1/operator/plans/${base.id}`, { ...op, data: { ...base, userLimit: limit } })).json() as { id: string }).id;
    try {
      const at85 = await version(Math.ceil(users / 0.85));
      await request.patch(`/api/v1/operator/tenants/${id}/plan`, { ...op, data: { planId: at85 } });
      await prime(page, { user: 'u09' });
      await open(page, '/subscription');
      await expect(page.getByTestId('quota-banner')).toHaveAttribute('data-level', '80');
      await expect(page.locator('[data-testid="ten-quota"][data-kind="users"]')).toHaveAttribute('data-level', 'warn');
      await page.getByTestId('quota-banner-dismiss').click();
      await expect(page.getByTestId('quota-banner')).toHaveCount(0);

      const at100 = await version(users);
      await request.patch(`/api/v1/operator/tenants/${id}/plan`, { ...op, data: { planId: at100 } });
      await page.reload();
      await ready(page);
      await expect(page.getByTestId('quota-banner')).toHaveAttribute('data-level', '100');
      await open(page, '/users');
      await expect(page.getByTestId('invite-user')).toBeDisabled();
      const invite = await request.post('/api/v1/iam/users/invitations', { headers: { 'X-Dev-User': 'u09' }, data: { email: `quota-${Date.now()}@nour.example`, nameEn: 'Quota Test' } });
      expect(invite.status()).toBe(402);
      // Reads stay open (TEN-05).
      expect((await request.get('/api/v1/lib/documents?limit=5', { headers: { 'X-Dev-User': 'u01' } })).status()).toBe(200);
    } finally {
      await request.patch(`/api/v1/operator/tenants/${id}/plan`, { ...op, data: { planId: original } });
    }
  });

  test('a user without config.org gets the forbidden state', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/subscription');
    await expect(page.locator('[data-state="forbidden"]')).toBeVisible();
  });
});

test.describe('onboarding', () => {
  test('lists six steps with the progress ring; a skip needs a reason', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/onboarding');
    await expect(page.getByTestId('ten-onb-step')).toHaveCount(6);
    await expect(page.getByTestId('ten-onboarding')).toContainText('Welcome to EPMS');
    const pending = page.locator('[data-testid="ten-onb-step"][data-status="pending"]').first();
    if (await pending.count()) {
      await pending.click();
      await page.getByTestId('ten-onb-skip').click();
      await expect(page.getByTestId('ten-onb-skip-confirm')).toBeDisabled();
      await page.getByTestId('ten-onb-skip-reason').fill('Handled by the vendor during go-live');
      await page.getByTestId('ten-onb-skip-confirm').click();
      await expect(page.getByTestId('ten-onb-status')).toContainText('Skipped');
    }
  });

  test('SSO is done automatically because Nour has an identity provider linked', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/onboarding');
    await expect(page.locator('[data-testid="ten-onb-step"][data-step="sso"]')).toHaveAttribute('data-status', 'done');
  });

  test('Arabic: the step nav sits on the right and العربية carries the RTL tag', async ({ page }) => {
    await prime(page, { user: 'u09', lang: 'ar' });
    await open(page, '/onboarding');
    await page.locator('[data-testid="ten-onb-step"][data-step="languages"]').click();
    await expect(page.getByTestId('ten-onb-rtl')).toBeVisible();
    const nav = await page.getByRole('navigation', { name: 'خطوات الإعداد' }).boundingBox();
    const body = await page.getByTestId('ten-onb-body').boundingBox();
    expect(nav!.x).toBeGreaterThan(body!.x);
  });
});

test.describe('operator access (TEN-09)', () => {
  test('a pending request is approved, shows as active, then is revoked', async ({ page, request }) => {
    const id = await nourId(request);
    const created = await request.post('/api/v1/operator/access-requests', { ...op, data: { tenantId: id, reason: `E2E support ticket #${Date.now() % 100000}`, windowHours: 2 } });
    expect(created.ok(), await created.text()).toBe(true);
    const req = await created.json() as { id: string; reason: string };
    await prime(page, { user: 'u09' });
    await open(page, '/security?section=op');
    const row = page.getByTestId('ten-op-row').filter({ hasText: req.reason });
    await expect(row).toHaveAttribute('data-status', 'pending');
    await row.getByTestId('ten-op-approve').click();
    await expect(row).toHaveAttribute('data-active', 'true');
    await expect(row.getByTestId('ten-op-until')).toBeVisible();
    // The operator can now open a read-only session.
    expect((await request.post(`/api/v1/operator/access-requests/${req.id}/session`, op)).ok()).toBe(true);
    await row.getByTestId('ten-op-revoke').click();
    await expect(row).toHaveAttribute('data-status', 'revoked');
    expect((await request.post(`/api/v1/operator/access-requests/${req.id}/session`, op)).status()).toBe(403);
  });

  test('an employee cannot see the section', async ({ page }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/security?section=op');
    await expect(page.getByTestId('ten-op-section')).toHaveCount(0);
  });
});

test.describe('domains', () => {
  test('shows the subdomain, then the DNS records for a custom domain, and removes it', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/domains');
    await expect(page.getByTestId('ten-dom-host')).toContainText('nour.');
    if (await page.getByTestId('ten-dom-remove').count()) {
      await page.getByTestId('ten-dom-remove').click();
      await page.getByTestId('ten-dom-remove-confirm').click();
    }
    await page.getByTestId('ten-dom-input').fill('not a domain');
    await page.getByTestId('ten-dom-add').click();
    await expect(page.getByText('Enter a valid domain name')).toBeVisible();
    await page.getByTestId('ten-dom-input').fill('policies.nour.example');
    await page.getByTestId('ten-dom-add').click();
    await expect(page.getByTestId('ten-dom-status')).toHaveAttribute('data-status', 'pending_dns');
    await expect(page.getByTestId('ten-dom-records')).toContainText('CNAME');
    await expect(page.getByTestId('ten-dom-records')).toContainText('TXT');
    await page.getByTestId('ten-dom-remove').click();
    await page.getByTestId('ten-dom-remove-confirm').click();
    await expect(page.getByTestId('ten-dom-input')).toBeVisible();
  });
});

for (const [lang, theme] of combos) {
  test(`M19 tenant screens pass axe and fit 375 px (${lang}, ${theme})`, async ({ page }) => {
    await prime(page, { user: 'u09', lang, theme });
    for (const path of ['/subscription', '/onboarding', '/domains', '/security?section=op']) {
      await page.setViewportSize({ width: 1440, height: 900 });
      await open(page, path);
      await axeClean(page);
      await page.setViewportSize({ width: 375, height: 800 });
      await noHorizontalScroll(page);
    }
  });
}
