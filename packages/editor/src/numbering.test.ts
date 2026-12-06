import shared from '../test-vectors/numbering.json';
import { detectDir } from './dir';
import { newStableKey } from './keys';
import { duplicateKeys, hasUnresolvedAiSuggestions, project, removedMandatorySections, type JsonNode } from './numbering';

interface Vector { name: string; doc: JsonNode; expected: { key: string; number: string; heading: boolean; section: string }[]; duplicates: string[] }
const vectors = (shared as unknown as { cases: Vector[] }).cases;

describe('numbering (shared vectors with the C# projection)', () => {
  it('has at least twenty vectors', () => expect(vectors.length).toBeGreaterThanOrEqual(20));
  it.each(vectors.map((v) => [v.name, v] as const))('%s', (_, v) => {
    expect(project(v.doc).map(({ key, number, heading, section }) => ({ key, number, heading, section }))).toEqual(v.expected);
    expect(duplicateKeys(v.doc).sort()).toEqual([...v.duplicates].sort());
  });
});

describe('content rules', () => {
  const doc: JsonNode = {
    type: 'doc',
    content: [
      { type: 'section', attrs: { key: 'purpose', mandatory: true, stableKey: 's1' }, content: [{ type: 'heading', content: [{ type: 'text', text: 'Purpose' }] }] },
      { type: 'section', attrs: { key: 'related', mandatory: false, stableKey: 's2' }, content: [{ type: 'heading', content: [] }, { type: 'clause', attrs: { stableKey: 'c1', aiSuggested: true } }] },
    ],
  };
  it('detects a removed mandatory section only', () => {
    expect(removedMandatorySections(doc, { type: 'doc', content: [doc.content![1]!] })).toEqual(['purpose']);
    expect(removedMandatorySections(doc, { type: 'doc', content: [doc.content![0]!] })).toEqual([]);
  });
  it('flags unresolved AI suggestions', () => expect(hasUnresolvedAiSuggestions(doc)).toBe(true));
  it.each([
    ['Users must use MFA', 'ltr'],
    ['يجب على المستخدمين', 'rtl'],
    ['  123 يجب', 'rtl'],
    ['', 'ltr'],
    ['12345', 'ltr'],
  ])('direction of %j is %s', (text, dir) => expect(detectDir(text)).toBe(dir));
  it('makes 10-character url-safe keys', () => {
    const keys = Array.from({ length: 2000 }, () => newStableKey());
    expect(keys.every((k) => /^[A-Za-z0-9_-]{10}$/u.test(k))).toBe(true);
    expect(new Set(keys).size).toBe(keys.length);
  });
});
