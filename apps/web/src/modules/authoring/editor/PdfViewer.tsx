import { useEffect, useRef, useState } from 'react';
import { useTranslation } from '@epms/i18n';
import { ScreenState, Skeleton } from '@epms/ui';

/** Renders every page of a PDF (signed URL) to canvases with PDF.js, loaded on demand. */
export function PdfViewer({ url, label, maxPages = 50 }: { url: string; label: string; maxPages?: number }) {
  const { t } = useTranslation();
  const host = useRef<HTMLDivElement>(null);
  const [state, setState] = useState<'loading' | 'ready' | 'error'>('loading');
  const [pages, setPages] = useState(0);

  useEffect(() => {
    let cancelled = false;
    let destroy: (() => void) | undefined;
    setState('loading');
    void (async () => {
      try {
        const pdfjs = await import('pdfjs-dist');
        pdfjs.GlobalWorkerOptions.workerSrc = new URL('pdfjs-dist/build/pdf.worker.min.mjs', import.meta.url).toString();
        const task = pdfjs.getDocument({ url });
        destroy = () => void task.destroy();
        const pdf = await task.promise;
        if (cancelled || !host.current) return;
        host.current.replaceChildren();
        const n = Math.min(pdf.numPages, maxPages);
        setPages(pdf.numPages);
        const width = host.current.clientWidth || 800;
        for (let i = 1; i <= n; i++) {
          const page = await pdf.getPage(i);
          if (cancelled || !host.current) return;
          const base = page.getViewport({ scale: 1 });
          const scale = Math.min(2, (width - 2) / base.width);
          const vp = page.getViewport({ scale: scale * (window.devicePixelRatio || 1) });
          const canvas = document.createElement('canvas');
          canvas.width = vp.width;
          canvas.height = vp.height;
          canvas.style.width = `${vp.width / (window.devicePixelRatio || 1)}px`;
          canvas.className = 'pdf-page';
          canvas.setAttribute('role', 'img');
          canvas.setAttribute('aria-label', t('aut.pdf.page', { n: i, total: pdf.numPages }));
          canvas.dataset.page = String(i);
          host.current.append(canvas);
          await page.render({ canvas, viewport: vp }).promise;
          if (i === 1) setState('ready');
        }
        setState('ready');
      } catch {
        if (!cancelled) setState('error');
      }
    })();
    return () => { cancelled = true; destroy?.(); };
  }, [url, maxPages, t]);

  return (
    <div aria-label={label} role="document" aria-busy={state === 'loading'} data-testid="pdf-viewer" data-pages={pages}>
      {state === 'loading' && <Skeleton className="h-[480px] w-full" />}
      {state === 'error' && <ScreenState kind="error" title={t('aut.pdf.error')} />}
      <div ref={host} className="flex flex-col items-center gap-4" />
      {pages > maxPages && <p className="text-[12px] muted text-center mt-3">{t('aut.pdf.more', { n: pages - maxPages })}</p>}
    </div>
  );
}
