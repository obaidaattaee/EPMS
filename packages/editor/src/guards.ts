import { Plugin, PluginKey, type Transaction } from '@tiptap/pm/state';
import type { Node as PmNode } from '@tiptap/pm/model';

export interface GuardOptions {
  /** Called with the mandatory section keys a blocked change tried to remove (UI shows a toast). */
  onBlocked: (keys: string[]) => void;
}

export const guardsKey = new PluginKey('epmsGuards');

function mandatoryKeys(doc: PmNode): string[] {
  const keys: string[] = [];
  doc.forEach((n) => {
    if (n.type.name === 'section' && n.attrs.mandatory && n.attrs.key) keys.push(n.attrs.key as string);
  });
  return keys;
}

/** A template's mandatory sections can't be deleted (AUT-01); remote (collaboration) changes are never filtered. */
export function contentGuards(o: Partial<GuardOptions> = {}): Plugin {
  return new Plugin({
    key: guardsKey,
    filterTransaction(tr: Transaction, state) {
      if (!tr.docChanged || tr.getMeta('y-sync$') || tr.getMeta('epmsForce')) return true;
      const before = mandatoryKeys(state.doc);
      if (before.length === 0) return true;
      const after = new Set(mandatoryKeys(tr.doc));
      const removed = before.filter((k) => !after.has(k));
      if (removed.length === 0) return true;
      o.onBlocked?.(removed);
      return false;
    },
  });
}
