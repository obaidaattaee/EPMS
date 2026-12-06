import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { prime, ready, type Lang, type Theme } from './helpers';

// M04 §12 "Visual": golden PNGs of PDF page 1 (English and Arabic) and of the editor at 1440/1024 px in light/dark.
// Goldens live next to this file (aut-visual.spec.ts-snapshots); refresh them deliberately with `--update-snapshots` after a reviewed
// design change. The PDF is a published document (stable content, effective date and branding); the editor is the seeded
// POL-IT-0015 draft opened read-only by the auditor, so no caret, presence or autosave changes the picture.

const as = (user: string) => ({ headers: { 'X-Dev-User': user } });
const pdfjsDir = join(dirname(createRequire(import.meta.url).resolve('pdfjs-dist/package.json')), 'build');

async function exportPdf(request: APIRequestContext, code: string, lang: Lang): Promise<Buffer> {
  const { document: doc } = await (await request.get(`/api/v1/lib/documents/${code}`, as('u05'))).json() as { document: { id: string } };
  let job = await (await request.post('/api/v1/aut/exports', { ...as('u05'), data: { documentId: doc.id, lang, format: 'pdf' } })).json() as
    { id: string; status: string; downloadUrl: string | null };
  for (let i = 0; i < 60 && !(job.status === 'done' && job.downloadUrl); i++) {
    expect(job.status).not.toBe('failed');
    await new Promise((r) => setTimeout(r, 1000));
    job = await (await request.get(`/api/v1/aut/exports/${job.id}`, as('u05'))).json() as typeof job;
  }
  expect(job.downloadUrl, 'export finished').toBeTruthy();
  const file = await request.get(job.downloadUrl!, as('u05'));
  expect(file.ok()).toBeTruthy();
  return file.body();
}

/** Renders page 1 with PDF.js on a blank page (fonts are embedded, so the result doesn't depend on installed fonts). */
async function renderFirstPage(page: Page, pdf: Buffer) {
  await page.route('http://pdf.test/**', async (route) => {
    const name = new URL(route.request().url()).pathname.slice(1);
    if (name === 'doc.pdf') return route.fulfill({ body: pdf, contentType: 'application/pdf' });
    if (name === 'index.html') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><html><body style="margin:0;background:#fff"><canvas id="c"></canvas></body></html>' });
    return route.fulfill({ body: readFileSync(join(pdfjsDir, name)), contentType: 'text/javascript' });
  });
  await page.goto('http://pdf.test/index.html');
  const text = await page.evaluate(async () => {
    const pdfjs = await import('http://pdf.test/pdf.min.mjs' as string) as typeof import('pdfjs-dist');
    pdfjs.GlobalWorkerOptions.workerSrc = 'http://pdf.test/pdf.worker.min.mjs';
    const doc = await pdfjs.getDocument({ url: 'http://pdf.test/doc.pdf' }).promise;
    const p = await doc.getPage(1);
    const viewport = p.getViewport({ scale: 1.25 });
    const canvas = document.getElementById('c') as HTMLCanvasElement;
    canvas.width = viewport.width;
    canvas.height = viewport.height;
    await p.render({ canvas, viewport }).promise;
    const content = await p.getTextContent();
    return content.items.map((it) => ('str' in it ? it.str : '')).join(' ');
  });
  return text;
}

test.describe('PDF page 1 goldens', () => {
  test('English master: header, controlled copy watermark, footer', async ({ page, request }) => {
    const text = await renderFirstPage(page, await exportPdf(request, 'POL-IS-0001', 'en'));
    expect(text).toContain('POL-IS-0001');
    expect(text).toContain('Uncontrolled when printed');
    await expect(page.locator('#c')).toHaveScreenshot('pdf-page1-en.png', { maxDiffPixelRatio: 0.002, threshold: 0.05 });
  });

  test('Arabic master: right to left, mirrored header and footer, shaped Arabic', async ({ page, request }) => {
    const text = await renderFirstPage(page, await exportPdf(request, 'POL-IS-0001', 'ar'));
    // Text extraction check: the Arabic wording comes out as real Arabic letters (no broken ligatures or boxes), IDs stay Latin.
    expect(text).toMatch(/[؀-ۿ]{3,}/);
    expect(text).toContain('POL-IS-0001');
    expect(text).not.toContain('�');
    await expect(page.locator('#c')).toHaveScreenshot('pdf-page1-ar.png', { maxDiffPixelRatio: 0.002, threshold: 0.05 });
  });
});

const editorCombos: [number, Theme, Lang][] = [[1440, 'light', 'en'], [1440, 'dark', 'en'], [1024, 'light', 'en'], [1024, 'dark', 'en'], [1440, 'light', 'ar'], [1440, 'dark', 'ar']];

for (const [width, theme, lang] of editorCombos) {
  test(`editor golden ${width}px ${theme} ${lang}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await prime(page, { user: 'u07', lang, theme });
    await page.goto('/documents/POL-IT-0015/edit');
    await ready(page);
    await expect(page.getByTestId('readonly-banner')).toBeVisible({ timeout: 20_000 });
    await expect(page.locator('.epms-doc p[data-number="1.1"]')).toBeVisible({ timeout: 20_000 });
    await page.evaluate(() => document.fonts.ready);
    await expect(page).toHaveScreenshot(`editor-${width}-${theme}-${lang}.png`, {
      animations: 'disabled',
      caret: 'hide',
      maxDiffPixelRatio: 0.003,
      mask: [page.getByTestId('save-status')],
    });
  });
}
