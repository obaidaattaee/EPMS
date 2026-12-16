import { describe, expect, it } from 'vitest';
import en from '../../../../../packages/i18n/src/locales/en.json';
import ar from '../../../../../packages/i18n/src/locales/ar.json';
import { CHART_COLORS, pctColor, pctInk, qs, signedDelta, STATUS_COLOR } from './lib';
import { SECTIONS } from './pages/AnalyticsPage';

describe('reporting helpers', () => {
  it('colours attestation % like the mockup: < 60 red, 60–74 amber, ≥ 75 dark green, white ink above 80', () => {
    expect(pctColor(59)).toBe('#DB3030');
    expect(pctColor(60)).toBe('#E9A100');
    expect(pctColor(74)).toBe('#E9A100');
    expect(pctColor(75)).toBe('#00684A');
    expect(pctInk(81)).toBe('#fff');
    expect(pctInk(70)).toBe('#001E2B');
  });

  it('builds query strings without empty values', () => {
    expect(qs({ period: 'ytd', scope: undefined, page: 2, q: '' })).toBe('?period=ytd&page=2');
    expect(qs({})).toBe('');
  });

  it('keeps the DESIGN.md palette order and a colour for every document status', () => {
    expect(CHART_COLORS[0]).toBe('#00684A');
    expect(CHART_COLORS).toHaveLength(8);
    for (const s of ['published', 'in_review', 'approved', 'draft', 'under_revision', 'retired', 'archived']) expect(STATUS_COLOR[s]).toBeTruthy();
  });

  it('has the eight BRD sections with EN and AR labels', () => {
    expect(SECTIONS.map((s) => s.id)).toEqual(['attestation', 'reviews', 'approvals', 'exceptions', 'coverage', 'inventory', 'violations', 'activity']);
    const e = en as Record<string, string>, a = ar as Record<string, string>;
    for (const s of SECTIONS) for (const k of [`rpt.sec.${s.id}`, `rpt.sec.${s.id}D`]) { expect(e[k]).toBeTruthy(); expect(a[k]).toBeTruthy(); }
    const rptKeys = Object.keys(e).filter((k) => k.startsWith('rpt.'));
    expect(rptKeys.length).toBeGreaterThan(250);
    for (const k of rptKeys) expect(a[k], k).toBeTruthy();
  });
});

describe('signedDelta (FS-M17-10)', () => {
  it('keeps the sign before the number in any direction', () => {
    const num = (n: number) => String(n);
    expect(signedDelta(4, num)).toBe('⁦+4⁩');
    expect(signedDelta(-5.2, num)).toBe('⁦−5.2⁩');
    expect(signedDelta(0, num)).toBe('⁦0⁩');
  });
});

describe('department bars top-N (FS-M17-9)', () => {
  it('keeps the rows that need attention and folds the rest into Others', async () => {
    const { OTHERS_KEY, topBars } = await import('./lib');
    const bar = (key: string, completed: number, inProgress: number, overdue: number) => {
      const total = completed + inProgress + overdue;
      return { key, label: key, completed, inProgress, overdue, total, completedPct: (completed * 100) / total, inProgressPct: (inProgress * 100) / total, overduePct: (overdue * 100) / total };
    };
    const items = Array.from({ length: 185 }, (_, i) => bar(`p${i}`, 10, 0, i % 7 === 0 ? 5 : 0));
    const out = topBars(items, 12, (n) => `Others (${n})`);
    expect(out).toHaveLength(12);
    expect(out.slice(0, 11).every((x) => x.overdue === 5)).toBe(true);
    const others = out[11]!;
    expect(others.key).toBe(OTHERS_KEY);
    expect(others.label).toBe('Others (174)');
    expect(others.total).toBe(items.reduce((t, x) => t + x.total, 0) - out.slice(0, 11).reduce((t, x) => t + x.total, 0));
    expect(topBars(items.slice(0, 5), 12, () => '')).toHaveLength(5);
  });
});
