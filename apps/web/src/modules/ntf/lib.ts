import {
  AlarmClock, Archive, Bell, BellRing, CalendarClock, CircleArrowUp, CircleCheck, CircleX, FileCheck2, FileWarning, Hourglass, Megaphone, MessageCircle, MessageCircleQuestion, MessageCircleReply, PenLine, RefreshCw, ShieldAlert, Stamp, Undo2,
  UserRoundCheck, UserRoundX, type LucideIcon,
} from 'lucide-react';

/** Event icons (lucide names from the catalogue, M07 §11). */
export const EVENT_ICONS: Record<string, LucideIcon> = {
  'pen-line': PenLine, 'alarm-clock': AlarmClock, stamp: Stamp, 'message-circle': MessageCircle, 'undo-2': Undo2, 'refresh-cw': RefreshCw, archive: Archive,
  'calendar-clock': CalendarClock, 'file-warning': FileWarning, 'file-check-2': FileCheck2, hourglass: Hourglass, megaphone: Megaphone, 'circle-x': CircleX,
  'user-round-check': UserRoundCheck, 'circle-check': CircleCheck, 'user-round-x': UserRoundX, bell: Bell,
  'bell-ring': BellRing, 'shield-alert': ShieldAlert, 'circle-arrow-up': CircleArrowUp,
  'message-circle-question': MessageCircleQuestion, 'message-circle-reply': MessageCircleReply,
};

export const iconFor = (name: string): LucideIcon => EVENT_ICONS[name] ?? Bell;

/** Rows of the preferences matrix, in the mockup's order. */
export const PREF_CATEGORIES = ['attestation', 'approval', 'publication', 'exception', 'mention', 'review'] as const;

/** Header badge text: hidden at 0, "9+" above 9. */
export function badgeText(count: number): string | null {
  if (!count || count < 0) return null;
  return count > 9 ? '9+' : String(count);
}

/** "2 hours ago" / "قبل ساعتين" from an ISO time, relative to `now`. */
export function relativeTime(iso: string, lang: string, now: Date = new Date()): string {
  const diff = (new Date(iso).getTime() - now.getTime()) / 1000;
  const rtf = new Intl.RelativeTimeFormat(lang === 'ar' ? 'ar' : 'en', { numeric: 'auto' });
  const abs = Math.abs(diff);
  if (abs < 60) return rtf.format(Math.round(diff), 'second');
  if (abs < 3600) return rtf.format(Math.round(diff / 60), 'minute');
  if (abs < 86400) return rtf.format(Math.round(diff / 3600), 'hour');
  if (abs < 86400 * 30) return rtf.format(Math.round(diff / 86400), 'day');
  if (abs < 86400 * 365) return rtf.format(Math.round(diff / (86400 * 30)), 'month');
  return rtf.format(Math.round(diff / (86400 * 365)), 'year');
}

/** Absolute time in the tenant's time zone (hover title). */
export function absoluteTime(iso: string, lang: string, timeZone?: string): string {
  const locale = lang === 'ar' ? 'ar-u-ca-gregory-nu-latn' : 'en-GB';
  try {
    return new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short', timeZone }).format(new Date(iso));
  } catch {
    return new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(iso));
  }
}

/**
 * Deep links are absolute (they also go into e-mails). On the same host the app navigates in place; otherwise it's a full page load.
 * Returns the in-app path, or null when the link points elsewhere.
 */
export function inAppPath(link: string, origin: string): string | null {
  try {
    const url = new URL(link, origin);
    if (url.origin !== origin) return null;
    return url.pathname + url.search + url.hash;
  } catch {
    return null;
  }
}

/** Tokens like {{document.title}} in a text (each once). */
export function placeholdersIn(text: string): string[] {
  return [...new Set([...text.matchAll(/\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}/g)].map((m) => m[1]!))];
}

/** Placeholders used in any text that the event doesn't allow (save is blocked on any). */
export function unknownPlaceholders(texts: string[], allowed: readonly string[]): string[] {
  return [...new Set(texts.flatMap(placeholdersIn))].filter((p) => !allowed.includes(p));
}

/** Inserts `insert` at the selection of a text value; returns the new value and caret. */
export function insertAt(value: string, start: number, end: number, insert: string): { value: string; caret: number } {
  const s = Math.max(0, Math.min(start, value.length));
  const e = Math.max(s, Math.min(end, value.length));
  return { value: value.slice(0, s) + insert + value.slice(e), caret: s + insert.length };
}

/** Body toolbar (the template format: **bold**, [text](url), "- " lists, blank-line paragraphs). */
export function applyFormat(value: string, start: number, end: number, kind: 'bold' | 'link' | 'list' | 'paragraph'): { value: string; caret: number } {
  const sel = value.slice(start, end);
  switch (kind) {
    case 'bold': return insertAt(value, start, end, `**${sel || 'text'}**`);
    case 'link': return insertAt(value, start, end, `[${sel || 'text'}]({{deep_link}})`);
    case 'list': {
      const lines = (sel || 'item').split('\n').map((l) => (l.startsWith('- ') ? l : `- ${l}`)).join('\n');
      const before = start > 0 && value[start - 1] !== '\n' ? '\n' : '';
      return insertAt(value, start, end, before + lines);
    }
    case 'paragraph': return insertAt(value, start, end, `\n\n${sel}`);
  }
}

/** Delivery status → chip tone (M07 §7.4). */
export const STATUS_TONE: Record<string, 'grey' | 'green' | 'amber' | 'red' | 'slate' | 'sky'> = {
  queued: 'sky', sent: 'grey', delivered: 'green', bounced: 'amber', failed: 'red', suppressed: 'slate',
};
