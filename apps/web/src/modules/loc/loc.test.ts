import { describe, expect, it } from 'vitest';
import { canConfirm, canMarkUpdated, filterRows, nextFlagged } from './lib';
import type { GridRow } from './types';

const cell = { text: '', html: '', dir: 'ltr' as const, lang: 'en' as const };
const row = (key: string, state: GridRow['state'], extra: Partial<GridRow> = {}): GridRow => ({
  stableKey: key, number: key, heading: false, sectionKey: null, master: cell, translation: cell, state, masterChange: null, masterDiffTokens: [],
  editedSinceFlag: false, resolution: null, ...extra,
});

const rows = [row('a', 'current'), row('b', 'outdated', { masterChange: 'modified' }), row('c', 'current'), row('d', 'untranslated', { masterChange: 'added' })];

describe('translation grid filters', () => {
  it('keeps flagged and untranslated rows', () => {
    expect(filterRows(rows, 'all')).toHaveLength(4);
    expect(filterRows(rows, 'flagged').map((r) => r.stableKey)).toEqual(['b', 'd']);
    expect(filterRows(rows, 'untranslated').map((r) => r.stableKey)).toEqual(['d']);
  });
});

describe('next flagged navigation (Alt+arrows)', () => {
  it('moves forward and back with wrapping', () => {
    expect(nextFlagged(rows, 0, 1)).toBe(1);
    expect(nextFlagged(rows, 1, 1)).toBe(3);
    expect(nextFlagged(rows, 3, 1)).toBe(1);
    expect(nextFlagged(rows, 1, -1)).toBe(3);
  });
  it('returns -1 when nothing is flagged', () => {
    expect(nextFlagged([row('a', 'current')], 0, 1)).toBe(-1);
  });
});

describe('row actions', () => {
  it('mark updated needs an edit since the flag and never applies to a removed clause', () => {
    expect(canMarkUpdated(rows[1]!)).toBe(false);
    expect(canMarkUpdated({ ...rows[1]!, editedSinceFlag: true })).toBe(true);
    expect(canMarkUpdated(row('x', 'outdated', { masterChange: 'removed', editedSinceFlag: true }))).toBe(false);
  });
  it('confirm unchanged applies to outdated rows only', () => {
    expect(canConfirm(rows[1]!)).toBe(true);
    expect(canConfirm(rows[3]!)).toBe(false);
  });
});
