import { describe, expect, it } from 'vitest';
import { parseRiskLabel, parseSubtitle, riskLevelOf } from './lib';

describe('M14 exceptions', () => {
  it('maps scores to the EXC-03 levels at every boundary', () => {
    expect([1, 4, 5, 9, 10, 16, 17, 25].map(riskLevelOf)).toEqual(['low', 'low', 'medium', 'medium', 'high', 'high', 'critical', 'critical']);
  });

  it('gives every cell of the 5 × 5 matrix a level', () => {
    for (let l = 1; l <= 5; l++) for (let i = 1; i <= 5; i++) expect(['low', 'medium', 'high', 'critical']).toContain(riskLevelOf(l * i));
  });

  it('reads the inbox risk label and subtitle of the exception source', () => {
    expect(parseRiskLabel('high:15')).toEqual({ level: 'high', score: 15 });
    expect(parseRiskLabel('weird')).toBeNull();
    expect(parseRiskLabel(null)).toBeNull();
    expect(parseSubtitle('POL-IT-0012 §3.4|2026-12-10|2027-06-10')).toEqual({ doc: 'POL-IT-0012 §3.4', start: '2026-12-10', expiry: '2027-06-10' });
    expect(parseSubtitle('STD-IS-0002')).toEqual({ doc: 'STD-IS-0002', start: null, expiry: null });
    expect(parseSubtitle(null)).toBeNull();
  });
});
