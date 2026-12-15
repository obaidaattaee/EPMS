import { useMemo, useSyncExternalStore, type ComponentType } from 'react';
import type { Editor } from '@tiptap/react';
import type { Rule } from '@epms/permissions';
import { useSession } from '../../lib/session';
import type { EditorView } from './types';

/**
 * Editor slot registry (M04 frontend contract, used by M05/M06/M08/M15/M22).
 * - `side`: an extra tab in the editor's side column (Comments, Files and Details are built in); M15 replaces `mapping`.
 * - `action`: a button in the editor header next to Preview / Export (M06 Translation, M08 Submit).
 * - `toolbar`: a control at the end of the formatting toolbar, shown while editing (G-M04-9; M22 "Ask AI" / rewrite). It gets the live editor.
 * `permission` and `flag` hide the panel; the API still checks access to its own data.
 */
/** Window event the editor fires when its content was saved (detail: { at: Date }); panels refresh derived data on it. */
export const DRAFT_SAVED_EVENT = 'epms:draft-saved';

export interface EditorPanelProps { view: EditorView; editor: Editor | null }
export interface EditorPanel {
  id: string;
  area: 'side' | 'action' | 'toolbar';
  order: number;
  /** i18n key of the tab label (side) or button label (action, toolbar). */
  labelKey: string;
  permission?: Rule;
  flag?: string;
  component: ComponentType<EditorPanelProps>;
}

const panels = new Map<string, EditorPanel>();
const listeners = new Set<() => void>();
let snapshot: readonly EditorPanel[] = [];

/** Registers (or replaces, by id) an editor panel. Call at module load, e.g. from a module's `routes.ts`. */
export function registerEditorPanel(panel: EditorPanel) {
  panels.set(panel.id, panel);
  snapshot = [...panels.values()].sort((a, b) => a.order - b.order || a.id.localeCompare(b.id));
  listeners.forEach((l) => l());
}

const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };
const all = () => snapshot;

/** The panels of an area the current user may see. */
export function useEditorPanels(area: EditorPanel['area']) {
  const { can, flags } = useSession();
  const list = useSyncExternalStore(subscribe, all);
  return useMemo(() => list.filter((p) => p.area === area && (!p.flag || flags[p.flag]) && (!p.permission || can(p.permission))), [list, area, can, flags]);
}
