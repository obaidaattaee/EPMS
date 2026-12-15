import { Extension } from '@tiptap/core';
import { Plugin, PluginKey } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';
import type { Node as PmNode } from '@tiptap/pm/model';

/** Current UI strings and handlers; read on every render so a language switch needs no editor rebuild. */
export interface ChromeContext {
  lang: 'en' | 'ar';
  editable: boolean;
  labels: { aiEyebrow: string; aiNeeds: string; accept: string; reject: string; regenerate: string; regenerateSoon: string; locked: string; guidance: string };
  onAiDecision: (stableKey: string, decision: 'accepted' | 'rejected') => void;
  /** Chip text per stable key for clauses changed in this version ("Changed by Noura · 2 Dec 2026, 10:04"), G-M05-2. */
  changed?: Record<string, string>;
}

/** The "Changed by {name} · {time}" chip text per clause key (G-M05-2). */
export function changedChips(
  changes: { stableKey: string; changedBy: { nameEn: string; nameAr: string | null } | null; changedAt: string }[] | undefined,
  label: (name: string, at: string) => string, name: (en: string, ar: string | null) => string, at: (iso: string) => string,
): Record<string, string> {
  const out: Record<string, string> = {};
  for (const c of changes ?? []) if (c.changedBy) out[c.stableKey] = label(name(c.changedBy.nameEn, c.changedBy.nameAr), at(c.changedAt));
  return out;
}

export const chromeKey = new PluginKey<DecorationSet>('epmsChrome');

const el = <K extends keyof HTMLElementTagNameMap>(tag: K, cls?: string, text?: string) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined) e.textContent = text;
  return e;
};

const isEmptySection = (section: PmNode) => {
  let text = '';
  section.forEach((c, _o, i) => { if (i > 0) text += c.textContent; });
  return text.trim().length === 0;
};

function build(doc: PmNode, ctx: ChromeContext): DecorationSet {
  const decos: Decoration[] = [];
  doc.forEach((section, offset) => {
    if (section.type.name !== 'section') return;
    const heading = section.firstChild;
    const headingPos = offset + 1;
    if (section.attrs.mandatory && heading) {
      decos.push(Decoration.widget(headingPos + heading.nodeSize - 1, () => {
        const s = el('span', 'epms-lock');
        s.setAttribute('role', 'img');
        s.setAttribute('aria-label', ctx.labels.locked);
        s.title = ctx.labels.locked;
        s.contentEditable = 'false';
        return s;
      }, { side: 1, key: `lock-${section.attrs.stableKey as string}-${ctx.labels.locked}`, ignoreSelection: true }));
    }
    const guidance = (ctx.lang === 'ar' ? section.attrs.guidanceAr ?? section.attrs.guidanceEn : section.attrs.guidanceEn ?? section.attrs.guidanceAr) as string | null;
    if (guidance && heading && isEmptySection(section)) {
      decos.push(Decoration.widget(headingPos + heading.nodeSize, () => {
        const box = el('div', 'callout epms-guidance');
        box.contentEditable = 'false';
        box.setAttribute('role', 'note');
        box.append(el('b', undefined, `${ctx.labels.guidance} `), el('span', undefined, guidance));
        box.setAttribute('dir', 'auto');
        return box;
      }, { side: -1, key: `guide-${section.attrs.stableKey as string}-${ctx.lang}`, ignoreSelection: true }));
    }
    section.forEach((child, childOffset) => {
      const chip = child.type.name === 'clause' ? ctx.changed?.[child.attrs.stableKey as string] : undefined;
      if (chip) {
        const end = headingPos + childOffset + child.nodeSize - 1;
        decos.push(Decoration.widget(end, () => {
          const s = el('span', 'epms-changed', chip);
          s.contentEditable = 'false';
          s.setAttribute('data-testid', 'clause-changed');
          return s;
        }, { side: 1, key: `chg-${child.attrs.stableKey as string}-${chip}`, ignoreSelection: true }));
      }
      if (child.type.name !== 'clause' || !child.attrs.aiSuggested) return;
      const pos = headingPos + childOffset;
      const key = child.attrs.stableKey as string;
      decos.push(Decoration.node(pos, pos + child.nodeSize, { class: 'epms-ai' }));
      decos.push(Decoration.widget(pos, () => {
        const bar = el('div', 'epms-ai-bar');
        bar.contentEditable = 'false';
        bar.setAttribute('data-ai-for', key);
        const label = el('span', 'ai-label', ctx.labels.aiEyebrow);
        bar.append(label, el('span', 'text-[11.5px] muted', ctx.labels.aiNeeds));
        if (ctx.editable) {
          const actions = el('span', 'epms-ai-actions');
          const btn = (text: string, cls: string, onClick?: () => void, disabledTitle?: string) => {
            const b = el('button', `btn btn-sm ${cls}`, text);
            b.type = 'button';
            if (onClick) b.addEventListener('mousedown', (e) => { e.preventDefault(); onClick(); });
            if (disabledTitle) { b.disabled = true; b.title = disabledTitle; }
            return b;
          };
          actions.append(
            btn(ctx.labels.accept, 'btn-success', () => ctx.onAiDecision(key, 'accepted')),
            btn(ctx.labels.reject, 'btn-ghost', () => ctx.onAiDecision(key, 'rejected')),
            btn(ctx.labels.regenerate, 'btn-ghost', undefined, ctx.labels.regenerateSoon),
          );
          bar.append(actions);
        }
        return bar;
      }, { side: -1, key: `ai-${key}-${ctx.lang}-${ctx.editable}`, ignoreSelection: true, stopEvent: () => true }));
    });
  });
  return DecorationSet.create(doc, decos);
}

/** Editor chrome drawn as decorations (never stored): AI suggestion bars, mandatory-section locks and template guidance. */
export const EditorChrome = Extension.create<{ context: () => ChromeContext }>({
  name: 'epmsChrome',
  addOptions: () => ({ context: () => { throw new Error('EditorChrome needs a context'); } }),
  addProseMirrorPlugins() {
    const get = this.options.context;
    return [new Plugin<DecorationSet>({
      key: chromeKey,
      state: {
        init: (_, state) => build(state.doc, get()),
        apply: (tr, old) => (tr.docChanged || tr.getMeta(chromeKey) ? build(tr.doc, get()) : old),
      },
      props: { decorations: (state) => chromeKey.getState(state) },
    })];
  },
});
