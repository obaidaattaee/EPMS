import { useTranslation } from '@epms/i18n';

/** Locale-aware formatters for the console (Latin digits in both languages, like the tenant app). */
export function useFormat() {
  const { i18n } = useTranslation();
  const ar = i18n.language === 'ar';
  const locale = ar ? 'ar-u-nu-latn' : 'en';
  const num = (n: number) => new Intl.NumberFormat(locale).format(n);
  const compact = (n: number) => new Intl.NumberFormat(locale, { notation: 'compact', maximumFractionDigits: 1 }).format(n);
  const gb = (bytes: number) => new Intl.NumberFormat(locale, { maximumFractionDigits: bytes >= 10 * 1024 ** 3 ? 0 : 1 }).format(bytes / 1024 ** 3);
  const date = (iso: string | null | undefined) => (iso ? new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(new Date(iso)) : '—');
  const dateTime = (iso: string | null | undefined) => (iso ? new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(iso)) : '—');
  const month = (ym: string) => new Intl.DateTimeFormat(locale, { month: 'short' }).format(new Date(`${ym}-01T00:00:00Z`));
  const pct = (v: number, digits = 2) => `${new Intl.NumberFormat(locale, { maximumFractionDigits: digits }).format(v)}%`;
  return { ar, num, compact, gb, date, dateTime, month, pct };
}

export const tenantName = (t: { nameEn: string; nameAr: string }, ar: boolean) => (ar && t.nameAr ? t.nameAr : t.nameEn);
export const planName = (p: { nameEn: string; nameAr: string }, ar: boolean) => (ar && p.nameAr ? p.nameAr : p.nameEn);

export const STATUS_TONE = {
  active: 'green', trial: 'sky', provisioning: 'slate', suspended: 'amber', terminating: 'red', purged: 'grey',
  pending: 'amber', approved: 'green', denied: 'red', expired: 'grey', revoked: 'slate',
} as const;
