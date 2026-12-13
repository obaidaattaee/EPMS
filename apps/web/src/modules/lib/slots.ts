import type { ComponentType, ReactNode } from 'react';
import type { Rule } from '@epms/permissions';
import type { DocumentDetail } from './types';

/**
 * Document page slot registry (M03 frontend contract, used by M04–M22).
 * A panel renders as an extra tab (`area: 'tab'`), in the side column (`area: 'side'`), as a header action button (`area: 'action'`) or as a chip
 * next to the header tags (`area: 'flag'`, M12: "my acknowledgment is overdue"), ordered by `order`.
 * `permission` hides the panel when the reader lacks it (the API still enforces access on its own data).
 */
export interface DocumentPanel {
  id: string;
  area: 'side' | 'tab' | 'action' | 'flag';
  order: number;
  /** i18n key of the tab label or side card title. */
  labelKey: string;
  permission?: Rule;
  /** Feature flag that must be on (flags from /me). */
  flag?: string;
  component: ComponentType<{ detail: DocumentDetail }>;
  /** Side panels only: the component renders its own card (and nothing when it has nothing to show). */
  bare?: boolean;
}

const panels = new Map<string, DocumentPanel>();
const listeners = new Set<() => void>();
let snapshot: readonly DocumentPanel[] = [];

/** Registers (or replaces, by id) a panel. Call at module load, e.g. from a module's `routes.ts`. */
export function registerDocumentPanel(panel: DocumentPanel) {
  panels.set(panel.id, panel);
  snapshot = [...panels.values()].sort((a, b) => a.order - b.order || a.id.localeCompare(b.id));
  listeners.forEach((l) => l());
}

/** Every registered panel, sorted (a stable array between registrations, for useSyncExternalStore). */
export const allDocumentPanels = () => snapshot;

export function documentPanels(area: DocumentPanel['area']): DocumentPanel[] {
  return snapshot.filter((p) => p.area === area);
}

export function subscribePanels(l: () => void) {
  listeners.add(l);
  return () => { listeners.delete(l); };
}

/** What the reader-language provider (M06) tells the document page: the language to show, which pills are live and the notice to show. */
export interface ReaderLanguageState {
  lang: 'en' | 'ar';
  available: readonly string[];
  masterLanguage: 'en' | 'ar';
  /** Clauses whose translation lags the master (banner B mode): they get an "Updated in {master} — view" link. */
  outdatedKeys: ReadonlySet<string>;
  notice: ReactNode;
}
export type ReaderLanguageHook = (detail: DocumentDetail, requested: 'en' | 'ar' | null) => ReaderLanguageState | null;

const noReaderLanguage: ReaderLanguageHook = () => null;
let readerLanguageHook: ReaderLanguageHook = noReaderLanguage;

/** Registers the reader-language provider (one per app, at module load, before the first render: it is called as a hook). */
export function registerReaderLanguage(hook: ReaderLanguageHook) { readerLanguageHook = hook; }

/** The registered provider (a no-op returning null when no module provides one). */
export const useReaderLanguageSlot: ReaderLanguageHook = (detail, requested) => readerLanguageHook(detail, requested);

let outdatedLink: ComponentType<{ masterText: string; master: 'en' | 'ar' }> | null = null;
/** The per-clause "Updated in {master} — view" component of the reader-language provider. */
export function registerOutdatedClauseLink(c: ComponentType<{ masterText: string; master: 'en' | 'ar' }>) { outdatedLink = c; }
export const outdatedClauseLink = () => outdatedLink;
