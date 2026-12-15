import { Plugin, PluginKey, TextSelection, type Transaction } from '@tiptap/pm/state';
import type { Node as PmNode } from '@tiptap/pm/model';
import type { EditorView } from '@tiptap/pm/view';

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

/** Heading text of each mandatory section, by section key (template headings are locked, FS-M04-3). */
function lockedHeadings(doc: PmNode): Map<string, string> {
  const out = new Map<string, string>();
  doc.forEach((n) => {
    if (n.type.name === 'section' && n.attrs.mandatory && n.attrs.key && n.firstChild?.type.name === 'heading')
      out.set(n.attrs.key as string, n.firstChild.textContent);
  });
  return out;
}

/** True when the position sits inside the heading of a mandatory (template) section. */
export function inLockedHeading(doc: PmNode, pos: number): boolean {
  const $p = doc.resolve(pos);
  return $p.depth >= 2 && $p.parent.type.name === 'heading' && $p.node($p.depth - 1).type.name === 'section' && !!$p.node($p.depth - 1).attrs.mandatory;
}

/**
 * Typing in a locked heading (e.g. with the caret just after "2. Scope") goes to the start of the section's first block instead; a clause
 * is created when the section has none.
 */
function redirectTyping(view: EditorView, from: number, to: number, text: string): boolean {
  const { state } = view;
  if (!inLockedHeading(state.doc, from) || !inLockedHeading(state.doc, to)) return false;
  const $from = state.doc.resolve(from);
  const afterHeading = $from.after($from.depth);
  const next = state.doc.resolve(afterHeading).nodeAfter;
  const tr = state.tr;
  if (next && next.isTextblock) {
    tr.insertText(text, afterHeading + 1);
    tr.setSelection(TextSelection.create(tr.doc, afterHeading + 1 + text.length));
  } else {
    const clause = state.schema.nodes.clause;
    if (!clause) return false;
    tr.insert(afterHeading, clause.create(null, state.schema.text(text)));
    tr.setSelection(TextSelection.create(tr.doc, afterHeading + 1 + text.length));
  }
  view.dispatch(tr.scrollIntoView());
  return true;
}

/**
 * A template's mandatory sections can't be deleted and their headings can't be edited (AUT-01, FS-M04-3); remote (collaboration) changes
 * are never filtered.
 */
export function contentGuards(o: Partial<GuardOptions> = {}): Plugin {
  return new Plugin({
    key: guardsKey,
    props: { handleTextInput: redirectTyping },
    filterTransaction(tr: Transaction, state) {
      if (!tr.docChanged || tr.getMeta('y-sync$') || tr.getMeta('epmsForce')) return true;
      const before = mandatoryKeys(state.doc);
      if (before.length === 0) return true;
      const after = new Set(mandatoryKeys(tr.doc));
      const removed = before.filter((k) => !after.has(k));
      if (removed.length > 0) {
        o.onBlocked?.(removed);
        return false;
      }
      const was = lockedHeadings(state.doc);
      for (const [key, text] of lockedHeadings(tr.doc)) if (was.has(key) && was.get(key) !== text) return false;
      return true;
    },
  });
}
