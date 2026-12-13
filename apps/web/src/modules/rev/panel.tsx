import { useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { CalendarCheck, CalendarCog } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Field, Input, Modal, Textarea, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import { useFmt } from '../adm/components';
import { useNum } from '../pub/lib';
import type { DocumentDetail } from '../lib/types';
import { DueText, REV_KEY, StageChip } from './lib';
import type { DocumentReview, ReviewSchedule } from './types';

const docKey = (id: string) => [...REV_KEY, 'document', id] as const;

/**
 * Document page side card (M13 §7.4): next review date, frequency and its source, the open cycle's stage, the last outcomes, and the owner's
 * Record outcome / Change frequency actions. Hidden when the reader has no review scope for this document (the API answers 404).
 */
export function ReviewSummaryPanel({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const num = useNum();
  const id = detail.document.id;
  const q = useApiQuery<DocumentReview>(docKey(id), `/reviews/documents/${id}`, { retry: false });
  const [editing, setEditing] = useState(false);
  const r = q.data;
  if (!r?.schedule) return null;
  const s = r.schedule;
  const open = r.openCycle;
  return (
    <Card data-testid="rev-summary">
      <CardHeader icon={<CalendarCheck />} title={t('rev.p.title')} />
      <div className="card-b flex flex-col gap-3 text-[13px]">
        <div className="flex items-start justify-between gap-3">
          <DueText date={s.nextReviewDate} daysLeft={s.daysLeft} />
          {open && <StageChip stage={open.stage} daysLeft={s.daysLeft} pending={open.pendingOutcome} />}
        </div>
        <div className="muted" data-testid="rev-frequency">
          {t('rev.p.every', { count: s.frequencyMonths, n: num(s.frequencyMonths) })} · {s.frequencySource === 'override' ? t('rev.p.override') : t('rev.p.typeDefault')}
        </div>
        {r.history.length > 0 && (
          <ul className="flex flex-col gap-1.5" data-testid="rev-history">
            {r.history.slice(0, 3).map((h) => (
              <li key={h.id} className="flex items-center justify-between gap-2">
                <span>{t(`rev.o.${h.outcome ?? 'no_change'}`)}</span>
                <span className="muted text-[12px]">{h.decidedAt ? fmt.dateTime(h.decidedAt) : fmt.day(h.dueDate)}{!h.onTime && <span className="c-danger"> · {t('rev.p.late')}</span>}</span>
              </li>
            ))}
          </ul>
        )}
        <div className="flex flex-wrap gap-2">
          {r.canRecord && open && !open.pendingOutcome && (
            <Link to="/$page" params={{ page: 'reviews' }} search={{ modal: 'outcome', cycle: open.id } as never} className="btn btn-primary btn-sm" data-testid="rev-p-record">{t('rev.record')}</Link>
          )}
          {r.canConfigure && <Button size="sm" variant="secondary" icon={<CalendarCog />} onClick={() => setEditing(true)} data-testid="rev-p-frequency">{t('rev.f.button')}</Button>}
        </div>
      </div>
      {editing && <FrequencyModal documentId={id} schedule={s} onClose={() => setEditing(false)} />}
    </Card>
  );
}

/** Change review frequency (M13 §7.4): months and a required reason; the next date moves from the last review (anchor). */
function FrequencyModal({ documentId, schedule, onClose }: { documentId: string; schedule: ReviewSchedule; onClose: () => void }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const num = useNum();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [months, setMonths] = useState(String(schedule.frequencyMonths));
  const [reason, setReason] = useState('');
  const [errs, setErrs] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const n = Number(months);
  const preview = Number.isInteger(n) && n > 0 ? addMonths(schedule.anchorDate, n) : null;
  const save = async () => {
    setBusy(true); setErrs({});
    try {
      await api.put(`/reviews/documents/${documentId}/schedule`, { frequencyMonths: n, reason: reason.trim() || null });
      await qc.invalidateQueries({ queryKey: REV_KEY });
      await qc.invalidateQueries({ queryKey: ['lib'] });
      toast.success(t('rev.f.saved'));
      onClose();
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) setErrs(Object.fromEntries(Object.entries(e.fieldErrors).map(([k, v]) => [k, t(`rev.err.${v[0]}`, { defaultValue: v[0] })])));
      else if (e instanceof ApiError && e.status === 403) setErrs({ reason: t(`rev.err.${e.code}`, { defaultValue: e.message }) });
      else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('rev.f.title')} description={t('rev.f.sub', { n: num(schedule.typeDefaultMonths) })} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} disabled={!reason.trim() || !preview} onClick={() => void save()} data-testid="rev-f-save">{t('common.save')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="rev-frequency-modal">
        <Field label={t('rev.f.months')} required error={errs.frequencyMonths} help={preview ? t('rev.f.preview', { date: fmt.day(preview) }) : undefined}>
          {(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={120} dir="ltr" value={months} onChange={(e) => setMonths(e.target.value)} data-testid="rev-f-months" />}
        </Field>
        <Field label={t('rev.f.reason')} required error={errs.reason}>
          {(id, d) => <Textarea id={id} aria-describedby={d} rows={3} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="rev-f-reason" />}
        </Field>
      </div>
    </Modal>
  );
}

/** Calendar months with the month-end clamp the server uses (31 Aug + 6 → 28 Feb). */
export function addMonths(isoDate: string, months: number) {
  const [y, m, d] = isoDate.split('-').map(Number) as [number, number, number];
  const total = m - 1 + months;
  const ty = y + Math.floor(total / 12), tm = ((total % 12) + 12) % 12;
  const last = new Date(Date.UTC(ty, tm + 1, 0)).getUTCDate();
  return `${ty}-${String(tm + 1).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`;
}
