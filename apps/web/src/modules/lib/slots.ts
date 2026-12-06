import type { ComponentType } from 'react';
import type { Rule } from '@epms/permissions';
import type { DocumentDetail } from './types';

/**
 * Document page slot registry (M03 frontend contract, used by M04–M22).
 * A panel renders as an extra tab (`area: 'tab'`), in the side column (`area: 'side'`) or as a header action button (`area: 'action'`), ordered by `order`.
 * `permission` hides the panel when the reader lacks it (the API still enforces access on its own data).
 */
export interface DocumentPanel {
  id: string;
  area: 'side' | 'tab' | 'action';
  order: number;
  /** i18n key of the tab label or side card title. */
  labelKey: string;
  permission?: Rule;
  /** Feature flag that must be on (flags from /me). */
  flag?: string;
  component: ComponentType<{ detail: DocumentDetail }>;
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
