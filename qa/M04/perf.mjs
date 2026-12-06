// M04 §12 performance checks against the running dev stack (web :5173, API :8080, collab :1234):
//   1. editor load of a 30-page policy, p95 < 2.5 s (fresh browser context each time, so no offline copy or warm memory);
//   2. autosave round trip, p95 < 500 ms (Ctrl/Cmd+S → collab stores through the API, projection included → "saved" reply);
//   3. export of the 30-page policy to PDF, p95 < 15 s (new content each run, so the export cache never answers).
//   node qa/M04/perf.mjs            → prints the figures and writes qa/M04/perf.txt
// Creates one draft as Noura (u03) and deletes it at the end.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { writeFileSync } from 'node:fs';
import path from 'node:path';

const require = createRequire(new URL('../../apps/web/package.json', import.meta.url));
const { chromium, request: pwRequest } = require('@playwright/test');
const here = path.dirname(fileURLToPath(import.meta.url));
const BASE = process.env.EPMS_E2E_URL ?? 'http://nour.localhost:5173';
const LOADS = Number(process.env.LOADS ?? 12);
const SAVES = Number(process.env.SAVES ?? 25);
const EXPORTS = Number(process.env.EXPORTS ?? 5);
const CLAUSES_PER_SECTION = 30; // 8 sections × 30 clauses × ~45 words ≈ 11,000 words ≈ 30 A4 pages

const api = await pwRequest.newContext({ baseURL: BASE, extraHTTPHeaders: { 'X-Dev-User': 'u03' } });
const call = async (method, url, data, headers) => {
  const r = await api.fetch('/api/v1' + url, { method, data, headers });
  if (!r.ok()) throw new Error(`${method} ${url} → ${r.status()} ${await r.text()}`);
  return { body: r.status() === 204 ? null : await r.json(), etag: r.headers()['etag'] };
};
const p = (xs, q) => { const s = [...xs].sort((a, b) => a - b); return s[Math.min(s.length - 1, Math.ceil(q * s.length) - 1)]; };
const fmt = (xs) => `n=${xs.length} median ${p(xs, 0.5).toFixed(0)} ms · p95 ${p(xs, 0.95).toFixed(0)} ms · max ${Math.max(...xs).toFixed(0)} ms`;
const key = () => Array.from({ length: 10 }, () => 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789'[Math.floor(Math.random() * 62)]).join('');
const words = 'staff must protect company information systems and data by following approved controls reporting incidents promptly and reviewing access rights every quarter with their line manager and the security team'.split(' ');
const sentence = (n, i) => Array.from({ length: n }, (_, k) => words[(i * 7 + k) % words.length]).join(' ') + '.';

// ── Build a 30-page draft from the Policy template ────────────────────────────────────────────────────────────────
const catalog = (await call('GET', '/lib/catalog')).body;
const draft = (await call('POST', '/aut/drafts', {
  typeCode: 'POL', start: 'template',
  meta: { titleEn: `Perf 30-page policy ${Date.now().toString(36)}`, titleAr: 'سياسة اختبار الأداء', categoryId: catalog.categories[0].id, departmentCode: 'IT', classification: 'internal', masterLanguage: 'en' },
})).body;
const lines = [];
const log = (s) => { console.log(s); lines.push(s); };
try {
  let { body: view, etag } = await call('GET', `/aut/editor/${draft.code}`);
  const build = (tag) => ({
    ...view.variant.content,
    content: view.variant.content.content.map((section, si) => section.type !== 'section' ? section : {
      ...section,
      content: [
        section.content.find((n) => n.type === 'heading'),
        ...Array.from({ length: CLAUSES_PER_SECTION }, (_, ci) => ({
          type: 'clause', attrs: { stableKey: key(), dir: 'auto', aiSuggested: false, aiInteractionId: null },
          content: [{ type: 'text', text: `${ci === 0 ? tag + ' ' : ''}${sentence(45, si * 100 + ci)}` }],
        })),
      ],
    }),
  });
  ({ body: view, etag } = await call('PUT', `/aut/versions/${draft.versionId}/variants/en`, { content: build('Run 0.') }, { 'If-Match': etag }));
  log(`Draft ${draft.code}: ${view.clauses.length} clauses, ${view.variant.wordCount} words`);

  const browser = await chromium.launch();
  const newPage = async () => {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    await ctx.addInitScript(() => { localStorage.setItem('epms.devUser', 'u03'); localStorage.setItem('epms.lang', 'en'); localStorage.setItem('epms.theme', 'light'); });
    return { ctx, page: await ctx.newPage() };
  };
  const last = `8.${CLAUSES_PER_SECTION}`;

  // ── 1. Editor load ──────────────────────────────────────────────────────────────────────────────────────────
  const loads = [];
  for (let i = 0; i <= LOADS; i++) {
    const { ctx, page } = await newPage();
    const t0 = performance.now();
    await page.goto(`${BASE}/documents/${draft.code}/edit`);
    await page.locator(`.epms-doc p[data-number="${last}"]`).waitFor({ state: 'attached', timeout: 30000 });
    await page.waitForFunction(() => document.querySelector('[data-testid=save-status]')?.getAttribute('data-state') === 'saved', null, { timeout: 30000 });
    const ms = performance.now() - t0;
    if (i > 0) loads.push(ms); // the first run warms Vite's dev transforms and the collab server's in-memory document
    await ctx.close();
  }
  log(`1. Editor load, 30-page policy (navigation → last clause rendered and synced): ${fmt(loads)} — target p95 < 2500 ms`);

  // ── 2. Autosave round trip ──────────────────────────────────────────────────────────────────────────────────
  const { ctx, page } = await newPage();
  let resolveSaved = null;
  page.on('websocket', (ws) => ws.on('framereceived', ({ payload }) => {
    const text = typeof payload === 'string' ? payload : Buffer.from(payload).toString('latin1');
    if (text.includes('"type":"saved"') && resolveSaved) { resolveSaved(); resolveSaved = null; }
  }));
  await page.goto(`${BASE}/documents/${draft.code}/edit`);
  await page.waitForFunction(() => document.querySelector('[data-testid=save-status]')?.getAttribute('data-state') === 'saved', null, { timeout: 30000 });
  const saves = [];
  for (let i = 0; i <= SAVES; i++) {
    await page.locator('.epms-doc p[data-number="4.1"]').click({ position: { x: 300, y: 8 } });
    await page.keyboard.press('End');
    await page.keyboard.type(` s${i}`);
    const saved = new Promise((r) => { resolveSaved = r; });
    const t0 = performance.now();
    await page.keyboard.press('Control+s');
    await saved;
    if (i > 0) saves.push(performance.now() - t0);
  }
  await ctx.close();
  log(`2. Autosave round trip (Ctrl+S → stored through the API with projection → "saved"): ${fmt(saves)} — target p95 < 500 ms`);
  await browser.close();

  // ── 3. Export 30 pages ──────────────────────────────────────────────────────────────────────────────────────
  const exportsMs = [];
  let pages = 0;
  for (let i = 1; i <= EXPORTS; i++) {
    ({ body: view, etag } = await call('GET', `/aut/editor/${draft.code}`));
    await call('PUT', `/aut/versions/${draft.versionId}/variants/en`, { content: build(`Run ${i}.`) }, { 'If-Match': etag });
    const t0 = performance.now();
    let job = (await call('POST', '/aut/exports', { documentId: draft.documentId, versionId: draft.versionId, lang: 'en', format: 'pdf' })).body;
    while (job.status !== 'done') {
      if (job.status === 'failed') throw new Error('export failed');
      await new Promise((r) => setTimeout(r, 200));
      job = (await call('GET', `/aut/exports/${job.id}`)).body;
    }
    exportsMs.push(performance.now() - t0);
    if (i === 1) {
      const pdf = (await (await api.get(job.downloadUrl)).body()).toString('latin1');
      pages = (pdf.match(/\/Type\s*\/Page[^s]/g) ?? []).length;
    }
  }
  log(`3. Export to PDF (request → file ready), ${pages} pages: ${fmt(exportsMs)} — target p95 < 15000 ms`);
} finally {
  await call('DELETE', `/lib/documents/${draft.documentId}`).catch((e) => console.error(String(e)));
  await api.dispose();
}
const header = `M04 performance — ${new Date().toISOString()} — dev stack on one Windows 11 laptop (Vite dev server, API in Debug, Gotenberg in Docker)\n`;
writeFileSync(path.join(here, 'perf.txt'), header + lines.join('\n') + '\n');
