import { describe, expect, it } from 'vitest';
import { formatDay, formatWithCalendar } from './dates';

describe('shared date formatter applies the calendar preference (G-M01-5, M02-US-08)', () => {
  it('gregorian shows the Gregorian date only', () => {
    expect(formatDay('2026-12-03', 'en', 'gregorian')).toBe('3 Dec 2026');
  });
  it('hijri shows the Umm al-Qura date only, with the month named', () => {
    expect(formatDay('2026-12-03', 'en', 'hijri')).toBe('Jumada II 23, 1448 AH');
  });
  it('both shows Gregorian · Hijri', () => {
    expect(formatDay('2026-12-03', 'en', 'both')).toBe('3 Dec 2026 · Jumada II 23, 1448 AH');
  });
  it('Arabic uses Arabic month names and Latin digits in both calendars', () => {
    const s = formatDay('2026-12-03', 'ar', 'both');
    expect(s).toMatch(/2026/);
    expect(s).toMatch(/1448/);
    expect(s).toContain('·');
    expect(s).not.toMatch(/[٠-٩]/);
  });
  it('partial labels (chart axes, weekdays) stay Gregorian', () => {
    expect(formatDay('2026-12-03', 'en', 'hijri', { month: 'short' })).toBe('Dec');
    expect(formatDay('2026-12-03', 'en', 'both', { day: 'numeric', month: 'short' })).toBe('3 Dec');
  });
  it('a date with time keeps the time after the Hijri date', () => {
    const s = formatWithCalendar(new Date('2026-12-03T09:30:00Z'), 'en', 'hijri', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'UTC' });
    expect(s).toBe('Jumada II 23, 1448 AH, 09:30');
  });
  it('no preference (public pages) falls back to Gregorian', () => {
    expect(formatDay('2026-12-03', 'en', undefined)).toBe('3 Dec 2026');
  });
});
