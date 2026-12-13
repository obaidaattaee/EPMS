import { describe, expect, it } from 'vitest';
import { mmss, pctColor, pctTone, STATUS_TONE } from './lib';

describe('attestation helpers', () => {
  it('formats reading time as m:ss', () => {
    expect(mmss(0)).toBe('0:00');
    expect(mmss(70)).toBe('1:10');
    expect(mmss(180)).toBe('3:00');
    expect(mmss(59.9)).toBe('0:59');
  });

  it('colours completion by the 85 / 70 thresholds', () => {
    expect(pctTone(85)).toBe('success');
    expect(pctTone(84)).toBe('warning');
    expect(pctTone(70)).toBe('warning');
    expect(pctTone(69)).toBe('danger');
    expect(pctColor(90)).toBe('var(--success)');
    expect(pctColor(10)).toBe('var(--danger)');
  });

  it('has a chip tone for every status', () => {
    expect(Object.keys(STATUS_TONE).sort()).toEqual(['assigned', 'cancelled', 'completed', 'declined', 'in_progress', 'overdue']);
    expect(STATUS_TONE.overdue).toBe('red');
  });
});
