/**
 * Shared date formatting (M01 calendar preference, M02-US-08). Every screen formats dates through `useFmt` (modules/adm/components),
 * which reads the signed-in person's calendar preference and calls these functions.
 * - `gregorian`: "3 Dec 2026"
 * - `hijri`: Umm al-Qura only, "23 Jumada II 1448 AH"
 * - `both`: "3 Dec 2026 · 23 Jumada II 1448 AH"
 * Latin digits in both languages (DESIGN.md); Arabic month names in Arabic.
 */
export type CalendarPref = 'gregorian' | 'hijri' | 'both';

export const gregorianLocale = (lang: string) => (lang === 'ar' ? 'ar-u-ca-gregory-nu-latn' : 'en-GB');
export const hijriLocale = (lang: string) => (lang === 'ar' ? 'ar-SA-u-ca-islamic-umalqura-nu-latn' : 'en-US-u-ca-islamic-umalqura');

/** Hijri always names the month in full: numeric or abbreviated Hijri months ("Jum. II") are easily misread. */
const hijriOptions = (opts: Intl.DateTimeFormatOptions): Intl.DateTimeFormatOptions =>
  ({ day: 'numeric', month: 'long', year: 'numeric', ...(opts.weekday ? { weekday: opts.weekday } : {}), timeZone: opts.timeZone });

/**
 * Only a full date (dateStyle, or day + month + year) carries the calendar. Partial labels (chart axes "Dec", "3 Dec", weekdays,
 * times) stay Gregorian: a Hijri month name next to a Gregorian axis would mislead.
 */
const hasDateParts = (opts: Intl.DateTimeFormatOptions) => !!(opts.dateStyle || (opts.day && opts.month && opts.year));

/** Formats a date with the calendar preference. `opts` are Gregorian options; the Hijri part always names the month. */
export function formatWithCalendar(date: Date, lang: string, cal: CalendarPref | undefined, opts: Intl.DateTimeFormatOptions = { dateStyle: 'medium' }): string {
  const greg = new Intl.DateTimeFormat(gregorianLocale(lang), opts).format(date);
  if (!cal || cal === 'gregorian' || !hasDateParts(opts)) return greg;
  const hijriDate = new Intl.DateTimeFormat(hijriLocale(lang), hijriOptions(opts)).format(date);
  // A time asked for with dateStyle/timeStyle stays after the Hijri date when Hijri is shown alone.
  const time = opts.timeStyle ? new Intl.DateTimeFormat(gregorianLocale(lang), { timeStyle: opts.timeStyle, timeZone: opts.timeZone }).format(date) : '';
  if (cal === 'hijri') return time ? `${hijriDate}, ${time}` : hijriDate;
  return `${greg} · ${hijriDate}`;
}

/** A calendar day `YYYY-MM-DD` (no time zone shift). */
export function formatDay(iso: string, lang: string, cal: CalendarPref | undefined, opts: Intl.DateTimeFormatOptions = { dateStyle: 'medium' }): string {
  return formatWithCalendar(new Date(`${iso.slice(0, 10)}T00:00:00Z`), lang, cal, { ...opts, timeZone: 'UTC' });
}
