import { describe, expect, it } from 'vitest';
import { Editor } from '@tiptap/core';
import { docToInline, inlineExtensions, inlineText, inlineToDoc } from './inline';
import type { JsonNode } from './numbering';

describe('inline cell model (G-M06-2)', () => {
  const content: JsonNode[] = [
    { type: 'text', text: 'يجب ', marks: [{ type: 'bold' }] },
    { type: 'text', text: 'الالتزام', marks: [{ type: 'link', attrs: { href: 'https://intranet.example/p' } }] },
    { type: 'footnote', attrs: { text: 'انظر الملحق' } },
  ];

  it('round-trips bold, links and footnotes through the cell editor', () => {
    const ed = new Editor({ extensions: inlineExtensions(), content: inlineToDoc(content) });
    const out = docToInline(ed.getJSON() as JsonNode);
    expect(out[0]).toMatchObject({ type: 'text', text: 'يجب ', marks: [{ type: 'bold' }] });
    expect(out[1]).toMatchObject({ type: 'text', text: 'الالتزام', marks: [{ type: 'link', attrs: { href: 'https://intranet.example/p' } }] });
    expect(out[2]).toMatchObject({ type: 'footnote', attrs: { text: 'انظر الملحق' } });
    ed.destroy();
  });

  it('drops comment marks and block nodes, and reads plain text', () => {
    const doc = inlineToDoc([{ type: 'text', text: 'x', marks: [{ type: 'comment', attrs: { threadId: 't' } }] }, { type: 'image' }]);
    expect(doc).toEqual({ type: 'doc', content: [{ type: 'paragraph', content: [{ type: 'text', text: 'x' }] }] });
    expect(inlineToDoc([])).toEqual({ type: 'doc', content: [{ type: 'paragraph' }] });
    expect(inlineText(content)).toBe('يجب الالتزام');
  });
});
