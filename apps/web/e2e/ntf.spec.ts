import { createHmac } from 'node:crypto';
import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { axeClean, noHorizontalScroll, prime, ready, type Lang, type Theme } from './helpers';

// M07 notifications. Personas: u11 employee (Hessa: a clean inbox for counting), u05 policy admin (Reem: templates and the delivery log),
// u09 tenant admin (Abdullah: sender domain), u01 employee (Sara: the seeded inbox and preferences from the mockup).
// Events are raised through the Development-only endpoint POST /api/v1/ntf/dev/raise (M08+ raise them for real).

const combos: [Lang, Theme][] = [['en', 'light'], ['en', 'dark'], ['ar', 'light'], ['ar', 'dark']];
const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const uniq = () => `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;
const API = process.env.EPMS_E2E_API ?? 'http://nour.localhost:8080';
const HOOK_SECRET = process.env.EPMS_E2E_HOOK_SECRET ?? 'dev-webhook-secret'; // appsettings.Development.json, not a real secret

async function userId(request: APIRequestContext, user: string): Promise<string> {
  return ((await (await request.get('/api/v1/me', as(user))).json()) as { userId: string }).userId;
}

async function raise(request: APIRequestContext, eventKey: string, recipients: string[], extra: Record<string, unknown> = {}) {
  const r = await request.post('/api/v1/ntf/dev/raise', { ...as('u05'), data: { eventKey, recipients, dedupKey: `e2e:${uniq()}`, ...extra } });
  expect(r.status(), await r.text()).toBe(202);
}

async function unread(request: APIRequestContext, user: string): Promise<number> {
  return ((await (await request.get('/api/v1/ntf/inbox/unread-count', as(user))).json()) as { count: number }).count;
}

/** Waits until the worker has fanned out (the outbox and the job queue run in the background). */
async function waitUnread(request: APIRequestContext, user: string, expected: number) {
  await expect.poll(() => unread(request, user), { timeout: 60_000, intervals: [500, 1000, 2000] }).toBe(expected);
}

async function clearInbox(request: APIRequestContext, user: string) {
  expect((await request.post('/api/v1/ntf/inbox/read-all', as(user))).ok()).toBe(true);
}

async function open(page: Page, path: string) {
  await page.goto(path);
  await ready(page);
}

test.describe('bell and inbox', () => {
  test('bell shows the unread count, opening an item marks it read and follows the link, mark all read clears it', async ({ page, request }) => {
    const hessa = await userId(request, 'u11');
    await clearInbox(request, 'u11');
    await raise(request, 'document.published', [hessa], { objectType: 'document', objectId: 'POL-IT-0012', placeholders: { version: 'v9.1' } });
    await raise(request, 'review.due', [hessa], { objectType: 'document', objectId: 'POL-IS-0001', placeholders: { due_date: '31 Dec 2026' } });
    await raise(request, 'exception.expiring', [hessa], { placeholders: { 'exception.id': 'EXC-0099', expires_on: '1 Jan 2027' } });
    await waitUnread(request, 'u11', 3);

    await prime(page, { user: 'u11' });
    await open(page, '/tasks');
    await expect(page.getByTestId('ntf-badge')).toHaveText('3');
    await page.getByTestId('ntf-bell').click();
    const dropdown = page.getByTestId('ntf-dropdown');
    await expect(dropdown.getByTestId('ntf-row').first()).toBeVisible();
    expect(await dropdown.getByTestId('ntf-row').count()).toBeLessThanOrEqual(8); // latest 8 only
    const first = dropdown.getByTestId('ntf-row').filter({ hasText: 'Acceptable Use Policy' }).first();
    await expect(first).toBeVisible();
    await first.click();
    await expect(page).toHaveURL(/\/documents\/POL-IT-0012$/);
    await expect(page.getByTestId('ntf-badge')).toHaveText('2'); // immediately, not after the 60 s poll

    await page.getByTestId('ntf-bell').click();
    await page.getByTestId('ntf-mark-all').click();
    await expect(page.getByTestId('ntf-badge')).toHaveCount(0);
    await expect(page.getByTestId('ntf-mark-all')).toHaveCount(0);
    expect(await unread(request, 'u11')).toBe(0);

    await page.getByTestId('ntf-view-all').click();
    await expect(page).toHaveURL(/\/notifications$/);
    await expect(page.getByTestId('inbox')).toBeVisible();
  });

  test('inbox tabs: unread and mentions filter, counts, and the empty state', async ({ page, request }) => {
    const hessa = await userId(request, 'u11');
    await clearInbox(request, 'u11');
    await raise(request, 'mention.created', [hessa], { objectType: 'document', objectId: 'POL-IT-0012' });
    await raise(request, 'document.retired', [hessa], { objectType: 'document', objectId: 'POL-IS-0001' });
    await waitUnread(request, 'u11', 2);

    await prime(page, { user: 'u11' });
    await open(page, '/notifications');
    const inbox = page.getByTestId('inbox');
    await inbox.getByRole('tab', { name: /Mentions/ }).click();
    await expect(inbox.getByTestId('ntf-row')).not.toHaveCount(0);
    for (const row of await inbox.getByTestId('ntf-row').all()) await expect(row).toContainText(/mentioned you|replied|comment/i);
    await inbox.getByRole('tab', { name: /Unread/ }).click();
    await expect(inbox.getByTestId('ntf-row')).toHaveCount(2);
    await inbox.getByTestId('inbox-mark-all').click();
    await expect(inbox.getByText('No unread notifications')).toBeVisible();
    await noHorizontalScroll(page);
  });

  test("another user's notification is a 404", async ({ request }) => {
    const sara = await (await request.get('/api/v1/ntf/inbox?limit=1', as('u01'))).json() as { items: { id: string }[] };
    const id = sara.items[0]!.id;
    const r = await request.post(`/api/v1/ntf/inbox/${id}/read`, as('u11'));
    expect(r.status()).toBe(404);
  });
});

test.describe('preferences', () => {
  test('mandatory rows are locked, only enabled channels show, a change saves', async ({ page, request }) => {
    await prime(page, { user: 'u01' });
    await open(page, '/notifications?section=prefs');
    const prefs = page.getByTestId('prefs');
    await expect(prefs.locator('thead th')).toHaveText([/Category/i, /Email/i, /In-app/i, /Frequency/i]); // no Teams or Push before M20/M21
    for (const cat of ['attestation', 'approval']) {
      for (const ch of ['email', 'inapp']) {
        await expect(page.getByTestId(`pref-${cat}-${ch}`)).toBeChecked();
        await expect(page.getByTestId(`pref-${cat}-${ch}`)).toBeDisabled();
      }
      await expect(page.getByTestId(`freq-${cat}`)).toBeDisabled();
      await expect(page.getByTestId(`freq-${cat}`)).toHaveValue('immediate');
    }
    // Seed from the mockup: mentions off by e-mail, on in-app.
    await expect(page.getByTestId('pref-mention-email')).not.toBeChecked();
    await expect(page.getByTestId('prefs-save')).toBeDisabled();
    await page.getByTestId('freq-review').selectOption('digest');
    await page.getByTestId('prefs-save').click();
    await expect(page.getByText('Changes saved')).toBeVisible();
    const saved = await (await request.get('/api/v1/ntf/preferences', as('u01'))).json() as { rows: { category: string; frequency: string }[] };
    expect(saved.rows.find((r) => r.category === 'review')!.frequency).toBe('digest');
    // Back to the seed.
    await request.put('/api/v1/ntf/preferences', { ...as('u01'), data: { rows: [{ category: 'review', frequency: 'immediate', channels: { email: true, inapp: true } }] } });

    const locked = await request.put('/api/v1/ntf/preferences', { ...as('u01'), data: { rows: [{ category: 'attestation', frequency: 'immediate', channels: { email: false } }] } });
    expect(locked.status()).toBe(422);
    expect((await locked.json() as { code: string }).code).toBe('mandatory_category');
    const teams = await request.put('/api/v1/ntf/preferences', { ...as('u01'), data: { rows: [{ category: 'publication', frequency: 'immediate', channels: { teams: true } }] } });
    expect((await teams.json() as { code: string }).code).toBe('channel_disabled');
  });
});

test.describe('templates and delivery log', () => {
  test('edit EN and AR with the preview direction following the edited language, unknown placeholders block save', async ({ page, request }) => {
    expect((await request.get('/api/v1/ntf/templates', as('u01'))).status()).toBe(403);
    await prime(page, { user: 'u05' });
    await open(page, '/templates');
    await page.locator('[data-event="document.retired"] button').click();
    const editor = page.getByTestId('tpl-editor');
    await expect(editor).toContainText('Document retired');
    const subject = page.getByTestId('tpl-subject');
    await expect(subject).toHaveAttribute('dir', 'ltr');
    const stamp = uniq();
    await subject.fill(`Retired (${stamp}): {{document.title}}`);
    await expect(page.getByTestId('tpl-preview-subject')).toContainText(`Retired (${stamp}):`);

    await page.getByTestId('tpl-lang-ar').click();
    await expect(subject).toHaveAttribute('dir', 'rtl');
    await expect(page.locator('html')).toHaveAttribute('lang', 'en'); // the UI language doesn't change
    await expect(page.getByTestId('tpl-preview-subject')).toHaveAttribute('dir', 'rtl');
    await expect.poll(async () => page.locator('[data-testid=tpl-preview] iframe').getAttribute('srcdoc')).toContain('dir="rtl"');
    await subject.fill('{{document.title}} {{user.salary}}');
    await expect(page.getByTestId('tpl-unknown')).toContainText('{{user.salary}}');
    await expect(page.getByTestId('tpl-save')).toBeDisabled();
    await subject.fill(`أُوقفت (${stamp}): {{document.title}}`);
    await expect(page.getByTestId('tpl-unknown')).toHaveCount(0);
    await page.getByTestId('tpl-save').click();
    await expect(page.getByText('Changes saved')).toBeVisible();
    await expect(editor).toContainText('Reem Al-Dosari');

    const detail = await (await request.get('/api/v1/ntf/templates/document.retired/email', as('u05'))).json() as { subjectEn: string; subjectAr: string; version: number };
    expect(detail.subjectEn).toBe(`Retired (${stamp}): {{document.title}}`);
    expect(detail.subjectAr).toBe(`أُوقفت (${stamp}): {{document.title}}`);
    expect(detail.version).toBeGreaterThanOrEqual(2);
  });

  test('a signed bounce webhook shows as bounced in the filtered log with the banner; a forged one is refused', async ({ page, request }) => {
    test.setTimeout(180_000);
    const hessa = await userId(request, 'u11');
    type Log = { items: { id: string; eventKey: string; recipientName: string; status: string; error: string | null }[]; bounceRate7d: number; bounceAlert: boolean };
    const sign = (body: string) => `sha256=${createHmac('sha256', HOOK_SECRET).update(body).digest('hex')}`;
    /** Raises exception.expired to Hessa, waits for the e-mail and returns its delivery (a fresh one each time). */
    async function sentToHessa(seen: Set<string>) {
      await raise(request, 'exception.expired', [hessa], { placeholders: { 'exception.id': 'EXC-0101' } });
      let delivery: Log['items'][number] | undefined;
      await expect.poll(async () => {
        const log = await (await request.get('/api/v1/ntf/deliveries?event=exception.expired&status=sent', as('u05'))).json() as Log;
        delivery = log.items.find((i) => i.recipientName === 'Hessa Al-Subaie' && !seen.has(i.id));
        return !!delivery;
      }, { timeout: 60_000 }).toBe(true);
      seen.add(delivery!.id);
      return delivery!;
    }
    const seen = new Set<string>();
    const delivery = await sentToHessa(seen);

    const reason = `550 5.1.1 e2e ${uniq()}`;
    const body = JSON.stringify({ type: 'bounced', messageId: `<${delivery.id.replaceAll('-', '')}.nour@epms>`, reason });
    const forged = await request.post(`${API}/hooks/ntf/mailpit`, { data: body, headers: { 'Content-Type': 'application/json', 'X-Epms-Signature': 'sha256=00' } });
    expect(forged.status()).toBe(401);
    const ok = await request.post(`${API}/hooks/ntf/mailpit`, { data: body, headers: { 'Content-Type': 'application/json', 'X-Epms-Signature': sign(body) } });
    expect(ok.status(), await ok.text()).toBe(200);

    // Specs share the demo tenant, so the 7-day e-mail volume depends on what ran before. Bounce more real, signed deliveries until the
    // rate the API reports is above 2 %; the banner must then show (the threshold itself is covered by the backend tests).
    // A full suite run sends a few thousand e-mails, so this can take ~150 bounces; the cap only stops a runaway loop.
    for (let i = 0; i < 300; i++) {
      const state = await (await request.get('/api/v1/ntf/deliveries?status=bounced', as('u05'))).json() as Log;
      if (state.bounceAlert) break;
      const next = await sentToHessa(seen);
      const more = JSON.stringify({ type: 'bounced', messageId: `<${next.id.replaceAll('-', '')}.nour@epms>`, reason: `550 5.1.1 e2e ${uniq()}` });
      expect((await request.post(`${API}/hooks/ntf/mailpit`, { data: more, headers: { 'Content-Type': 'application/json', 'X-Epms-Signature': sign(more) } })).status()).toBe(200);
    }

    await prime(page, { user: 'u05' });
    await open(page, '/templates?tab=deliveries');
    await page.getByTestId('log-status').selectOption('bounced');
    const log = page.getByTestId('delivery-log');
    await expect(log.locator('tbody tr').first()).toBeVisible();
    for (const s of await log.locator('tbody tr').evaluateAll((rows) => rows.map((r) => (r as HTMLElement).dataset.status))) expect(s).toBe('bounced');
    await expect(log.locator('tbody tr', { hasText: reason })).toBeVisible();
    await expect(log.locator('tbody tr', { hasText: reason })).toContainText('h***@');
    await expect(page.getByTestId('bounce-banner')).toBeVisible(); // above 2 % over 7 days
  });

  test('sender domain card shows the records and the verified sender', async ({ page }) => {
    await prime(page, { user: 'u09' });
    await open(page, '/integrations?section=email');
    const card = page.getByTestId('sender-domain');
    await expect(card).toBeVisible();
    await page.getByTestId('domain-input').fill('nour.sa');
    if (await page.getByTestId('domain-save').isEnabled()) await page.getByTestId('domain-save').click();
    await expect(card.locator('tbody tr')).toHaveCount(2);
    await page.getByTestId('domain-verify').click();
    await expect(page.getByTestId('from-address')).toHaveText('EPMS <no-reply@nour.sa>');
    await expect(page.getByTestId('chip-spf')).toContainText('SPF');
  });
});

test.describe('accessibility', () => {
  for (const [lang, theme] of combos) {
    test(`notification screens are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u01', lang, theme });
      await open(page, '/notifications');
      await expect(page.getByTestId('ntf-row').first()).toBeVisible();
      await axeClean(page);
      await page.getByTestId('ntf-bell').click();
      await expect(page.getByTestId('ntf-dropdown').getByTestId('ntf-row').first()).toBeVisible();
      await axeClean(page);
      await page.keyboard.press('Escape');
      await open(page, '/notifications?section=prefs');
      await expect(page.getByTestId('prefs')).toBeVisible();
      await axeClean(page);
      await noHorizontalScroll(page);
    });

    test(`templates, delivery log and integrations are axe-clean (${lang}, ${theme})`, async ({ page }) => {
      await prime(page, { user: 'u05', lang, theme });
      await open(page, '/templates');
      await expect(page.getByTestId('tpl-preview-subject')).toBeVisible();
      await axeClean(page);
      await open(page, '/templates?tab=deliveries');
      await expect(page.getByTestId('delivery-log').locator('tbody tr').first()).toBeVisible();
      await axeClean(page);
      await page.evaluate(() => localStorage.setItem('epms.devUser', 'u09'));
      await open(page, '/integrations?section=email');
      await expect(page.getByTestId('sender-domain')).toBeVisible();
      await axeClean(page);
    });
  }
});

test('phone: bell dropdown and the inbox fit the screen', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await prime(page, { user: 'u01' });
  await open(page, '/notifications');
  await expect(page.getByTestId('ntf-row').first()).toBeVisible();
  await noHorizontalScroll(page);
  await page.getByTestId('ntf-bell').click();
  const box = await page.getByTestId('ntf-dropdown').boundingBox();
  expect(box!.x).toBeGreaterThanOrEqual(0);
  expect(box!.x + box!.width).toBeLessThanOrEqual(375);
});
