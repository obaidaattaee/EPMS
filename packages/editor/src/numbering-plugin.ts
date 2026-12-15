import { Plugin, PluginKey } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';
import type { Node as PmNode } from '@tiptap/pm/model';

export const numberingKey = new PluginKey<DecorationSet>('epmsNumbering');

/** Same rule as numbering.ts: section n, clause n.m among the clauses directly in the section. Shown as widgets, never stored. */
export function numberDecorations(doc: PmNode): DecorationSet {
  const decos: Decoration[] = [];
  let n = 0;
  doc.forEach((section, offset) => {
    if (section.type.name !== 'section') return;
    n++;
    let m = 0;
    section.forEach((child, childOffset) => {
      const pos = offset + 1 + childOffset;
      let label: string | null = null;
      if (child.type.name === 'heading' && childOffset === 0) label = `${n}.`;
      else if (child.type.name === 'clause') label = `${n}.${++m}`;
      if (!label) return;
      const text = label;
      decos.push(Decoration.node(pos, pos + child.nodeSize, { 'data-number': text }));
      decos.push(
        Decoration.widget(pos + 1, () => {
          const el = document.createElement('span');
          el.className = 'epms-number';
          el.contentEditable = 'false';
          el.setAttribute('aria-hidden', 'true');
          el.textContent = text;
          // A clause number is also its drag handle (the web editor moves the clause on drop, G-M04-4).
          if (child.type.name === 'clause') { el.draggable = true; el.dataset.dragHandle = 'clause'; }
          return el;
        }, { side: -1, key: `n-${text}`, ignoreSelection: true }),
      );
    });
  });
  return DecorationSet.create(doc, decos);
}

export function numberingPlugin(): Plugin {
  return new Plugin({
    key: numberingKey,
    state: {
      init: (_, state) => numberDecorations(state.doc),
      apply: (tr, old) => (tr.docChanged ? numberDecorations(tr.doc) : old),
    },
    props: { decorations: (state) => numberingKey.getState(state) },
  });
}
