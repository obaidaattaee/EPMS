import { Node, type AnyExtension } from '@tiptap/core';
import Superscript from '@tiptap/extension-superscript';
import StarterKit from '@tiptap/starter-kit';
import { Placeholder } from '@tiptap/extensions';
import { Footnote } from './schema';
import type { JsonNode } from './numbering';

/**
 * A one-paragraph rich-text model for translating a single clause or heading (G-M06-2): the inline marks and nodes of the policy
 * editor (bold, italic, underline, superscript, links, line breaks, footnotes) and nothing else, so a saved cell drops straight into
 * the clause's inline content.
 */
export const InlineDocument = Node.create({ name: 'doc', topNode: true, content: 'paragraph' });

export function inlineExtensions(placeholder?: string): AnyExtension[] {
  return [
    ...(placeholder ? [Placeholder.configure({ placeholder })] : []),
    StarterKit.configure({
      document: false, heading: false, blockquote: false, bulletList: false, orderedList: false, listItem: false, listKeymap: false,
      codeBlock: false, code: false, horizontalRule: false, strike: false, dropcursor: false, gapcursor: false, trailingNode: false,
      link: { openOnClick: false, autolink: true, protocols: ['https', 'http', 'mailto'] },
    }),
    InlineDocument,
    Footnote,
    Superscript,
  ];
}

const INLINE_MARKS = new Set(['bold', 'italic', 'underline', 'superscript', 'link']);

/** Inline content (a clause's `content`) → a one-paragraph document for the cell editor; unknown marks (comments) are dropped. */
export function inlineToDoc(content: JsonNode[] | null | undefined): JsonNode {
  const kept = (content ?? []).filter((n) => n.type === 'text' || n.type === 'hardBreak' || n.type === 'footnote').map((n) => {
    if (n.type !== 'text' || !n.marks) return n;
    const marks = n.marks.filter((m) => INLINE_MARKS.has(m.type));
    return marks.length ? { ...n, marks } : { type: 'text', text: n.text };
  });
  return { type: 'doc', content: [kept.length ? { type: 'paragraph', content: kept } : { type: 'paragraph' }] };
}

/** The cell editor's document → inline content to save. */
export function docToInline(doc: JsonNode): JsonNode[] {
  return doc.content?.[0]?.content ?? [];
}

/** Plain text of inline content (footnotes left out), to tell an empty cell from a filled one. */
export function inlineText(content: JsonNode[]): string {
  return content.map((n) => (n.type === 'text' ? n.text ?? '' : n.type === 'hardBreak' ? '\n' : '')).join('');
}
