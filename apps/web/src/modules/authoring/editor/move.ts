import { Extension } from '@tiptap/core';
import { Plugin, PluginKey, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';

/**
 * Moves the clause holding the caret one place up or down inside its section (AUT-03). The node itself moves, so its stable key
 * goes with it and only the displayed numbers change. Never crosses the section heading or the section boundary.
 */
export function moveClause(state: EditorState, dir: -1 | 1, dispatch?: (tr: Transaction) => void): boolean {
  const { $from } = state.selection;
  let depth = $from.depth;
  while (depth > 0 && $from.node(depth).type.name !== 'clause') depth--;
  if (depth < 2 || $from.node(depth - 1).type.name !== 'section') return false;
  const section = $from.node(depth - 1);
  const index = $from.index(depth - 1);
  const target = index + dir;
  if (target < 1 || target >= section.childCount || section.child(target).type.name !== 'clause') return false;
  if (!dispatch) return true;

  const clause = $from.node(depth);
  const start = $from.before(depth);
  const offset = state.selection.from - start;
  const neighbour = section.child(target);
  const tr = state.tr.delete(start, start + clause.nodeSize);
  const insertAt = dir === -1 ? start - neighbour.nodeSize : start + neighbour.nodeSize;
  tr.insert(insertAt, clause);
  tr.setSelection(TextSelection.create(tr.doc, insertAt + offset)).scrollIntoView();
  dispatch(tr);
  return true;
}

export const canMoveClause = (state: EditorState, dir: -1 | 1) => moveClause(state, dir);

/** Alt+↑ / Alt+↓ move the current clause. */
export const ClauseMove = Extension.create({
  name: 'epmsClauseMove',
  addKeyboardShortcuts() {
    return {
      'Alt-ArrowUp': () => moveClause(this.editor.state, -1, (tr) => this.editor.view.dispatch(tr)),
      'Alt-ArrowDown': () => moveClause(this.editor.state, 1, (tr) => this.editor.view.dispatch(tr)),
    };
  },
});

/** Where a clause (by stable key) sits: its position and node, inside a section. */
function findClause(state: EditorState, key: string): { pos: number; size: number } | null {
  let found: { pos: number; size: number } | null = null;
  state.doc.forEach((section, offset) => {
    if (found || section.type.name !== 'section') return;
    section.forEach((child, childOffset) => {
      if (!found && child.type.name === 'clause' && child.attrs.stableKey === key) found = { pos: offset + 1 + childOffset, size: child.nodeSize };
    });
  });
  return found;
}

/**
 * Drag and drop of a clause (G-M04-4, AUT-03): the clause `key` moves before or after the clause `targetKey`, in the same or another
 * section. The node moves whole, so its stable key, marks and comments go with it; only the shown numbers change. Null when nothing moves.
 */
export function moveClauseTo(state: EditorState, key: string, targetKey: string, after: boolean): Transaction | null {
  if (key === targetKey) return null;
  const from = findClause(state, key);
  const to = findClause(state, targetKey);
  if (!from || !to) return null;
  const node = state.doc.nodeAt(from.pos)!;
  const insertAt = after ? to.pos + to.size : to.pos;
  if (insertAt === from.pos || insertAt === from.pos + from.size) return null; // already there
  const tr = state.tr.delete(from.pos, from.pos + from.size);
  const mapped = tr.mapping.map(insertAt);
  tr.insert(mapped, node);
  tr.setSelection(TextSelection.create(tr.doc, Math.min(mapped + 1, tr.doc.content.size))).scrollIntoView();
  return tr;
}

export const CLAUSE_DRAG_TYPE = 'application/x-epms-clause';
const clauseDragKey = new PluginKey('epmsClauseDrag');

/** The clause number is the drag handle; dropping on another clause puts it before (upper half) or after (lower half) that clause. */
export const ClauseDrag = Extension.create({
  name: 'epmsClauseDrag',
  addProseMirrorPlugins() {
    return [new Plugin({
      key: clauseDragKey,
      props: {
        handleDOMEvents: {
          dragstart: (view, event) => {
            const handle = (event.target as HTMLElement | null)?.closest?.('.epms-number');
            const clause = handle?.closest('[data-key]');
            if (!handle || !clause || !view.editable || clause.tagName === 'SECTION') return false;
            event.dataTransfer?.setData(CLAUSE_DRAG_TYPE, clause.getAttribute('data-key')!);
            if (event.dataTransfer) event.dataTransfer.effectAllowed = 'move';
            return true;
          },
        },
        handleDrop: (view, event) => {
          const key = event.dataTransfer?.getData(CLAUSE_DRAG_TYPE);
          if (!key) return false;
          event.preventDefault();
          const target = (event.target as HTMLElement | null)?.closest?.('[data-key]');
          const targetKey = target?.getAttribute('data-key');
          if (!target || !targetKey) return true;
          const r = target.getBoundingClientRect();
          const tr = moveClauseTo(view.state, key, targetKey, event.clientY > r.top + r.height / 2);
          if (tr) view.dispatch(tr);
          return true;
        },
      },
    })];
  },
});
