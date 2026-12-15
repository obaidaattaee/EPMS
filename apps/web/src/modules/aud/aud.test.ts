import { describe, expect, it } from 'vitest';
import en from '../../../../../packages/i18n/src/locales/en.json';
import ar from '../../../../../packages/i18n/src/locales/ar.json';
import { actionTone, approx, CONTENTS, diffLines, fmtBytes, hashKey, SCOPES } from './lib';

describe('audit helpers', () => {
  it('shortens hashes like the mockup hashKey()', () => {
    expect(hashKey('0123456789abcdef0123')).toBe('012345…0123');
    expect(hashKey('abc')).toBe('abc');
  });

  it('colours action chips by family (read_restricted always red)', () => {
    expect(actionTone('document.read_restricted', 'document')).toBe('red');
    expect(actionTone('document.publish', 'document')).toBe('dark');
    expect(actionTone('attestation.complete', 'attestation')).toBe('green');
    expect(actionTone('workflow.approve', 'workflow')).toBe('amber');
    expect(actionTone('config.update', 'config')).toBe('violet');
    expect(actionTone('iam.role.updated', 'role')).toBe('violet');
    expect(actionTone('export.evidence', 'export')).toBe('teal');
    expect(actionTone('mapping.added', 'other')).toBe('grey');
  });

  it('diffs flat objects key by key and marks changes', () => {
    const lines = diffLines({ status: 'approved', title: 'A' }, { status: 'published', title: 'A', by: 'x' });
    expect(lines.map((l) => l.key)).toEqual(['by', 'status', 'title']);
    expect(lines.find((l) => l.key === 'status')).toEqual({ key: 'status', from: '"approved"', to: '"published"', changed: true });
    expect(lines.find((l) => l.key === 'title')?.changed).toBe(false);
    expect(lines.find((l) => l.key === 'by')?.from).toBeNull();
    expect(diffLines(null, null)).toEqual([]);
    expect(diffLines(null, { a: 1 })).toEqual([{ key: 'a', from: null, to: '1', changed: true }]);
  });

  it('formats sizes and approximate totals with Latin digits', () => {
    expect(fmtBytes(18.4 * 1_048_576, 'en')).toBe('18.4 MB');
    expect(fmtBytes(2048, 'ar-u-nu-latn')).toBe('2 KB');
    expect(approx(2300, 'en')).toBe('~2.3k');
    expect(approx(950, 'en')).toBe('950');
  });

  it('has EN and AR text for every audit key, scope and content', () => {
    const e = en as Record<string, string>, a = ar as Record<string, string>;
    const keys = Object.keys(e).filter((k) => k.startsWith('aud.'));
    expect(keys.length).toBeGreaterThan(180);
    for (const k of keys) expect(a[k], k).toBeTruthy();
    for (const s of SCOPES) expect(e[`aud.ev.scope.${s}`], s).toBeTruthy();
    for (const c of CONTENTS) expect(e[`aud.ev.c.${c}`], c).toBeTruthy();
    for (const k of ['ntf.ev.audit.chain_broken', 'ntf.ev.evidence.pack_ready', 'ntf.ev.elevated.requested', 'ntf.ev.elevated.granted']) {
      expect(e[k]).toBeTruthy(); expect(a[k]).toBeTruthy();
    }
  });
});
