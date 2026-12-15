import { describe, expect, it } from 'vitest';
import { Editor } from '@tiptap/core';
import { epmsExtensions, project, type JsonNode } from '@epms/editor';
import { canMoveClause, moveClause, moveClauseTo } from './editor/move';
import { structureImportedHtml } from './editor/convert';
import { fileSize, mentionParts, readingMinutes } from './lib';

describe('convert to editable', () => {
  it('turns Word headings into sections and paragraphs into clauses, keeping lists and tables', () => {
    const html = structureImportedHtml('<p>Intro text</p><h1>Purpose</h1><p>Protect data.</p><ul><li>Laptops</li></ul><h2>Scope</h2><p></p><table><tr><td>A</td></tr></table><h3>Sub</h3>', 'Imported');
    const doc = new DOMParser().parseFromString(html, 'text/html').body;
    const sections = [...doc.querySelectorAll('section[data-section]')];
    expect(sections.map((s) => s.querySelector('h1')?.textContent)).toEqual(['Imported', 'Purpose', 'Scope']);
    expect(sections[0]!.querySelector('p[data-clause]')?.textContent).toBe('Intro text');
    expect(sections[1]!.querySelectorAll('p[data-clause]')).toHaveLength(1);
    expect(sections[1]!.querySelector('ul li')?.textContent).toBe('Laptops');
    expect(sections[2]!.querySelector('table')).not.toBeNull();
    expect(sections[2]!.querySelector('h2')?.textContent).toBe('Sub'); // h3 → sub-heading inside the section
    expect(sections[2]!.querySelectorAll('p[data-clause]')).toHaveLength(0); // empty paragraphs are dropped
  });

  it('always yields at least one section', () => {
    expect(structureImportedHtml('', 'Imported')).toContain('<h1>Imported</h1>');
  });
});

describe('mentions', () => {
  const noura = { id: '01a2419a-f2b9-7c9d-94fc-572419feed3d', nameEn: 'Noura Al-Harbi', nameAr: 'نورة الحربي', initials: 'NH', avatarColor: '#15803D' };
  it('splits @{id} tokens into people and text', () => {
    const parts = mentionParts(`Please check @{${noura.id.toUpperCase()}} today @{00000000-0000-0000-0000-000000000000}`, [noura]);
    expect(parts).toEqual([
      { text: 'Please check ' }, { id: noura.id, person: noura }, { text: ' today ' }, { id: '00000000-0000-0000-0000-000000000000', person: null },
    ]);
  });
  it('leaves plain text alone', () => expect(mentionParts('no mentions', [])).toEqual([{ text: 'no mentions' }]));
});

describe('helpers', () => {
  it('reading time uses 200 wpm in English and 180 in Arabic, at least a minute', () => {
    expect(readingMinutes(1284, 'en')).toBe(6);
    expect(readingMinutes(1284, 'ar')).toBe(7);
    expect(readingMinutes(10, 'en')).toBe(1);
  });
  it('formats sizes', () => {
    expect(fileSize(84 * 1024, 'en')).toBe('84 KB');
    expect(fileSize(1.2 * 1024 * 1024, 'en')).toBe('1.2 MB');
  });
});

describe('moving clauses', () => {
  const make = () => new Editor({
    extensions: epmsExtensions({}),
    content: {
      type: 'doc',
      content: [
        { type: 'section', attrs: { key: 'a', stableKey: 's1' }, content: [
          { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Rules' }] },
          { type: 'clause', attrs: { stableKey: 'c3-2' }, content: [{ type: 'text', text: 'Two' }] },
          { type: 'clause', attrs: { stableKey: 'c3-5' }, content: [{ type: 'text', text: 'Five' }] },
        ] },
        { type: 'section', attrs: { key: 'b', stableKey: 's2' }, content: [
          { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Other' }] },
          { type: 'clause', attrs: { stableKey: 'c4-1' }, content: [{ type: 'text', text: 'Elsewhere' }] },
        ] },
      ],
    },
  });
  const order = (e: Editor) => project(e.getJSON() as JsonNode).filter((c) => !c.heading).map((c) => `${c.number}:${c.key}`);
  const caretIn = (e: Editor, text: string) => {
    let at = 0;
    e.state.doc.descendants((n, pos) => { if (n.isText && n.text === text) at = pos + 1; return !at; });
    e.commands.setTextSelection(at);
  };

  it('moves the clause node, so its key goes with it and only the numbers change', () => {
    const e = make();
    caretIn(e, 'Five');
    expect(canMoveClause(e.state, 1)).toBe(false); // last in its section: never crosses into the next one
    expect(moveClause(e.state, -1, (tr) => e.view.dispatch(tr))).toBe(true);
    expect(order(e)).toEqual(['1.1:c3-5', '1.2:c3-2', '2.1:c4-1']);
    expect(e.state.selection.$from.parent.textContent).toBe('Five'); // the caret follows the clause
    expect(canMoveClause(e.state, -1)).toBe(false); // never above the section heading
    e.destroy();
  });

  it('drag and drop moves a clause before or after another, also into another section (G-M04-4)', () => {
    const e = make();
    const drop = (key: string, target: string, after: boolean) => { const tr = moveClauseTo(e.state, key, target, after); if (tr) e.view.dispatch(tr); return !!tr; };
    expect(drop('c3-2', 'c3-5', true)).toBe(true);
    expect(order(e)).toEqual(['1.1:c3-5', '1.2:c3-2', '2.1:c4-1']);
    expect(drop('c4-1', 'c3-5', false)).toBe(true); // into the first section, before c3-5
    expect(order(e)).toEqual(['1.1:c4-1', '1.2:c3-5', '1.3:c3-2']);
    expect(drop('c3-5', 'c4-1', true)).toBe(false); // already right after it
    expect(drop('c3-5', 'c3-5', false)).toBe(false);
    expect(drop('c3-5', 'nope', false)).toBe(false);
    e.destroy();
  });
});

describe('second language in Edit details (G-M06-1)', () => {
  it('keeps the master first and adds or removes the other language', async () => {
    const { withSecondLanguage } = await import('./lib');
    expect(withSecondLanguage('en', true)).toEqual(['en', 'ar']);
    expect(withSecondLanguage('ar', true)).toEqual(['ar', 'en']);
    expect(withSecondLanguage('en', false)).toEqual(['en']);
  });
});

describe('pre-submit check labels (FS-M04-1)', () => {
  it('names an empty mandatory section by its heading in the draft', async () => {
    const { checkLabel } = await import('./lib');
    const t = (k: string, o?: Record<string, unknown>) => (o ? `${k}|${String(o.section)}` : k);
    const clauses = [{ isHeading: true, sectionKey: 'scope', textPlain: 'Scope' }, { isHeading: false, sectionKey: 'scope', textPlain: '' }];
    expect(checkLabel(t, 'section_empty:scope', clauses)).toBe('aut.check.section_empty|Scope');
    expect(checkLabel(t, 'section_empty:custom_x')).toBe('aut.check.section_empty|custom_x');
    expect(checkLabel(t, 'metadata')).toBe('aut.check.metadata');
  });
});

describe('clause change chips (G-M05-2)', () => {
  it('builds one chip per changed clause with the editor name and time', async () => {
    const { changedChips } = await import('./editor/chrome');
    const chips = changedChips(
      [
        { stableKey: 'a', changedBy: { nameEn: 'Noura', nameAr: 'نورة' }, changedAt: '2026-12-01T10:00:00Z' },
        { stableKey: 'b', changedBy: null, changedAt: '2026-12-01T10:00:00Z' },
      ],
      (name, at) => `Changed by ${name} · ${at}`, (en, ar) => ar ?? en, (iso) => iso.slice(0, 10),
    );
    expect(chips).toEqual({ a: 'Changed by نورة · 2026-12-01' });
  });

  it('draws the chip under the changed clause only', async () => {
    const { EditorChrome } = await import('./editor/chrome');
    const ctx = {
      lang: 'en' as const, editable: true,
      labels: { aiEyebrow: '', aiNeeds: '', accept: '', reject: '', regenerate: '', regenerateSoon: '', locked: '', guidance: '' },
      onAiDecision: () => {}, changed: { k2: 'Changed by Saad · 1 Dec' },
    };
    const doc = {
      type: 'doc', content: [{ type: 'section', attrs: { stableKey: 's1' }, content: [
        { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Purpose' }] },
        { type: 'clause', attrs: { stableKey: 'k1' }, content: [{ type: 'text', text: 'One' }] },
        { type: 'clause', attrs: { stableKey: 'k2' }, content: [{ type: 'text', text: 'Two' }] },
      ] }],
    };
    const ed = new Editor({ extensions: [...epmsExtensions({ collaboration: false }), EditorChrome.configure({ context: () => ctx })], content: doc });
    const clauses = [...ed.view.dom.querySelectorAll('[data-clause]')];
    expect(clauses[0]!.querySelector('.epms-changed')).toBeNull();
    expect(clauses[1]!.querySelector('.epms-changed')?.textContent).toBe('Changed by Saad · 1 Dec');
    ed.destroy();
  });
});

describe('details audience (G-M04-8)', () => {
  it('shows the audience of the version in force, else that publishing sets it', async () => {
    const { audienceText } = await import('./editor/panels');
    const t = (k: string, o?: Record<string, unknown>) => (o ? `${k}|${String(o.n)}|${String(o.v)}` : k);
    expect(audienceText(t, null)).toBe('aut.det.audienceLater');
    expect(audienceText(t, { versionLabel: 'v3.0', audience: 1250 })).toBe('aut.det.audienceNow|1,250|v3.0');
  });
});

describe('callout kinds (G-M04-6)', () => {
  it('inserts a callout of the chosen kind and changes the kind inside one', async () => {
    const { calloutCommand } = await import('./editor/PolicyEditor');
    const doc = { type: 'doc', content: [{ type: 'section', attrs: { stableKey: 's1' }, content: [
      { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Purpose' }] },
      { type: 'clause', attrs: { stableKey: 'k1' }, content: [{ type: 'text', text: 'One' }] },
    ] }] };
    const ed = new Editor({ extensions: epmsExtensions({ collaboration: false }), content: doc });
    ed.commands.setTextSelection(ed.state.doc.content.size - 3);
    calloutCommand(ed, 'warning');
    const kinds = () => { const out: string[] = []; ed.state.doc.descendants((n) => { if (n.type.name === 'callout') out.push(n.attrs.kind as string); }); return out; };
    expect(kinds()).toEqual(['warning']);
    let pos = 0;
    ed.state.doc.descendants((n, p) => { if (n.type.name === 'callout') pos = p + 2; });
    ed.commands.setTextSelection(pos);
    calloutCommand(ed, 'note');
    expect(kinds()).toEqual(['note']);
    ed.destroy();
  });
});
