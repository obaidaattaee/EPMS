import { CalendarClock, Flag } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Chip, cn, type BarTone, type ChipTone } from '@epms/ui';
import { useFmt } from '../adm/components';
import type { AttStatus } from './types';

export const ATT_KEY = ['att'] as const;

/** Ring and bar colour by completion: ≥ 85 green, ≥ 70 amber, else red (M10 §7.3). */
export const pctColor = (pct: number) => (pct >= 85 ? 'var(--success)' : pct >= 70 ? 'var(--warning)' : 'var(--danger)');
export const pctTone = (pct: number): BarTone => (pct >= 85 ? 'success' : pct >= 70 ? 'warning' : 'danger');

/** `m:ss` in Latin digits. */
export const mmss = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;

export const STATUS_TONE: Record<AttStatus, ChipTone> = {
  assigned: 'grey', in_progress: 'sky', overdue: 'red', completed: 'green', declined: 'amber', cancelled: 'slate',
};

export function AttStatusChip({ status }: { status: AttStatus }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONE[status]} data-testid="att-status" data-status={status}>{t(`att.status.${status}`)}</Chip>;
}

/** "Due in 3 d", "Due today", or the red "Overdue 2 d" flag, toned by how close the date is. */
export function DueLabel({ dueAt, daysLeft, withDate, className }: { dueAt: string; daysLeft: number; withDate?: boolean; className?: string }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const tone = daysLeft < 0 ? 'c-danger' : daysLeft <= 3 ? 'text-[var(--warning-ink)]' : 'muted';
  const label = daysLeft < 0 ? t('att.due.overdue', { count: -daysLeft }) : daysLeft === 0 ? t('att.due.today') : t('att.due.in', { count: daysLeft });
  const Icon = daysLeft < 0 ? Flag : CalendarClock;
  return (
    <span className={cn('inline-flex items-center gap-1.5 font-semibold text-[12.5px]', tone, className)} data-testid="att-due">
      <Icon className="ic" aria-hidden />{label}{withDate && <span className="font-normal"> · {fmt.day(dueAt)}</span>}
    </span>
  );
}
