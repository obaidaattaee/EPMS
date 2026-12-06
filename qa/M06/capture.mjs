// Runs the M06 demo script (prompt §10) in a real browser and saves screenshots into qa/M06/screens.
//   node qa/M06/capture.mjs [step]   (stack running at http://nour.localhost:5173, API on :8080, collab on :1234)
// POL-IT-0012 v4.0 is in review (D-M05-4), so steps 1–4 run on a new draft of POL-HR-0008 (D-M06-1): its published Arabic lags on
// two clauses, which the new draft copies. Step 3 resolves them and step 4 edits the master (reseed to repeat).
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const only = process.argv[2];
const browser = await chromium.launch();
const api = await pwRequest.newContext({ baseURL: BASE });
const step = (n) => !only || only === String(n);
const as = (u, extra = {}) => ({ headers: { 'X-Dev-User': u, ...extra } });

async function session({ user, lang = 'en', theme = 'light', w = 1440, h = 900 }) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  await ctx.addInitScript(([u, l, t]) => {
    if (sessionStorage.getItem('primed')) return;
    sessionStorage.setItem('primed', '1');
    localStorage.setItem('epms.devUser', u); localStorage.setItem('epms.lang', l); localStorage.setItem('epms.theme', t);
  }, [user, lang, theme]);
  const page = await ctx.newPage();
  const go = async (url, probe) => { await page.goto(BASE + url); await page.getByTestId(probe).first().waitFor({ timeout: 20000 }); await page.waitForTimeout(800); };
  const shot = async (name, full = false) => { await page.waitForTimeout(500); await page.screenshot({ path: path.join(out, `${name}.png`), fullPage: full }); console.log('saved', name); };
  return { ctx, page, go, shot };
}

/** The POL-HR-0008 working draft (created on first run). */
async function hrDraft() {
  const doc = await (await api.get('/api/v1/lib/documents/POL-HR-0008', as('u05'))).json();
  const id = doc.document.id;
  const ov = await (await api.get(`/api/v1/loc/documents/${id}/translations`, as('u05'))).json();
  if (ov.versionStatus === 'draft') return ov;
  const r = await api.post(`/api/v1/aut/documents/${id}/new-draft`, as('u05'));
  if (!r.ok()) throw new Error(`new draft: ${r.status()} ${await r.text()}`);
  return (await api.get(`/api/v1/loc/documents/${id}/translations`, as('u05'))).json();
}

// 0. POL-IT-0012 v4.0 (in review): the seeded flags 3.2, 3.4 and the new 3.5, read-only with the lock banner.
if (step(0)) {
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go('/documents/POL-IT-0012/translate?lang=ar', 'translate-page');
  await page.getByTestId('row-c3-2').scrollIntoViewIfNeeded();
  await shot('00-pol-it-0012-v4-flags-read-only');
  await ctx.close();
}

// 1. The draft in the editor: the header chip "AR: 2 out of date" and the Translation button.
if (step(1)) {
  await hrDraft();
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents/POL-HR-0008/edit', 'tr-chip-ar');
  await shot('01-editor-translation-chip');
  await page.getByTestId('open-translation').click();
  await page.getByTestId('translate-page').waitFor();
  await page.waitForTimeout(800);
  // 2. The grid: master changed rows with mini redlines, the BR-19 banner and Mark current disabled.
  await shot('02-grid-flags-and-br19', true);
  await page.getByRole('radio', { name: /^Flagged/ }).click();
  await shot('03-grid-flagged-filter');
  await ctx.close();
}

// 3. Resolve: edit the first flag and mark it updated, confirm the second unchanged, then mark current; the Documents list turns green.
if (step(3)) {
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents/POL-HR-0008/translate?lang=ar', 'translate-page');
  const keys = await page.locator('[data-row][data-state="outdated"]').evaluateAll((els) => els.map((e) => e.getAttribute('data-testid')));
  if (keys.length >= 2) {
    const a = page.getByTestId(keys[0]);
    await a.getByTestId('tr-input').fill('تُحفظ السجلات التي تثبت الالتزام بهذه الوثيقة طوال مدة الاحتفاظ المحددة لنوعها في جدول الاحتفاظ.');
    await a.getByTestId('tr-input').blur();
    await a.getByTestId('mark-updated').waitFor();
    await page.waitForTimeout(600);
    await shot('04-edited-before-mark-updated');
    await a.getByTestId('mark-updated').click();
    await page.getByTestId(keys[1]).getByTestId('confirm').click();
    await page.waitForTimeout(800);
    await page.getByTestId('mark-current').click();
    await page.waitForTimeout(1000);
  }
  await shot('05-translation-current-100');
  await go('/documents?q=POL-HR-0008', 'tenant-name');
  await page.waitForTimeout(1500);
  await shot('06-documents-list-current');
  await ctx.close();
}

// 4. Edit one master clause: the grid flags exactly that clause.
if (step(4)) {
  const ov = await hrDraft();
  const cur = await api.get(`/api/v1/aut/versions/${ov.versionId}/variants/en`, as('u05'));
  const body = await cur.json();
  let edited = null;
  const walk = (n) => { if (!edited && n.type === 'clause' && n.attrs?.stableKey === 'c3-1') { n.content = [{ type: 'text', text: 'The owner reviews this document at least every 6 months, or sooner after a significant change.' }]; edited = n; } (n.content ?? []).forEach(walk); };
  walk(body.variant.content);
  const put = await api.put(`/api/v1/aut/versions/${ov.versionId}/variants/en`, { ...as('u05', { 'If-Match': cur.headers().etag ?? '' }), data: { content: body.variant.content } });
  console.log('master edit:', put.status());
  const { ctx, page, go, shot } = await session({ user: 'u05' });
  await go('/documents/POL-HR-0008/translate?lang=ar', 'translate-page');
  await page.getByTestId('row-c3-1').scrollIntoViewIfNeeded();
  await shot('07-master-edit-flags-one-clause');
  await ctx.close();
}

// 5. Arabic UI: the columns swap sides and each text keeps its own direction; dark mode; phone.
if (step(5)) {
  const ar = await session({ user: 'u05', lang: 'ar' });
  await ar.go('/documents/POL-HR-0008/translate?lang=ar', 'translate-page');
  await ar.shot('08-grid-arabic-ui', true);
  await ar.ctx.close();
  const dark = await session({ user: 'u05', lang: 'ar', theme: 'dark' });
  await dark.go('/documents/POL-IT-0012/translate?lang=ar', 'translate-page');
  await dark.shot('09-grid-arabic-dark');
  await dark.ctx.close();
  const phone = await session({ user: 'u05', w: 390, h: 844 });
  await phone.go('/documents/POL-IT-0012/translate?lang=ar', 'translate-page');
  await phone.shot('10-grid-mobile', true);
  await phone.ctx.close();
}

// 6. Sara (Arabic preference): banner B with "Updated in English — view" on PRC-IS-0007. STD-IT-0011 (in review, D-M06-6) shows
//    notice A to Omar (compliance) with Arabic as his preference.
if (step(6)) {
  const { ctx, page, go, shot } = await session({ user: 'u01', lang: 'ar' });
  await go('/documents/PRC-IS-0007', 'banner-b');
  await shot('11-sara-banner-b');
  await page.getByTestId('outdated-link').first().getByRole('button').click();
  await page.getByTestId('outdated-master').first().scrollIntoViewIfNeeded();
  await shot('12-sara-updated-in-english-view');
  await ctx.close();
  // Notice A follows the reader's saved preference: Omar switches his to Arabic for this shot, then back.
  await api.patch('/api/v1/me/preferences', { ...as('u06'), data: { preferredLanguage: 'ar' } });
  const omar = await session({ user: 'u06', lang: 'ar' });
  await omar.go('/documents/STD-IT-0011', 'notice-a');
  await omar.shot('13-notice-a-english-only');
  await omar.ctx.close();
  await api.patch('/api/v1/me/preferences', { ...as('u06'), data: { preferredLanguage: 'en' } });
}

await api.dispose();
await browser.close();
