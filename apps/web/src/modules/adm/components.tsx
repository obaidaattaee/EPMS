import { useCallback, type ComponentType, type ReactNode } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { useTranslation } from '@epms/i18n';
import { useApiQuery, type Page as ApiPage } from '@epms/api-client';
import { Button, Combobox, Field, Input, Modal, cn } from '@epms/ui';
import { useBilingual } from '../iam/lib';
import type { UserDto } from '../iam/types';
import { useCalendarPref } from '../../lib/session';
import { formatDay, formatWithCalendar, gregorianLocale } from '../../lib/dates';

export interface SectionDef<T extends string> { id: T; icon: ComponentType<{ className?: string; 'aria-hidden'?: boolean }>; tone: string; count?: number | string }

/** `?section=` state for pages with a side menu, so each section can be deep-linked. */
export function useSection<T extends string>(page: string, ids: readonly T[]): [T, (id: T) => void] {
  const search = useSearch({ strict: false }) as { section?: string };
  const navigate = useNavigate();
  const current = (ids.find((s) => s === search.section) ?? ids[0]) as T;
  const go = useCallback((id: T) => void navigate({ to: '/$page', params: { page }, search: { section: id }, replace: true }), [navigate, page]);
  return [current, go];
}

/** The page's side menu (stacks into a pill row on small screens). */
export function SectionMenu<T extends string>({ sections, value, onChange, label, prefix }: { sections: readonly SectionDef<T>[]; value: T; onChange: (id: T) => void; label: string; prefix: string }) {
  const { t } = useTranslation();
  return (
    <nav className="secmenu" aria-label={label}>
      {sections.map((s) => {
        const Icon = s.icon;
        return (
          <a key={s.id} href={`?section=${s.id}`} className={cn(value === s.id && 'on')} aria-current={value === s.id ? 'page' : undefined}
            onClick={(e) => { e.preventDefault(); onChange(s.id); }} data-section={s.id}>
            <span className={cn('tile sm', s.tone)}><Icon className="ic" aria-hidden /></span>
            <span className="min-w-0"><span className="t block">{t(`${prefix}.${s.id}`)}</span><span className="d block">{t(`${prefix}.${s.id}D`)}</span></span>
            {s.count !== undefined && <span className="n num">{s.count}</span>}
          </a>
        );
      })}
    </nav>
  );
}

/** Validation messages the API sends as short English phrases, mapped to codes. */
const PHRASES: Record<string, string> = {
  '2–10 letters or digits': 'code_format', '2–4 uppercase letters': 'type_code', 'max 31 days': 'max_days', 'at least one day 0–6': 'working_days_min',
  'duplicate value': 'duplicate_value', 'value, en and ar are required': 'options_incomplete', before_from: 'date_order',
};

/** Turns a validation code from the API ("required", "max 120", "code_taken"…) into a sentence in the UI language. */
export function useErrText() {
  const { t, i18n } = useTranslation();
  return useCallback((code: string | undefined) => {
    if (!code) return undefined;
    code = PHRASES[code] ?? code;
    const max = /^max (\d+)$/.exec(code);
    if (max) return t('adm.err.max', { n: max[1] });
    const range = /^(\d+)[–-](\d+)$/.exec(code);
    if (range) return t('adm.err.range', { from: range[1], to: range[2] });
    return i18n.exists(`adm.err.${code}`) ? t(`adm.err.${code}`) : t('adm.err.invalid');
  }, [t, i18n]);
}

/** English + Arabic name inputs side by side (the Arabic one is right-to-left in both UI languages). */
export function NameFields({ en, ar, onEn, onAr, errors, labelEn, labelAr, testId }: {
  en: string; ar: string; onEn: (v: string) => void; onAr: (v: string) => void; errors?: { en?: string; ar?: string }; labelEn?: string; labelAr?: string; testId?: string;
}) {
  const { t } = useTranslation();
  return (
    <>
      <Field label={labelEn ?? t('adm.nameEn')} required error={errors?.en}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={en} invalid={!!errors?.en} onChange={(e) => onEn(e.target.value)} data-testid={testId ? `${testId}-en` : undefined} />}</Field>
      <Field label={labelAr ?? t('adm.nameAr')} required error={errors?.ar}>{(id, d) => <Input id={id} aria-describedby={d} dir="rtl" lang="ar" value={ar} invalid={!!errors?.ar} onChange={(e) => onAr(e.target.value)} data-testid={testId ? `${testId}-ar` : undefined} />}</Field>
    </>
  );
}

/** Active people for pickers (head of unit, group members, user-type metadata). */
export function usePeople(enabled = true) {
  return useApiQuery<ApiPage<UserDto>>(['iam', 'users', 'picker'], '/iam/users?status=active&limit=200', { enabled, staleTime: 120_000, retry: false });
}

export function PersonPicker({ id, value, onChange, placeholder }: { id?: string; value: string | null; onChange: (v: string | null) => void; placeholder?: string }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const people = usePeople();
  const options = [{ value: '', label: t('adm.none') }, ...(people.data?.items ?? []).map((u) => ({ value: u.id, label: `${L(u.nameEn, u.nameAr)} · ${u.email}` }))];
  return <Combobox id={id} options={options} value={value ?? ''} onChange={(v) => onChange(v || null)} placeholder={placeholder ?? t('adm.pickPerson')} searchPlaceholder={t('adm.searchPeople')} emptyText={t('adm.noMatch')} />;
}

/** A small yes/no dialog for destructive or wide-reaching actions. */
export function ConfirmModal({ open, title, body, confirmLabel, danger, busy, onConfirm, onClose, children }: {
  open: boolean; title: string; body?: ReactNode; confirmLabel: string; danger?: boolean; busy?: boolean; onConfirm: () => void; onClose: () => void; children?: ReactNode;
}) {
  const { t } = useTranslation();
  return (
    <Modal open={open} onOpenChange={(o) => !o && onClose()} title={title} closeLabel={t('hdr.close')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant={danger ? 'danger' : 'primary'} loading={busy} onClick={onConfirm} data-testid="confirm-ok">{confirmLabel}</Button></>}>
      {body && <p className="text-[13.5px] text-2">{body}</p>}
      {children}
    </Modal>
  );
}

/** Date formatting in the UI language, in the person's calendar (Gregorian, Hijri or both; M01-US preference, M02-US-08). Latin digits. */
export function useFmt() {
  const { i18n } = useTranslation();
  const cal = useCalendarPref();
  const lang = i18n.language;
  const locale = gregorianLocale(lang);
  return {
    /** `YYYY-MM-DD` (a calendar date, no time zone shift). */
    day: (iso: string, opts: Intl.DateTimeFormatOptions = { dateStyle: 'medium' }) => formatDay(iso, lang, cal, opts),
    dateTime: (iso: string) => formatWithCalendar(new Date(iso), lang, cal, { dateStyle: 'medium', timeStyle: 'short' }),
    /** The date of a moment (timestamp), in the same time zone as dateTime — not the UTC calendar day `day` reads (FS-M16-1). */
    dateOf: (iso: string) => formatWithCalendar(new Date(iso), lang, cal, { dateStyle: 'medium' }),
    /** "A, B and C" / "أ وب وج". */
    list: (items: string[], type: 'conjunction' | 'unit' = 'unit') => new Intl.ListFormat(i18n.language, { type, style: 'short' }).format(items),
    /** 0 = Sunday … 6 = Saturday. */
    weekday: (d: number, style: 'long' | 'short' = 'short') => new Intl.DateTimeFormat(locale, { weekday: style, timeZone: 'UTC' }).format(new Date(Date.UTC(2023, 0, 1 + d))),
  };
}

/** A labelled count tile used in detail panes. */
export function Stat({ label, children }: { label: string; children: ReactNode }) {
  return <div className="p-3 rounded-xl bg-[var(--surface-2)] min-w-0"><div className="text-[11.5px] muted">{label}</div><div className="mt-1 min-w-0">{children}</div></div>;
}
