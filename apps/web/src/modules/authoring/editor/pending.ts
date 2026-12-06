import { Extension, type Editor } from '@tiptap/core';
import { Plugin, PluginKey, type EditorState } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';

interface Range { from: number; to: number }
type Meta = { set: Range } | { clear: true };

export const pendingKey = new PluginKey<Range | null>('epmsPendingComment');

/**
 * The text a comment is being written about, highlighted while the comment is drafted. It lives only in this browser (a decoration
 * mapped through every change, local or remote), so an abandoned draft never ends up in the shared document.
 */
export const PendingComment = Extension.create({
  name: 'epmsPendingComment',
  addProseMirrorPlugins() {
    return [
      new Plugin<Range | null>({
        key: pendingKey,
        state: {
          init: () => null,
          apply(tr, value) {
            const meta = tr.getMeta(pendingKey) as Meta | undefined;
            if (meta) return 'clear' in meta ? null : meta.set;
            if (!value || !tr.docChanged) return value;
            const from = tr.mapping.map(value.from, 1), to = tr.mapping.map(value.to, -1);
            return from < to ? { from, to } : null;
          },
        },
        props: {
          decorations(state) {
            const r = pendingKey.getState(state);
            return r ? DecorationSet.create(state.doc, [Decoration.inline(r.from, r.to, { class: 'epms-comment epms-comment-pending' })]) : null;
          },
        },
      }),
    ];
  },
});

export const getPending = (state: EditorState) => pendingKey.getState(state) ?? null;
export const setPending = (ed: Editor, range: Range | null) =>
  ed.view.dispatch(ed.state.tr.setMeta(pendingKey, (range ? { set: range } : { clear: true }) satisfies Meta).setMeta('addToHistory', false));
