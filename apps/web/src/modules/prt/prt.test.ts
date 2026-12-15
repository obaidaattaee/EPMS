import { describe, expect, it } from 'vitest';
import { daysUntil, heroDateLine, requestQuickTarget } from './lib';

describe('hero date line (M12 §7.1)', () => {
  it('shows Gregorian • Hijri (Umm al-Qura) when the tenant calendar is "both"', () => {
    expect(heroDateLine('2026-12-03', 'both', 'en')).toBe('Thursday, 3 December 2026 • Jumada II 23, 1448 AH');
  });
  it('shows only the Gregorian date for "gregorian" and only the Hijri date for "hijri"', () => {
    expect(heroDateLine('2026-12-03', 'gregorian', 'en')).toBe('Thursday, 3 December 2026');
    expect(heroDateLine('2026-12-03', 'hijri', 'en')).toBe('Jumada II 23, 1448 AH');
  });
  it('formats both calendars in Arabic with Latin digits', () => {
    const line = heroDateLine('2026-12-03', 'both', 'ar');
    expect(line).toContain('الخميس');
    expect(line).toContain('ديسمبر');
    expect(line).toContain('1448');
    expect(line).toMatch(/•/);
    expect(line).not.toMatch(/[٠-٩]/);
  });
  it('never moves to another day whatever the time zone (the day is formatted at noon UTC)', () => {
    expect(heroDateLine('2026-01-01T23:30:00+03:00', 'gregorian', 'en')).toBe('Thursday, 1 January 2026');
  });
});

describe('daysUntil', () => {
  const now = new Date(2026, 11, 13, 22, 0);
  it('counts calendar days, negative when past', () => {
    expect(daysUntil(new Date(2026, 11, 13, 23, 59).toISOString(), now)).toBe(0);
    expect(daysUntil(new Date(2026, 11, 14, 0, 1).toISOString(), now)).toBe(1);
    expect(daysUntil(new Date(2026, 11, 11, 12, 0).toISOString(), now)).toBe(-2);
  });
});

describe('quick actions on the document page (G-M12-1)', () => {
  const all = (p: string) => ['exc.request', 'vio.report'].includes(p);
  it('opens the request form of the exceptions section with the document filled in', () => {
    expect(requestQuickTarget('exception', { published: true, flags: { exceptions: true }, can: all, code: 'POL-IT-0012' }))
      .toEqual({ section: 'exceptions', modal: 'add', doc: 'POL-IT-0012' });
    expect(requestQuickTarget('report', { published: true, flags: { violations: true }, can: all, code: 'POL-IT-0012' }))
      .toEqual({ section: 'reports', modal: 'report', doc: 'POL-IT-0012' });
  });
  it('is not offered when the plan flag is off, the permission is missing or (exceptions) the document is not published', () => {
    expect(requestQuickTarget('exception', { published: true, flags: { exceptions: false }, can: all, code: 'X' })).toBeNull();
    expect(requestQuickTarget('exception', { published: false, flags: { exceptions: true }, can: all, code: 'X' })).toBeNull();
    expect(requestQuickTarget('exception', { published: true, flags: { exceptions: true }, can: () => false, code: 'X' })).toBeNull();
    expect(requestQuickTarget('report', { published: true, flags: {}, can: all, code: 'X' })).toBeNull();
  });
});
