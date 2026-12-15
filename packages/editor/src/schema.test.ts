import { Editor, getSchema } from '@tiptap/core';
import { afterEach, describe, expect, it } from 'vitest';
import { duplicateKeys, project, type JsonNode } from './numbering';
import { epmsExtensions } from './schema';

const doc: JsonNode = {
  type: 'doc',
  content: [
    {
      type: 'section',
      attrs: { key: 'purpose', mandatory: true, stableKey: 's1' },
      content: [
        { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Purpose' }] },
        { type: 'clause', attrs: { stableKey: 'c1' }, content: [{ type: 'text', text: 'Protect data.' }, { type: 'footnote', attrs: { text: 'See PRC-IS-0007' } }] },
      ],
    },
    {
      type: 'section',
      attrs: { key: 'statements', mandatory: false, stableKey: 's2' },
      content: [
        { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Statements' }] },
        { type: 'clause', attrs: { stableKey: 'c2' }, content: [{ type: 'text', text: 'Use MFA', marks: [{ type: 'comment', attrs: { threadId: 't1' } }] }] },
        { type: 'clause', attrs: { stableKey: 'c3', aiSuggested: true }, content: [{ type: 'text', text: 'يجب الإبلاغ خلال ساعة' }] },
      ],
    },
  ],
};

let editors: Editor[] = [];
const make = (blocked?: (k: string[]) => void) => {
  const e = new Editor({ extensions: epmsExtensions({ guards: { onBlocked: blocked } }), content: structuredClone(doc) });
  editors.push(e);
  return e;
};
afterEach(() => {
  editors.forEach((e) => e.destroy());
  editors = [];
});

describe('content schema', () => {
  it('loads the stored JSON losslessly', () => {
    const e = make();
    const out = e.getJSON() as JsonNode;
    expect(project(out).map((r) => `${r.number}:${r.key}`)).toEqual(['1:s1', '1.1:c1', '2:s2', '2.1:c2', '2.2:c3']);
    expect(JSON.stringify(out)).toContain('"threadId":"t1"');
    expect(JSON.stringify(out)).toContain('"aiSuggested":true');
    expect(JSON.stringify(out)).toContain('See PRC-IS-0007');
  });

  it('works headless (collaboration server) with the same schema', () => {
    const s = getSchema(epmsExtensions({ collaboration: true, interactive: false }));
    expect(s.topNodeType.name).toBe('doc');
    expect(() => s.nodeFromJSON(doc)).not.toThrow();
  });

  it('gives a split clause a fresh key and the original keeps its own', () => {
    const e = make();
    let pos = -1;
    e.state.doc.descendants((n, p) => {
      if (n.attrs.stableKey === 'c2') pos = p;
    });
    e.commands.setTextSelection(pos + 4); // inside "Use MFA"
    e.commands.splitBlock();
    const out = e.getJSON() as JsonNode;
    expect(duplicateKeys(out)).toEqual([]);
    const rows = project(out).filter((r) => r.section === 'statements' && !r.heading);
    expect(rows).toHaveLength(3);
    expect(rows[0]).toMatchObject({ key: 'c2', number: '2.1', text: 'Use' });
    expect(rows[1]!.key).not.toBe('c2');
    expect(rows[1]!.number).toBe('2.2');
  });

  it('Enter at the end of a clause starts the next numbered clause, without the AI flag', () => {
    const e = make();
    let end = -1;
    e.state.doc.descendants((n, p) => {
      if (n.attrs.stableKey === 'c3') end = p + n.nodeSize - 1;
    });
    e.commands.setTextSelection(end);
    e.commands.keyboardShortcut('Enter');
    const out = e.getJSON() as JsonNode;
    const rows = project(out).filter((r) => r.section === 'statements' && !r.heading);
    expect(rows.map((r) => r.number)).toEqual(['2.1', '2.2', '2.3']);
    expect(rows[1]!.key).toBe('c3');
    expect(rows[2]!.key).not.toBe('c3');
    const added = out.content![1]!.content![3]!;
    expect(added.type).toBe('clause');
    expect(added.attrs?.aiSuggested).toBe(false);
  });

  it('tables take rows, columns, a header row toggle and column widths (G-M04-3)', () => {
    const e = make();
    let end = -1;
    e.state.doc.descendants((n, p) => { if (n.attrs.stableKey === 'c3') end = p + n.nodeSize; });
    e.commands.insertContentAt(end, { type: 'table', content: [1, 2].map(() => ({ type: 'tableRow', content: [1, 2].map(() => ({ type: 'tableCell', content: [{ type: 'paragraph' }] })) })) });
    let cell = -1;
    e.state.doc.descendants((n, p) => { if (cell < 0 && n.type.name === 'tableCell') cell = p + 2; });
    e.commands.setTextSelection(cell);
    const shape = () => {
      const t = JSON.stringify(e.getJSON());
      const table = (e.getJSON().content ?? []).flatMap((s) => s.content ?? []).find((n) => n.type === 'table')!;
      return { rows: table.content!.length, cols: table.content![0]!.content!.length, header: table.content![0]!.content![0]!.type === 'tableHeader', t };
    };
    expect(shape()).toMatchObject({ rows: 2, cols: 2, header: false });
    expect(e.commands.addRowAfter()).toBe(true);
    expect(e.commands.addColumnAfter()).toBe(true);
    expect(shape()).toMatchObject({ rows: 3, cols: 3 });
    expect(e.commands.toggleHeaderRow()).toBe(true);
    expect(shape().header).toBe(true);
    expect(e.commands.deleteColumn()).toBe(true);
    expect(e.commands.deleteRow()).toBe(true);
    expect(shape()).toMatchObject({ rows: 2, cols: 2 });
    // Column widths live on the cells (what the resize handle writes) and survive a JSON round trip.
    expect(e.schema.nodes.tableCell!.spec.attrs).toHaveProperty('colwidth');
  });

  it('repairs duplicate and missing keys in pasted content', () => {
    const e = make();
    e.commands.insertContentAt(e.state.doc.content.size - 2, { type: 'clause', attrs: { stableKey: 'c1' }, content: [{ type: 'text', text: 'Copy' }] });
    e.commands.insertContentAt(e.state.doc.content.size - 2, { type: 'clause', content: [{ type: 'text', text: 'New' }] });
    const out = e.getJSON() as JsonNode;
    expect(duplicateKeys(out)).toEqual([]);
    expect(project(out).find((r) => r.key === 'c1')!.text).toBe('Protect data.');
    expect(project(out).filter((r) => !r.heading)).toHaveLength(5);
  });

  it('blocks removing a mandatory section and allows optional ones', () => {
    const blocked: string[][] = [];
    const e = make((k) => blocked.push(k));
    const first = e.state.doc.child(0);
    e.view.dispatch(e.state.tr.delete(0, first.nodeSize));
    expect(blocked).toEqual([['purpose']]);
    expect(e.state.doc.childCount).toBe(2);
    const second = e.state.doc.child(1);
    e.view.dispatch(e.state.tr.delete(first.nodeSize, first.nodeSize + second.nodeSize));
    expect(e.state.doc.childCount).toBe(1);
  });

  it('keeps locked template headings read-only and sends typed text to the clause (FS-M04-3)', () => {
    const e = make();
    // End of the mandatory "Purpose" heading: section open (1) + heading open (1) + text.
    const end = 2 + 'Purpose'.length;
    e.view.dispatch(e.state.tr.insertText('It applies', end));
    expect(e.state.doc.child(0).firstChild!.textContent).toBe('Purpose');
    const typed = e.view.someProp('handleTextInput', (f) => f(e.view, end, end, 'X', () => e.state.tr));
    expect(typed).toBe(true);
    expect(e.state.doc.child(0).firstChild!.textContent).toBe('Purpose');
    expect(e.state.doc.child(0).child(1).textContent.startsWith('XProtect data.')).toBe(true);
    // Optional section headings stay editable.
    const optEnd = e.state.doc.child(0).nodeSize + 2 + 'Statements'.length;
    e.view.dispatch(e.state.tr.insertText(' and rules', optEnd));
    expect(e.state.doc.child(1).firstChild!.textContent).toBe('Statements and rules');
  });

  it('creates a clause for text typed after a locked heading in an empty section', () => {
    const e = new Editor({ extensions: epmsExtensions(), content: { type: 'doc', content: [
      { type: 'section', attrs: { key: 'scope', mandatory: true, stableKey: 's9' }, content: [{ type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Scope' }] }] },
    ] } });
    editors.push(e);
    const end = 2 + 'Scope'.length;
    e.view.someProp('handleTextInput', (f) => f(e.view, end, end, 'A', () => e.state.tr));
    const section = e.state.doc.child(0);
    expect(section.firstChild!.textContent).toBe('Scope');
    expect(section.childCount).toBe(2);
    expect(section.child(1).type.name).toBe('clause');
    expect(section.child(1).textContent).toBe('A');
  });

  it('shows numbers as decorations, not content', () => {
    const e = make();
    const nums = [...e.view.dom.querySelectorAll('.epms-number')].map((x) => x.textContent);
    expect(nums).toEqual(['1.', '1.1', '2.', '2.1', '2.2']);
    expect(e.getText()).not.toContain('1.1');
  });
});
