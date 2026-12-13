import { describe, expect, it } from 'vitest';
import { addMonths } from './panel';
import { heatCells, heatLevel } from './Heatmap';
import { stageDays } from './lib';

describe('M13 review helpers', () => {
  it('adds calendar months with the same month-end clamp as the server', () => {
    expect(addMonths('2026-12-10', 12)).toBe('2027-12-10');
    expect(addMonths('2028-02-29', 12)).toBe('2029-02-28');
    expect(addMonths('2026-08-31', 6)).toBe('2027-02-28');
    expect(addMonths('2027-08-31', 6)).toBe('2028-02-29');
    expect(addMonths('2026-01-31', 1)).toBe('2026-02-28');
    expect(addMonths('2026-03-31', 36)).toBe('2029-03-31');
  });

  it('builds a 53 × 7 grid starting on the Monday of the current week', () => {
    const cells = heatCells('2026-12-13'); // a Sunday
    expect(cells).toHaveLength(371);
    expect(cells[0]).toBe('2026-12-07');
    expect(cells).toContain('2026-12-13');
    expect(cells[7]).toBe('2026-12-14');
    expect(heatCells('2026-12-07')[0]).toBe('2026-12-07'); // a Monday starts its own week
  });

  it('maps counts and stages', () => {
    expect([0, 1, 2, 3, 9].map(heatLevel)).toEqual([0, 1, 2, 3, 3]);
    expect(stageDays('d90')).toBe(90);
    expect(stageDays('d14')).toBe(14);
    expect(stageDays('due')).toBeNull();
    expect(stageDays('escalated')).toBeNull();
  });
});
