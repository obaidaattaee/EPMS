import { describe, expect, it } from 'vitest';
import { addMonths } from './panel';
import { heatCells, heatLevel } from './Heatmap';
import { REMIND_BATCH, REMIND_CONFIRM_ABOVE, remindPlan, stageDays } from './lib';
import type { ReviewRow } from './types';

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

describe('Remind owners plan (G-M13-1, M13 §7.1)', () => {
  const row = (i: number, daysLeft: number, owner = `u${i}`, extra: Partial<ReviewRow> = {}): ReviewRow => ({
    documentId: `d${i}`, code: `POL-${i}`, titleEn: 't', titleAr: null, typeCode: 'POL', status: 'published', owner: { id: owner, nameEn: owner, nameAr: null, initials: 'U', avatarColor: '#000' },
    departmentCode: 'IT', departmentEn: null, departmentAr: null, frequencyMonths: 12, nextReviewDate: '2026-12-01', daysLeft, stage: 'due', cycleId: `c${i}`,
    escalated: false, pendingOutcome: null, revisionVersionId: null, canRecord: true, lastRemindedAt: null, ...extra,
  });
  it('with nothing selected reminds overdue rows only', () => {
    const p = remindPlan([row(1, -3), row(2, 10), row(3, -1), row(4, -5, 'u4', { pendingOutcome: 'minor' })], new Set());
    expect(p.batches).toEqual([['c1', 'c3']]);
  });
  it('with a selection reminds exactly the selected rows, overdue or not', () => {
    const p = remindPlan([row(1, -3), row(2, 10), row(3, -1)], new Set(['c2']));
    expect(p.batches).toEqual([['c2']]);
  });
  it('splits more than 200 cycles into batches instead of cutting at 200', () => {
    const rows = Array.from({ length: 450 }, (_, i) => row(i, -1, `u${i % 60}`));
    const p = remindPlan(rows, new Set());
    expect(p.batches.map((b) => b.length)).toEqual([REMIND_BATCH, REMIND_BATCH, 50]);
    expect(p.cycles).toBe(450);
    expect(p.owners).toBe(60);
    expect(p.owners > REMIND_CONFIRM_ABOVE).toBe(true);
  });
});
