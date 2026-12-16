import { useMemo } from 'react';
import { CalendarClock, CircleCheck, Clock, Flag, FileWarning, Hourglass, Inbox, PenLine, RefreshCcw, Send, ShieldAlert, Stamp, type LucideIcon } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Chip, cn, type ChipTone } from '@epms/ui';
import type { AckState, AckStateKey, TaskItem, TaskStatus } from './types';

export const PRT_KEY = ['prt'] as const;

/** Task type → icon (tabs, rows) and tag tone. */
export const TASK_ICONS: Record<string, LucideIcon> = { attest: PenLine, approve: Stamp, review: RefreshCcw, exc: FileWarning, publish: Send, info_request: Inbox, case: ShieldAlert };
export const taskIcon = (type: string): LucideIcon => TASK_ICONS[type] ?? Inbox;

/** My acknowledgment per document (library column, header flag). One shared query: cheap and cached for a minute. */
export function useAckStates() {
  const q = useApiQuery<{ items: AckState[] }>([...PRT_KEY, 'ack-states'], '/prt/me/acknowledgment-states', { staleTime: 60_000 });
  const map = useMemo(() => new Map((q.data?.items ?? []).map((a) => [a.documentId, a])), [q.data]);
  return { ...q, map };
}

const ACK: Record<AckStateKey, { tone: ChipTone; icon: LucideIcon }> = {
  done: { tone: 'green', icon: CircleCheck }, todo: { tone: 'amber', icon: Clock }, overdue: { tone: 'red', icon: Flag }, declined: { tone: 'slate', icon: Hourglass },
};

/** "Acknowledged" / "To acknowledge" / "Overdue" / "Declined", or an em dash when the document isn't assigned to me. */
export function AckStateChip({ state }: { state: AckStateKey | undefined }) {
  const { t } = useTranslation();
  if (!state) return <span className="muted" aria-label={t('prt.ack.none')}>—</span>;
  const { tone, icon: Icon } = ACK[state];
  return <Chip tone={tone} dot={false} icon={<Icon />} data-testid="ack-state" data-state={state}>{t(`prt.ack.${state}`)}</Chip>;
}

/** Whole days from now until `iso` (negative when past), on calendar days in the browser's zone. */
export function daysUntil(iso: string, now = new Date()): number {
  const d = new Date(iso);
  const a = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate());
  const b = Date.UTC(d.getFullYear(), d.getMonth(), d.getDate());
  return Math.round((b - a) / 86_400_000);
}

/** Due cell: toned label ("3 days overdue", "Due today", "Due in 4 days", "No due date") with the date below. */
export function TaskDue({ item, className }: { item: Pick<TaskItem, 'due' | 'status'>; className?: string }) {
  const { t, i18n } = useTranslation();
  if (!item.due) return <span className={cn('muted text-[12.5px]', className)}>{t('prt.due.none')}</span>;
  const days = daysUntil(item.due);
  const overdue = item.status === 'overdue' || days < 0;
  const tone = overdue ? 'c-danger' : item.status === 'due_soon' || days <= 3 ? 'text-[var(--warning-ink)]' : 'muted';
  const label = overdue ? t('prt.due.overdue', { count: Math.max(1, -days) }) : days === 0 ? t('prt.due.today') : t('prt.due.in', { count: days });
  const Icon = overdue ? Flag : CalendarClock;
  const date = new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar-u-ca-gregory-nu-latn' : 'en-GB', { day: 'numeric', month: 'short', year: 'numeric' }).format(new Date(item.due));
  return (
    <div className={className} data-testid="task-due">
      <span className={cn('inline-flex items-center gap-1.5 font-semibold text-[12.5px] whitespace-nowrap', tone)}><Icon className="ic" aria-hidden />{label}</span>
      <div className="text-[11.5px] muted num">{date}</div>
    </div>
  );
}

const STATUS_TONE: Record<TaskStatus, ChipTone> = { open: 'sky', due_soon: 'amber', overdue: 'red', paused: 'slate' };
export function TaskStatusChip({ status }: { status: TaskStatus }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONE[status] ?? 'grey'} data-status={status}>{t(`prt.status.${status}`)}</Chip>;
}

/**
 * The hero date line (M12 §7.1): long Gregorian date, and the Umm al-Qura Hijri date when the tenant calendar shows Hijri ("hijri" or "both").
 * `day` is the tenant's calendar day (YYYY-MM-DD), formatted at noon UTC so no zone can move it to another day.
 */
export function heroDateLine(day: string, display: string, lang: 'en' | 'ar'): string {
  const at = new Date(`${day.slice(0, 10)}T12:00:00Z`);
  const greg = new Intl.DateTimeFormat(lang === 'ar' ? 'ar-u-ca-gregory-nu-latn' : 'en-GB', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' }).format(at);
  const hijri = new Intl.DateTimeFormat(lang === 'ar' ? 'ar-SA-u-ca-islamic-umalqura-nu-latn' : 'en-US-u-ca-islamic-umalqura', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' }).format(at);
  if (display === 'hijri') return hijri;
  if (display === 'both') return `${greg} • ${hijri}`;
  return greg;
}

/**
 * Where the document page's "Request an exception" and "Report a concern" quick actions lead (G-M12-1): the same section, modal and plan flags
 * as the requests page, so an action is never offered for a module the tenant doesn't have. Null = not offered.
 */
export function requestQuickTarget(kind: 'exception' | 'report', o: { published: boolean; flags: Record<string, boolean | undefined>; can: (p: string) => boolean; code: string }) {
  if (kind === 'exception') return o.published && o.flags.exceptions && o.can('exc.request') ? { section: 'exceptions', modal: 'add', doc: o.code } : null;
  return o.flags.violations && o.can('vio.report') ? { section: 'reports', modal: 'report', doc: o.code } : null;
}
