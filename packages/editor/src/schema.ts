import { splitBlockAs } from '@tiptap/pm/commands';
import { Extension, Mark, Node, mergeAttributes, type AnyExtension } from '@tiptap/core';
import Image from '@tiptap/extension-image';
import Superscript from '@tiptap/extension-superscript';
import { TableKit } from '@tiptap/extension-table';
import StarterKit from '@tiptap/starter-kit';
import { contentGuards, type GuardOptions } from './guards';
import { numberingPlugin } from './numbering-plugin';
import { stableKeysPlugin } from './stable-keys';

/**
 * The structured content model (M04 §5.3): doc → section+; a section starts with its level-1 heading, followed by clauses and other
 * blocks. These extensions are shared by the web editor and the collaboration server (Y.Doc ↔ ProseMirror JSON), so they carry no
 * React or browser-only code.
 */
export const EpmsDocument = Node.create({ name: 'doc', topNode: true, content: 'section+' });

export const Section = Node.create({
  name: 'section',
  content: 'heading block*',
  defining: true,
  isolating: true,
  addAttributes() {
    return {
      key: { default: '', parseHTML: (el) => el.getAttribute('data-section') ?? '', renderHTML: (a) => ({ 'data-section': a.key }) },
      mandatory: { default: false, parseHTML: (el) => el.getAttribute('data-mandatory') === 'true', renderHTML: (a) => ({ 'data-mandatory': String(a.mandatory) }) },
      stableKey: { default: null, parseHTML: (el) => el.getAttribute('data-key'), renderHTML: (a) => (a.stableKey ? { 'data-key': a.stableKey } : {}) },
      guidanceEn: { default: null, rendered: false },
      guidanceAr: { default: null, rendered: false },
    };
  },
  parseHTML: () => [{ tag: 'section[data-section]' }],
  renderHTML: ({ HTMLAttributes }) => ['section', mergeAttributes(HTMLAttributes, { class: 'epms-section' }), 0],
});

export const Clause = Node.create({
  name: 'clause',
  group: 'block',
  content: 'inline*',
  addAttributes() {
    return {
      stableKey: { default: null, parseHTML: (el) => el.getAttribute('data-key'), renderHTML: (a) => (a.stableKey ? { 'data-key': a.stableKey } : {}) },
      dir: { default: 'auto', parseHTML: (el) => el.getAttribute('dir') ?? 'auto', renderHTML: (a) => ({ dir: a.dir ?? 'auto' }) },
      aiSuggested: { default: false, parseHTML: (el) => el.getAttribute('data-ai') === 'true', renderHTML: (a) => (a.aiSuggested ? { 'data-ai': 'true' } : {}) },
      aiInteractionId: { default: null, rendered: false },
    };
  },
  parseHTML: () => [{ tag: 'p[data-clause]' }],
  renderHTML: ({ HTMLAttributes }) => ['p', mergeAttributes(HTMLAttributes, { 'data-clause': '', class: 'epms-clause' }), 0],
  addKeyboardShortcuts() {
    return {
      // Enter in a clause starts the next clause (also at its end, where ProseMirror would fall back to a paragraph). The first
      // part keeps the stable key; the new clause gets a fresh one from the stable-key plugin and never inherits the AI flag.
      Enter: () => this.editor.commands.command(({ state, dispatch }) => {
        const { $from } = state.selection;
        if ($from.parent.type !== this.type) return false;
        return splitBlockAs(() => ({ type: this.type, attrs: { stableKey: null, dir: $from.parent.attrs.dir ?? 'auto', aiSuggested: false, aiInteractionId: null } }))(state, dispatch);
      }),
    };
  },
});

export const Callout = Node.create({
  name: 'callout',
  group: 'block',
  content: 'paragraph+',
  defining: true,
  addAttributes() {
    return { kind: { default: 'info', parseHTML: (el) => el.getAttribute('data-callout') ?? 'info', renderHTML: (a) => ({ 'data-callout': a.kind }) } };
  },
  parseHTML: () => [{ tag: 'div[data-callout]' }],
  renderHTML: ({ HTMLAttributes }) => ['div', mergeAttributes(HTMLAttributes, { class: 'epms-callout', role: 'note' }), 0],
});

export const Footnote = Node.create({
  name: 'footnote',
  group: 'inline',
  inline: true,
  atom: true,
  selectable: true,
  addAttributes() {
    return { text: { default: '', parseHTML: (el) => el.getAttribute('data-footnote') ?? '', renderHTML: (a) => ({ 'data-footnote': a.text, title: a.text }) } };
  },
  parseHTML: () => [{ tag: 'sup[data-footnote]' }],
  renderHTML: ({ HTMLAttributes }) => ['sup', mergeAttributes(HTMLAttributes, { class: 'epms-footnote' })],
  renderText: ({ node }) => ` [${String(node.attrs.text)}]`,
});

/** A comment anchor (AUT-05). Several threads may overlap; comments never reach exports or published content. */
export const CommentMark = Mark.create({
  name: 'comment',
  inclusive: false,
  excludes: '',
  addAttributes() {
    return { threadId: { default: null, parseHTML: (el) => el.getAttribute('data-thread'), renderHTML: (a) => ({ 'data-thread': a.threadId }) } };
  },
  parseHTML: () => [{ tag: 'span[data-thread]' }],
  renderHTML: ({ HTMLAttributes }) => ['span', mergeAttributes(HTMLAttributes, { class: 'epms-comment' }), 0],
});

/** Images are stored by file id (scanned uploads); the web editor resolves a fresh signed URL for display. */
export const EpmsImage = Image.extend({
  addAttributes() {
    return {
      ...this.parent?.(),
      fileId: { default: null, parseHTML: (el) => el.getAttribute('data-file'), renderHTML: (a) => (a.fileId ? { 'data-file': a.fileId } : {}) },
      altEn: { default: '', rendered: false },
      altAr: { default: '', rendered: false },
    };
  },
});

export interface EpmsExtensionOptions {
  /** Collaboration replaces the local undo history with the Yjs one. */
  collaboration?: boolean;
  /** Browser-only behaviour (numbering widgets, guards). Off on the collaboration server. */
  interactive?: boolean;
  guards?: Partial<GuardOptions>;
}

export const ContentPlugins = Extension.create<{ interactive: boolean; guards: Partial<GuardOptions> }>({
  name: 'epmsContentPlugins',
  addOptions: () => ({ interactive: true, guards: {} }),
  addProseMirrorPlugins() {
    const plugins = [stableKeysPlugin()];
    if (this.options.interactive) plugins.push(numberingPlugin(), contentGuards(this.options.guards));
    return plugins;
  },
});

export function epmsExtensions(o: EpmsExtensionOptions = {}): AnyExtension[] {
  return [
    StarterKit.configure({
      document: false,
      codeBlock: false,
      code: false,
      heading: { levels: [1, 2, 3] },
      link: { openOnClick: false, autolink: true, protocols: ['https', 'http', 'mailto'] },
      undoRedo: o.collaboration ? false : {},
      trailingNode: false,
    }),
    EpmsDocument,
    Section,
    Clause,
    Callout,
    Footnote,
    CommentMark,
    Superscript,
    EpmsImage.configure({ inline: false, allowBase64: false }),
    // Column widths can be dragged in the editor (G-M04-3); widths are kept in the cells' colwidth attribute.
    TableKit.configure({ table: { resizable: o.interactive ?? true, lastColumnResizable: false } }),
    ContentPlugins.configure({ interactive: o.interactive ?? true, guards: o.guards ?? {} }),
  ];
}
