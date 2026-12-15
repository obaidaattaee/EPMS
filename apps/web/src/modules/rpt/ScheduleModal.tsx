import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Search, UsersRound, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Field, Input, Modal, PillTabs, Select, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import { RPT_KEY, qs } from './lib';
import type { Recipient } from './types';

export const weekdayName = (i: number, lang: string) => new Intl.DateTimeFormat(lang === 'ar' ? 'ar' : 'en', { weekday: 'long' }).format(new Date(2026, 0, 4 + i));

/**
 * Schedule modal (M17 §7.2 / §7.3): weekly (weekday + time) or monthly (day + time), format, recipients limited to people who may view the
 * target (the server refuses others: 422 recipient_not_permitted). Each recipient gets the file in their own scope and language.
 */
export function ScheduleModal({ open, onClose, section, reportId, onSaved }: { open: boolean; onClose: () => void; section?: string; reportId?: string; onSaved?: () => void }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [cadence, setCadence] = useState<'weekly' | 'monthly'>('weekly');
  const [weekday, setWeekday] = useState(0);
  const [day, setDay] = useState(1);
  const [at, setAt] = useState('08:00');
  const [format, setFormat] = useState<'pdf' | 'xlsx' | 'csv'>(reportId ? 'xlsx' : 'pdf');
  const [needle, setNeedle] = useState('');
  const [picked, setPicked] = useState<Recipient[]>([]);
  const [saving, setSaving] = useState(false);
  const candidates = useApiQuery<{ items: Recipient[] }>([...RPT_KEY, 'recipients', reportId ?? section ?? '', needle],
    `/reports/recipients${qs({ q: needle, reportId, section })}`, { enabled: open });

  const toggle = (r: Recipient) => setPicked((p) => (p.some((x) => x.id === r.id) ? p.filter((x) => x.id !== r.id) : [...p, r]));
  const save = async () => {
    setSaving(true);
    try {
      await api.post('/reports/schedules', {
        reportId, section: reportId ? undefined : section, cadence, weekday: cadence === 'weekly' ? weekday : undefined, dayOfMonth: cadence === 'monthly' ? day : undefined,
        at, format, users: picked.filter((r) => r.kind === 'user').map((r) => r.id), groups: picked.filter((r) => r.kind === 'group').map((r) => r.id),
      });
      toast.success(cadence === 'weekly' ? t('rpt.sched.savedWeekly', { day: weekdayName(weekday, i18n.language), at }) : t('rpt.sched.savedMonthly', { day, at }));
      void qc.invalidateQueries({ queryKey: RPT_KEY });
      onSaved?.();
      onClose();
      setPicked([]);
    } catch (e) { onError(e); } finally { setSaving(false); }
  };

  return (
    <Modal open={open} onOpenChange={(o) => { if (!o) onClose(); }} title={t('rpt.sched.title')} description={t('rpt.sched.sub')} closeLabel={t('rpt.close')} size="lg"
      footer={<><Button variant="ghost" onClick={onClose}>{t('rpt.cancel')}</Button>
        <Button variant="primary" loading={saving} disabled={picked.length === 0 || !/^\d{2}:\d{2}$/.test(at)} onClick={() => void save()} data-testid="rpt-schedule-save">{t('rpt.sched.save')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="rpt-schedule-modal">
        <PillTabs label={t('rpt.sched.cadence')} value={cadence} onChange={(v) => setCadence(v as 'weekly' | 'monthly')}
          items={[{ id: 'weekly', label: t('rpt.sched.weekly') }, { id: 'monthly', label: t('rpt.sched.monthly') }]} />
        <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
          {cadence === 'weekly'
            ? <Field label={t('rpt.sched.weekday')}>{(id) => <Select id={id} value={String(weekday)} onChange={(e) => setWeekday(Number(e.target.value))}
                options={[0, 1, 2, 3, 4, 5, 6].map((i) => ({ value: String(i), label: weekdayName(i, i18n.language) }))} />}</Field>
            : <Field label={t('rpt.sched.day')}>{(id) => <Select id={id} value={String(day)} onChange={(e) => setDay(Number(e.target.value))}
                options={Array.from({ length: 28 }, (_, i) => ({ value: String(i + 1), label: String(i + 1) }))} />}</Field>}
          <Field label={t('rpt.sched.time')}>{(id) => <Input id={id} type="time" value={at} onChange={(e) => setAt(e.target.value)} data-testid="rpt-schedule-time" />}</Field>
          <Field label={t('rpt.sched.format')}>{(id) => <Select id={id} value={format} onChange={(e) => setFormat(e.target.value as 'pdf' | 'xlsx' | 'csv')}
            options={[{ value: 'pdf', label: t('rpt.export.pdf') }, { value: 'xlsx', label: t('rpt.export.xlsx') }, { value: 'csv', label: t('rpt.export.csv') }]} />}</Field>
        </div>
        <Field label={t('rpt.sched.recipients')} help={t('rpt.sched.recipientsHelp')}>{(id) => <div>
          {picked.length > 0 && <div className="flex flex-wrap gap-1.5 mb-2" data-testid="rpt-schedule-picked">{picked.map((r) => (
            <button key={r.id} type="button" className="chip nodot" onClick={() => toggle(r)} aria-label={t('rpt.sched.remove', { name: r.name })}>
              {r.kind === 'group' && <UsersRound className="ic" aria-hidden />}{r.name}<X className="ic" aria-hidden /></button>))}</div>}
          <div className="relative"><Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted" aria-hidden />
            <Input id={id} className="ps-9" inputSize="sm" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('rpt.sched.search')} data-testid="rpt-schedule-search" /></div>
          <ul className="mt-2 max-h-48 overflow-y-auto border border-[var(--border)] rounded-lg divide-y divide-[var(--border)]">
            {(candidates.data?.items ?? []).slice(0, 30).map((r) => (
              <li key={r.id}><label className="flex items-center gap-2 px-3 py-2 text-[13px] cursor-pointer hover:bg-[var(--surface-2)]">
                <input type="checkbox" checked={picked.some((x) => x.id === r.id)} onChange={() => toggle(r)} data-testid={`rpt-recipient-${r.kind}`} />
                {r.kind === 'group' && <UsersRound className="ic muted" aria-hidden />}<span className="flex-1">{r.name}</span>{r.detail && <span className="muted text-[12px] ltr">{r.detail}</span>}
              </label></li>
            ))}
          </ul>
        </div>}</Field>
        <Callout>{t('rpt.sched.lang')}</Callout>
      </div>
    </Modal>
  );
}
