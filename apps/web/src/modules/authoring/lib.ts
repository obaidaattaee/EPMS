import { api, useApiQuery } from '@epms/api-client';
import type { EditorView, ExportStatus, PersonRef } from './types';

/** The editor bundle for a document's current draft (or the published version, read-only). */
export function useEditorView(code: string, lang?: 'en' | 'ar') {
  const q = lang ? `?lang=${lang}` : '';
  return useApiQuery<EditorView>(['aut', 'editor', code, lang ?? ''], `/aut/editor/${encodeURIComponent(code)}${q}`, {
    retry: (n, e) => e.status !== 404 && e.status !== 403 && n < 2,
    refetchOnWindowFocus: false,
  });
}

/** `/collab` (or an absolute URL) as a WebSocket URL on the current origin. */
export function collabSocketUrl(collabUrl: string): string {
  const u = new URL(collabUrl, window.location.href);
  if (u.protocol === 'http:') u.protocol = 'ws:';
  else if (u.protocol === 'https:') u.protocol = 'wss:';
  return u.toString();
}

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

/** Requests a branded export (AUT-07) and waits for it. Resolves to the signed download URL. */
export async function runExport(body: { documentId: string; versionId: string; lang: 'en' | 'ar'; format: 'pdf' | 'docx'; watermark?: string }, signal?: AbortSignal) {
  let s = await api.post<ExportStatus>('/aut/exports', body);
  for (let i = 0; i < 120 && s.status !== 'done' && s.status !== 'failed'; i++) {
    if (signal?.aborted) throw new DOMException('aborted', 'AbortError');
    await sleep(i < 10 ? 500 : 1500);
    s = await api.get<ExportStatus>(`/aut/exports/${s.id}`, signal);
  }
  if (s.status !== 'done' || !s.downloadUrl) throw new Error(s.error ?? 'export_failed');
  return s.downloadUrl;
}

/** Reading time in minutes: 200 words a minute in English, 180 in Arabic (M04 §7.2). */
export const readingMinutes = (words: number, lang: 'en' | 'ar') => Math.max(1, Math.round(words / (lang === 'ar' ? 180 : 200)));

/** Comment text with `@{id}` tokens split into text and mention parts for display. */
export function mentionParts(body: string, people: readonly PersonRef[]): ({ text: string } | { person: PersonRef | null; id: string })[] {
  const out: ({ text: string } | { person: PersonRef | null; id: string })[] = [];
  const re = /@\{([0-9a-fA-F-]{36})\}/g;
  let last = 0;
  for (let m = re.exec(body); m; m = re.exec(body)) {
    if (m.index > last) out.push({ text: body.slice(last, m.index) });
    const id = m[1]!.toLowerCase();
    out.push({ id, person: people.find((p) => p.id.toLowerCase() === id) ?? null });
    last = m.index + m[0].length;
  }
  if (last < body.length) out.push({ text: body.slice(last) });
  return out;
}

/** File size in KB / MB for attachment rows. */
export function fileSize(bytes: number, lang: string) {
  const nf = new Intl.NumberFormat(lang === 'ar' ? 'ar-u-nu-latn' : 'en', { maximumFractionDigits: 1 });
  return bytes >= 1024 * 1024 ? `${nf.format(bytes / 1024 / 1024)} MB` : `${nf.format(Math.max(1, Math.round(bytes / 1024)))} KB`;
}

/** sessionStorage that never throws (private mode, quota). */
export const store = {
  get<T>(key: string): T | null {
    try { const s = sessionStorage.getItem(key); return s ? (JSON.parse(s) as T) : null; } catch { return null; }
  },
  set(key: string, value: unknown) {
    try { sessionStorage.setItem(key, JSON.stringify(value)); } catch { /* storage unavailable */ }
  },
  remove(key: string) {
    try { sessionStorage.removeItem(key); } catch { /* storage unavailable */ }
  },
};

/** The document's languages with the second language switched on or off; the master always stays (G-M06-1). */
export function withSecondLanguage(master: 'en' | 'ar', on: boolean): ('en' | 'ar')[] {
  const other = master === 'en' ? 'ar' : 'en';
  return on ? [master, other] : [master];
}

/**
 * Label of a pre-submit check key. "section_empty:<key>" (FS-M04-1) names the section by its heading in the draft; the other keys
 * have a fixed label under aut.check.*.
 */
export function checkLabel(t: (k: string, o?: Record<string, unknown>) => string, key: string,
  clauses: readonly { isHeading: boolean; sectionKey: string; textPlain: string }[] = []): string {
  if (key.startsWith('section_empty:')) {
    const section = key.slice('section_empty:'.length);
    const title = clauses.find((c) => c.isHeading && c.sectionKey === section)?.textPlain || section;
    return t('aut.check.section_empty', { section: title });
  }
  return t(`aut.check.${key}`);
}
