import { useApiQuery } from '@epms/api-client';
import type { GridRow, Lang, ReaderLanguage, TranslationGrid, TranslationsOverview } from './types';

const noRetry404 = (n: number, e: { status: number }) => e.status !== 404 && e.status !== 403 && n < 2;

/** Per-language translation status of a document's working version (draft or in review, else the version in force). */
export function useDocumentTranslations(documentId: string | undefined) {
  return useApiQuery<TranslationsOverview>(['loc', 'doc', documentId ?? ''], `/loc/documents/${documentId}/translations`, { enabled: !!documentId, retry: noRetry404 });
}

/** Per-language translation status of one version. */
export function useVersionTranslations(versionId: string | undefined) {
  return useApiQuery<TranslationsOverview>(['loc', 'version', versionId ?? ''], `/loc/versions/${versionId}/translations`, { enabled: !!versionId, retry: noRetry404 });
}

export function useTranslationGrid(versionId: string | undefined, lang: Lang | undefined, enabled = true) {
  return useApiQuery<TranslationGrid>(['loc', 'grid', versionId ?? '', lang ?? ''], `/loc/versions/${versionId}/translations/${lang}/grid`, {
    enabled: enabled && !!versionId && !!lang, retry: noRetry404,
  });
}

/** What the reader sees (LOC-05): `requested` null means the user's preferred language. */
export function useReaderLanguage(documentId: string | undefined, requested: Lang | null) {
  return useApiQuery<ReaderLanguage>(['loc', 'reader', documentId ?? '', requested ?? ''], `/loc/documents/${documentId}/reader-language${requested ? `?lang=${requested}` : ''}`, {
    enabled: !!documentId, retry: noRetry404, staleTime: 30_000, placeholderData: (prev) => prev,
  });
}

export type RowFilter = 'all' | 'flagged' | 'untranslated';

/** Rows the filter pills keep (headings of kept clauses are not forced in: every row stands alone). */
export function filterRows(rows: GridRow[], filter: RowFilter): GridRow[] {
  if (filter === 'flagged') return rows.filter((r) => r.state !== 'current');
  if (filter === 'untranslated') return rows.filter((r) => r.state === 'untranslated');
  return rows;
}

/** Index of the next (dir 1) or previous (dir -1) flagged row from `from`, wrapping; -1 when none. */
export function nextFlagged(rows: GridRow[], from: number, dir: 1 | -1): number {
  const n = rows.length;
  for (let i = 1; i <= n; i++) {
    const idx = (((from + dir * i) % n) + n) % n;
    if (rows[idx]!.state !== 'current') return idx;
  }
  return -1;
}

/** The mark-updated button is live only after the translation of a flagged clause changed (the server checks too). */
export const canMarkUpdated = (r: GridRow) => r.state !== 'current' && r.masterChange !== 'removed' && r.editedSinceFlag;
export const canConfirm = (r: GridRow) => r.state === 'outdated';
