import { useApiQuery } from '@epms/api-client';
import type { VersionComparison, VersionInfo, VersionList } from './types';

/** Visible versions of a document, newest first (VER-06 applied by the API). */
export function useVersions(documentId: string | undefined) {
  return useApiQuery<VersionList>(['ver', 'list', documentId ?? ''], `/ver/documents/${documentId}/versions`, { enabled: !!documentId, retry: (n, e) => e.status !== 404 && n < 2 });
}

/** Clause-level compare of two versions (VER-03). Frozen pairs never change, so they're cached for the session. */
export function useCompare(a: string | undefined, b: string | undefined, lang: 'en' | 'ar', path?: string) {
  const url = path ? `${path}${path.includes('?') ? '&' : '?'}lang=${lang}` : `/ver/compare?a=${a}&b=${b}&lang=${lang}`;
  return useApiQuery<VersionComparison>(['ver', 'compare', a ?? '', b ?? '', lang, path ?? ''], url, {
    enabled: !!a && !!b && a !== b,
    staleTime: 5 * 60_000,
    retry: (n, e) => e.status !== 404 && e.status !== 422 && n < 2,
  });
}

/** The date a version is known by: published, else approved, submitted or created. */
export const versionDate = (v: VersionInfo) => v.publishedAt ?? v.approvedAt ?? v.submittedAt ?? v.createdAt;

/** "3.1" from "v3.1" or "v3.1 draft"-style labels, for headings. */
export const shortLabel = (v: VersionInfo) => v.displayLabel.replace(/^v/, '');

/** Statuses whose record is frozen and hashed (shown with a lock). */
export const isFrozen = (v: VersionInfo) => ['approved', 'published', 'superseded', 'retired', 'archived'].includes(v.status);

/** Changes-only is the default for long documents (M05 §7.1). */
export const LONG_DOCUMENT_CLAUSES = 40;

/** Default A/B: the version in force against the newest one after it; otherwise the two newest. */
export function defaultPair(items: readonly { version: VersionInfo }[]): [string | undefined, string | undefined] {
  const list = items.map((i) => i.version);
  const published = list.find((v) => v.status === 'published');
  const newest = list[0];
  if (published && newest && newest.id !== published.id) return [published.id, newest.id];
  return [list[1]?.id, list[0]?.id];
}
