import { lazy, type ComponentType } from 'react';
import { registerDocumentPanel } from './slots';
import { FrameworksPanel } from './panels';

/** Library & search screens (M03), code-split per page. Keys are `/$page` ids from the nav. */
export const libPages: Record<string, ComponentType> = {
  library: lazy(() => import('./pages/LibraryPage').then((m) => ({ default: m.LibraryPage }))),
  documents: lazy(() => import('./pages/DocumentsPage').then((m) => ({ default: m.DocumentsPage }))),
  import: lazy(() => import('./pages/BulkImportPage').then((m) => ({ default: m.BulkImportPage }))),
};

export const LibSearchPage = lazy(() => import('./pages/SearchPage').then((m) => ({ default: m.SearchPage })));
/** `/documents/$code?tab=…&lang=…` (G-M12-2, G-M12-3): the open tab and the requested content language. */
export interface DocumentSearch { tab?: string; lang?: 'en' | 'ar' }
export function documentSearch(s: Record<string, unknown>): DocumentSearch {
  const out: DocumentSearch = {};
  if (typeof s.tab === 'string' && /^[a-z][a-z0-9-]{0,40}$/.test(s.tab) && s.tab !== 'content') out.tab = s.tab;
  if (s.lang === 'en' || s.lang === 'ar') out.lang = s.lang;
  return out;
}

export const DocumentPage = lazy(() => import('./pages/DocumentPage').then((m) => ({ default: m.DocumentPage })));

// M03's own side panel; M15 replaces it (same id) with the control mapping.
registerDocumentPanel({ id: 'frameworks', area: 'side', order: 100, labelKey: 'lib.doc.mappedTo', component: FrameworksPanel });
