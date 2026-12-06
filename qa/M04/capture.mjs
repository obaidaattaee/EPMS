// Runs the M04 demo script (prompt §10) in a real browser and saves screenshots into qa/M04/screens.
//   node qa/M04/capture.mjs [step]   (stack running at http://nour.localhost:5173, API on :8080, collab on :1234)
// Creates one demo draft as Noura (u03) with Saad (u19) as co-author; step 9 deletes it again.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { mkdirSync, readFileSync, writeFileSync, existsSync, unlinkSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, 'screens');
mkdirSync(out, { recursive: true });
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const only = process.argv[2];
const browser = await chromium.launch();
const stateFile = path.join(here, '.demo-draft.json');
const step = (n) => !only || only === String(n);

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
  const editor = async (code) => {
    await go(`/documents/${code}/edit`, 'editor-content');
    await page.waitForFunction(() => document.querySelector('[data-testid=save-status]')?.getAttribute('data-state') !== 'connecting', null, { timeout: 20000 });
  };
  const caret = async (number) => { await page.locator(`.epms-doc p[data-number="${number}"]`).click({ position: { x: 420, y: 8 } }); await page.keyboard.press('End'); };
  return { ctx, page, go, shot, editor, caret };
}
const api = async (ctx, method, url, user, data) => {
  const r = await ctx.request.fetch(BASE + '/api/v1' + url, { method, headers: { 'X-Dev-User': user }, data });
  if (!r.ok()) throw new Error(`${method} ${url} → ${r.status()} ${await r.text()}`);
  return r.status() === 204 ? null : r.json();
};
const draft = () => JSON.parse(readFileSync(stateFile, 'utf8'));

// 1. Noura: Documents › New document → Policy with the template chips → Details with the ID preview → Blank template → editor with 8 guided sections.
if (step(1)) {
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go('/documents', 'documents-table');
  await page.getByTestId('new-document').click();
  await page.getByTestId('step-type').waitFor();
  await page.locator('[data-type="POL"]').click();
  await shot('01-wizard-type-template-sections');
  await page.getByTestId('wizard-next').click();
  await page.getByTestId('wizard-next').click(); // empty title → validation
  await shot('02-wizard-details-validation');
  await page.getByTestId('title-en').fill('Remote Access Policy');
  await page.getByTestId('title-ar').fill('سياسة الوصول عن بُعد');
  await page.getByTestId('category').selectOption({ index: 1 });
  await page.getByTestId('department').selectOption('IT');
  await page.getByRole('radio', { name: 'Internal' }).click();
  for (const input of await page.getByTestId('custom-fields').locator('input[aria-required="true"]').all()) await input.fill('NCA ECC-1:2018 · 2-2');
  for (const select of await page.getByTestId('custom-fields').locator('select').all()) await select.selectOption({ index: 2 });
  await page.getByTestId('id-preview').filter({ hasText: /POL-IT-\d{4}/ }).waitFor();
  await shot('03-wizard-details-id-preview');
  await page.getByTestId('wizard-next').click();
  await page.getByTestId('step-start').waitFor();
  await shot('04-wizard-start-options');
  await page.getByTestId('wizard-next').click();
  await page.waitForURL(/\/edit$/, { timeout: 20000 });
  await page.getByTestId('editor-content').waitFor();
  await page.waitForTimeout(1500);
  const code = page.url().split('/').at(-2);
  const view = await api(ctx, 'GET', `/aut/editor/${code}`, 'u03');
  const saad = await api(ctx, 'GET', '/me', 'u19');
  await api(ctx, 'PUT', `/aut/versions/${view.version.id}/coauthors`, 'u03', { userIds: [saad.userId] });
  writeFileSync(stateFile, JSON.stringify({ code, documentId: view.document.id, versionId: view.version.id }));
  await shot('05-editor-guided-sections');
  await ctx.close();
}

// 2. Arabic clause with an English acronym, a table and a callout; "Saved …".
if (step(2)) {
  const { code } = draft();
  const { ctx, page, shot, editor, caret } = await session({ user: 'u03' });
  await editor(code);
  await caret('1.1');
  await page.keyboard.type('This policy sets how staff connect to company systems from outside the office.');
  await caret('2.1');
  await page.keyboard.type('يجب استخدام MFA لجميع الأنظمة عند الاتصال عن بُعد.');
  await caret('4.1');
  await page.keyboard.type('Remote sessions must use the company VPN.');
  await page.keyboard.press('Enter');
  await page.keyboard.type('Sessions idle for 15 minutes are closed automatically.');
  await page.keyboard.press('Enter');
  await page.keyboard.type('Personal devices need an approved exception.');
  await page.getByTestId('tb-callout').click();
  await page.keyboard.type('Contractors follow the same rules through the vendor portal.');
  await caret('3.1');
  await page.keyboard.type('Owners and roles:');
  await page.getByTestId('tb-table').click();
  for (const cell of ['Role', 'Responsibility', 'Review', 'IT Security', 'Runs the VPN', 'Quarterly', 'Managers', 'Approve access', 'Monthly']) {
    await page.keyboard.type(cell);
    await page.keyboard.press('Tab');
  }
  await page.keyboard.press('Control+s');
  await page.getByText('Saved just now').waitFor({ timeout: 10000 }).catch(() => {});
  await shot('06-editor-arabic-clause-table-callout');
  await page.waitForTimeout(3500);
  await shot('07-editor-saved-seconds-ago');
  await ctx.close();
}

// 3. Saad opens the same draft: both avatars and cursors; Saad comments on 1.1 with @Noura; Noura sees the thread.
if (step(3)) {
  const { code } = draft();
  const noura = await session({ user: 'u03' });
  const saad = await session({ user: 'u19' });
  await noura.editor(code);
  await saad.editor(code);
  await noura.caret('2.1');
  await saad.caret('4.2');
  await saad.page.keyboard.type(' (VPN client 7 or later)');
  await noura.page.waitForTimeout(1200);
  await noura.shot('08-coediting-noura-sees-saad');
  await saad.caret('1.1');
  await saad.page.keyboard.press('Shift+Home');
  await saad.page.keyboard.press('Control+Alt+m');
  await saad.page.keyboard.type('Should this also cover contractors on the vendor portal? @Nou');
  await saad.page.getByTestId('mention-option').filter({ hasText: 'Noura Al-Harbi' }).click();
  await saad.shot('09-comment-with-mention-draft');
  await saad.page.keyboard.press('Control+Enter');
  await saad.page.locator('[data-thread-card]').first().waitFor();
  await saad.shot('10-comment-posted-saad');
  await noura.page.locator('[data-thread-card]').first().waitFor({ timeout: 15000 });
  await noura.page.waitForTimeout(800);
  await noura.shot('11-comment-reaches-noura');
  await noura.ctx.close();
  await saad.ctx.close();
}

// 4. Move clause 4.3 above 4.1 (Alt+↑ twice): numbers change, the hover key badge stays with the clause.
if (step(4)) {
  const { code } = draft();
  const { ctx, page, shot, editor, caret } = await session({ user: 'u03' });
  await editor(code);
  await page.locator('.epms-doc p[data-number="4.3"]').hover();
  await shot('12-before-move-key-badge');
  const key = await page.locator('.epms-doc p[data-number="4.3"]').getAttribute('data-key');
  await caret('4.3');
  await page.keyboard.press('Alt+ArrowUp');
  await page.keyboard.press('Alt+ArrowUp');
  await page.locator(`.epms-doc p[data-key="${key}"]`).hover();
  await shot('13-after-move-renumbered-same-key');
  console.log('moved key', key, '→', await page.locator(`.epms-doc p[data-key="${key}"]`).getAttribute('data-number'));
  await ctx.close();
}

// 5. Close the browser mid-typing, reopen: nothing lost.
if (step(5)) {
  const { code } = draft();
  const first = await session({ user: 'u03' });
  await first.editor(code);
  await first.caret('5.1');
  await first.page.keyboard.type('Compliance is checked every quarter by Internal Audit.');
  await first.shot('14-typing-before-crash');
  await first.ctx.close();
  const again = await session({ user: 'u03' });
  await again.editor(code);
  await again.page.locator('.epms-doc p[data-number="5.1"]').scrollIntoViewIfNeeded();
  await again.shot('15-reopened-nothing-lost');
  await again.ctx.close();
}

// 6. Drop an attachment: Scanning… then Malware scan passed.
if (step(6)) {
  const { code } = draft();
  const { ctx, page, shot, editor } = await session({ user: 'u03' });
  await editor(code);
  await page.getByRole('tab', { name: 'Files' }).click();
  await page.getByTestId('files-panel').waitFor();
  const csv = 'Software,Version,Approved\nVPN client,7.2,Yes\nBrowser,126,Yes\n';
  await page.getByTestId('attachment-input').setInputFiles({ name: 'Approved software list.csv', mimeType: 'text/csv', buffer: Buffer.from(csv) });
  await page.getByText('Scanning…').first().waitFor({ timeout: 10000 }).catch(() => {});
  await shot('16-attachment-scanning');
  await page.getByText('Malware scan passed').first().waitFor({ timeout: 60000 });
  await shot('17-attachment-scan-passed');
  await ctx.close();
}

// 7. Preview the PDF: DRAFT watermark, header with ID and version, Arabic shaped.
if (step(7)) {
  const { code } = draft();
  const { ctx, page, shot, editor } = await session({ user: 'u03' });
  await editor(code);
  await page.getByTestId('preview').click();
  await page.getByTestId('pdf-viewer').locator('canvas').first().waitFor({ timeout: 60000 });
  await page.waitForTimeout(1500);
  await shot('18-pdf-preview-watermark-header');
  await ctx.close();
}

// 8. POL-IT-0012 (published v3.1, under revision): the action opens the v4.0 draft with the same keys and the AI suggestion bar.
if (step(8)) {
  const { ctx, page, go, shot } = await session({ user: 'u03' });
  await go('/documents/POL-IT-0012', 'document-page');
  await shot('19-published-document-under-revision');
  await page.getByTestId('open-editor').or(page.getByTestId('new-version')).first().click();
  await page.getByTestId('editor-content').waitFor({ timeout: 20000 });
  await page.waitForTimeout(1500);
  await page.locator('.epms-doc .epms-ai-bar').scrollIntoViewIfNeeded();
  await page.locator('.epms-doc p[data-key="c3-5"]').hover();
  await shot('20-v4-draft-same-keys-ai-suggestion');
  await ctx.close();
}

// Extra views for the QA review: Arabic RTL editor and wizard, dark mode, templates, 1024 px, read-only.
if (step(9)) {
  const { code } = draft();
  for (const [lang, theme, name] of [['ar', 'light', '21-editor-ar-light'], ['en', 'dark', '22-editor-en-dark'], ['ar', 'dark', '23-editor-ar-dark']]) {
    const s = await session({ user: 'u03', lang, theme });
    await s.editor(code);
    await s.shot(name);
    await s.ctx.close();
  }
  const ar = await session({ user: 'u03', lang: 'ar' });
  await ar.go('/documents/new', 'step-type');
  await ar.page.locator('[data-type="POL"]').click();
  await ar.shot('24-wizard-ar');
  await ar.ctx.close();
  const t = await session({ user: 'u05' });
  await t.go('/doc-templates', 'template-editor');
  await t.shot('25-templates');
  await t.ctx.close();
  const narrow = await session({ user: 'u03', w: 1024, h: 768 });
  await narrow.editor(code);
  await narrow.shot('26-editor-1024');
  await narrow.ctx.close();
  const ro = await session({ user: 'u07' });
  await ro.go(`/documents/${code}/edit`, 'readonly-banner');
  await ro.shot('27-read-only-auditor');
  await ro.ctx.close();
}

if (step(10) && existsSync(stateFile)) {
  const { documentId } = draft();
  const ctx = await browser.newContext();
  await api(ctx, 'DELETE', `/lib/documents/${documentId}`, 'u03');
  await ctx.close();
  unlinkSync(stateFile);
  console.log('demo draft deleted');
}
await browser.close();
