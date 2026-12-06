import { Extension } from '@tiptap/core';
import { TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';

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
