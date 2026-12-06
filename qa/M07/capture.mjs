// Runs the M07 demo script (prompt §10) in a real browser and saves screenshots into qa/M07/screens.
//   node qa/M07/capture.mjs [step]   (stack running at http://nour.localhost:5173, API on :8080, Mailpit UI on :8025)
// Sara's seeded language is Arabic (mockup); the demo wants her in English, so step 3 switches her to en and the end restores ar.
import { createRequire } from 'node:module';
import { createHmac } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const API = process.env.EPMS_E2E_API ?? 'http://nour.localhost:8080';
const MAILPIT = process.env.EPMS_MAILPIT ?? 'http://localhost:8025';
const HOOK_SECRET = 'dev-webhook-secret'; // appsettings.Development.json
const only = process.argv[2];
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const step = (n) => !only || only === String(n);
const as = (u) => ({ headers: { 'X-Dev-User': u } });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(url.startsWith('http') ? url : BASE + url); if (probe) await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(500); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}

const uid = async (u) => (await (await api.get('/api/v1/me', as(u))).json()).userId;
const unread = async (u) => (await (await api.get('/api/v1/ntf/inbox/unread-count', as(u))).json()).count;
async function raise(eventKey, recipients, extra = {}) {
  const r = await api.post('/api/v1/ntf/dev/raise', { ...as('u05'), data: { eventKey, recipients, dedupKey: `demo:${Date.now()}:${Math.random()}`, ...extra } });
  if (r.status() !== 202) throw new Error(`raise ${eventKey}: ${r.status()} ${await r.text()}`);
}
async function until(fn, what, ms = 60000) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(1000); }
  throw new Error(`timed out waiting for ${what}`);
}
/** Newest Mailpit message whose subject contains `text` (and, optionally, sent to `to`). */
async function mail(text, to) {
  return until(async () => {
    const list = await (await api.get(`${MAILPIT}/api/v1/messages?limit=50`)).json();
    return list.messages.find((m) => m.Subject.includes(text) && (!to || m.To.some((x) => x.Address === to)));
  }, `mail "${text}"`);
}
async function mailShot(msg, name) {
  const { ctx, page, shot } = await session({ user: 'u05', w: 1200, h: 900 });
  await page.goto(`${MAILPIT}/view/${msg.ID}`);
  await page.waitForTimeout(1500);
  await shot(name);
  await ctx.close();
}

// 1. Reem edits "Attestation requested": English subject, then ع and the Arabic subject; the preview flips to RTL. Save.
if (step(1)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/templates', 'tpl-events');
  await shot('01-templates-list');
  await page.locator('[data-event="attestation.assigned"] button').click();
  // Two phrasings, alternating, so every run has a change to save.
  const enA = 'Action needed: acknowledge {{document.title}} by {{due_date}}', enB = 'Action needed: please acknowledge {{document.title}} by {{due_date}}';
  const alt = (await page.getByTestId('tpl-subject').inputValue()) === enA;
  await page.getByTestId('tpl-subject').fill(alt ? enB : enA);
  await page.waitForTimeout(1200);
  await shot('02-template-edit-en');
  await page.getByTestId('tpl-lang-ar').click();
  await page.getByTestId('tpl-subject').fill(alt ? 'إجراء مطلوب: يُرجى الإقرار بـ {{document.title}} قبل {{due_date}}' : 'إجراء مطلوب: الإقرار بـ {{document.title}} قبل {{due_date}}');
  await page.waitForTimeout(1200);
  await shot('03-template-edit-ar-preview-rtl');
  await page.getByTestId('tpl-save').click();
  await page.waitForTimeout(1000);
  await shot('04-template-saved');

  // 2. Send test to me: arrives in Mailpit, branded, no policy text.
  await page.locator('[data-sonner-toast]').first().waitFor({ state: 'detached', timeout: 15000 }).catch(() => {});
  await page.getByTestId('tpl-test').click();
  await page.waitForTimeout(1000);
  await ctx.close();
  await mailShot(await mail('[TEST]'), '05-test-email-mailpit');
}

// 3. attestation.assigned to Sara (en) and Fahad (ar): each in their language, both bells go up.
if (step(3)) {
  await api.patch('/api/v1/me/preferences', { ...as('u01'), data: { preferredLanguage: 'en' } });
  await api.patch('/api/v1/me/preferences', { ...as('u15'), data: { preferredLanguage: 'ar' } });
  const [sara, fahad] = [await uid('u01'), await uid('u15')];
  const before = [await unread('u01'), await unread('u15')];
  await raise('attestation.assigned', [sara, fahad], { objectType: 'document', objectId: 'POL-IT-0012', placeholders: { due_date: '31 Dec 2026' } });
  await until(async () => (await unread('u01')) > before[0] && (await unread('u15')) > before[1], 'both bells');
  for (const [u, lang, name] of [['u01', 'en', '06-sara-bell-en'], ['u15', 'ar', '07-fahad-bell-ar']]) {
    const { ctx, page, go, shot } = await session({ user: u, lang });
    await go('/tasks', 'ntf-bell');
    await page.getByTestId('ntf-bell').click();
    await page.getByTestId('ntf-dropdown').waitFor();
    await shot(name);
    await ctx.close();
  }
  await mailShot(await mail('Action needed:'), '08-sara-email-en');
  await mailShot(await mail('إجراء مطلوب'), '09-fahad-email-ar');
}

// 4. Sara: preferences, attestation and approval locked; "New & updated documents" to Daily digest.
if (step(4)) {
  const { ctx, page, go, shot } = await session({ user: 'u01' });
  await go('/notifications?section=prefs', 'prefs');
  await page.getByTestId('freq-publication').selectOption('digest');
  await page.getByTestId('prefs-save').click();
  await page.waitForTimeout(1000);
  await shot('10-sara-preferences-digest');
  await ctx.close();
}

// 5. Three document.published: three in-app items now, one digest e-mail when the digest job runs.
if (step(5)) {
  const sara = await uid('u01');
  const before = await unread('u01');
  for (const [doc, v] of [['POL-IT-0012', '4.1'], ['POL-IS-0001', '4.3'], ['STD-IS-0004', '2.4']]) {
    await raise('document.published', [sara], { objectType: 'document', objectId: doc, placeholders: { version: v } });
  }
  await until(async () => (await unread('u01')) >= before + 3, 'three in-app items');
  const { ctx, page, go, shot } = await session({ user: 'u01' });
  await go('/notifications', 'inbox');
  await shot('11-sara-inbox-three-published');
  await ctx.close();
  const r = await api.post('/api/v1/ntf/dev/digest', as('u05'));
  console.log('digest', await r.text());
  await mailShot(await mail('Your daily digest'), '12-sara-digest-email');
}

// 6. A signed bounce webhook: bounced in the delivery log.
if (step(6)) {
  const log = await (await api.get('/api/v1/ntf/deliveries?event=attestation.assigned&status=sent', as('u05'))).json();
  const d = log.items.find((i) => i.recipientName === 'Fahad Al-Rashid') ?? log.items[0];
  const body = JSON.stringify({ type: 'bounced', messageId: `<${d.id.replaceAll('-', '')}.nour@epms>`, reason: '550 5.1.1 mailbox unavailable (demo)' });
  const sig = `sha256=${createHmac('sha256', HOOK_SECRET).update(body).digest('hex')}`;
  const r = await api.post(`${API}/hooks/ntf/mailpit`, { data: body, headers: { 'Content-Type': 'application/json', 'X-Epms-Signature': sig } });
  console.log('webhook', r.status());
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/templates?tab=deliveries', 'delivery-log');
  await page.getByTestId('log-status').selectOption('bounced');
  await page.waitForTimeout(1200);
  await shot('13-delivery-log-bounced');
  await ctx.close();
}

// 7. Arabic and dark: the screens mirror.
if (step(7)) {
  const s = await session({ user: 'u01', lang: 'ar', theme: 'dark' });
  await s.go('/notifications', 'inbox');
  await s.shot('14-inbox-ar-dark');
  await s.page.getByTestId('ntf-bell').click();
  await s.page.getByTestId('ntf-dropdown').waitFor();
  await s.shot('15-bell-ar-dark');
  await s.go('/notifications?section=prefs', 'prefs');
  await s.shot('16-preferences-ar-dark');
  await s.ctx.close();
  const r = await session({ user: 'u05', lang: 'ar', theme: 'dark' });
  await r.go('/templates', 'tpl-editor');
  await r.shot('17-templates-ar-dark');
  await r.go('/templates?tab=deliveries', 'delivery-log');
  await r.shot('18-delivery-log-ar-dark');
  await r.ctx.close();
  const a = await session({ user: 'u09', lang: 'ar', theme: 'dark' });
  await a.go('/integrations', 'sender-domain');
  await a.shot('19-integrations-ar-dark');
  await a.ctx.close();
  const p = await session({ user: 'u01', w: 390, h: 844 });
  await p.go('/notifications', 'inbox');
  await p.page.getByTestId('ntf-bell').click();
  await p.page.getByTestId('ntf-dropdown').waitFor();
  await p.shot('20-bell-mobile');
  await p.ctx.close();
}

// Back to the seed: Sara Arabic, publication immediate.
if (!only) {
  await api.patch('/api/v1/me/preferences', { ...as('u01'), data: { preferredLanguage: 'ar' } });
  await api.put('/api/v1/ntf/preferences', { ...as('u01'), data: { rows: [{ category: 'publication', frequency: 'immediate', channels: { email: true, inapp: true } }] } });
}
await api.dispose();
await browser.close();
