import { useState, type ReactElement } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Archive, Check, GitBranch, PenLine } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api } from '@epms/api-client';
import { Button, Callout, Chip, Field, Input, Modal, RadioCards, Textarea, toast, type ChipTone } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../iam/lib';
import { useFmt } from '../adm/components';
import { useNum } from '../pub/lib';
import type { OutcomeResult, ReviewOutcome, ReviewRow } from './types';

export const REV_KEY = ['rev'] as const;

/** The API takes at most this many cycles per Remind call (M13 §5); larger sets go in several calls. */
export const REMIND_BATCH = 200;
/** Above this many distinct owners, Remind owners asks first (M13 §7.1). */
export const REMIND_CONFIRM_ABOVE = 50;

/** A row can be reminded when its cycle is open and no outcome is pending. */
export const isRemindable = (r: ReviewRow) => !!r.cycleId && !r.pendingOutcome;

/**
 * What Remind owners acts on (M13 §7.1): the selected rows, or — with nothing selected — every overdue row. Returns the cycle ids in
 * batches of {@link REMIND_BATCH} and the number of distinct owners (for the confirm step).
 */
export function remindPlan(rows: readonly ReviewRow[], selected: ReadonlySet<string>): { batches: string[][]; cycles: number; owners: number } {
  const pick = rows.filter((r) => isRemindable(r) && (selected.size ? selected.has(r.cycleId!) : r.daysLeft < 0));
  const ids = pick.map((r) => r.cycleId!);
  const batches: string[][] = [];
  for (let i = 0; i < ids.length; i += REMIND_BATCH) batches.push(ids.slice(i, i + REMIND_BATCH));
  return { batches, cycles: ids.length, owners: new Set(pick.map((r) => r.owner?.id ?? `-${r.cycleId}`)).size };
}

/** "d90" → 90; other stages → null. */
export const stageDays = (stage: string) => (/^d(\d+)$/.exec(stage) ? Number(stage.slice(1)) : null);

/** Reminder stage chip (M13 §7.1): which reminder already went out, Due, Escalated, or Not started. */
export function StageChip({ stage, daysLeft, pending }: { stage: string; daysLeft: number; pending?: ReviewOutcome | null }) {
  const { t } = useTranslation();
  const num = useNum();
  if (pending) {
    return <Chip tone={pending === 'retire' ? 'amber' : 'sky'} data-testid="rev-stage" data-stage={`pending-${pending}`}>{t(`rev.pending.${pending}`)}</Chip>;
  }
  const n = stageDays(stage);
  const [tone, label]: [ChipTone, string] =
    stage === 'escalated' ? ['red', t('rev.stage.escalated')]
      : stage === 'due' ? [daysLeft < 0 ? 'red' : 'amber', t(daysLeft < 0 ? 'rev.stage.overdueSent' : 'rev.stage.due')]
        : n !== null ? [n <= 30 ? 'amber' : n <= 60 ? 'sky' : 'slate', t('rev.stage.sent', { n: num(n) })]
          : ['grey', t('rev.stage.none')];
  return <Chip tone={tone} data-testid="rev-stage" data-stage={stage}>{label}</Chip>;
}

/** "Overdue 6 d" in red, "In 12 d" in amber under 30 days, else plain. */
export function DueText({ date, daysLeft, testId = 'rev-due' }: { date: string; daysLeft: number; testId?: string }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const tone = daysLeft < 0 ? 'c-danger' : daysLeft <= 30 ? 'text-[var(--warning-ink)]' : '';
  return (
    <div data-testid={testId} data-days={daysLeft}>
      <div className={`text-[12.5px] font-semibold ${tone}`}>
        {daysLeft < 0 ? t('rev.due.overdue', { count: -daysLeft }) : daysLeft === 0 ? t('rev.due.today') : t('rev.due.in', { count: daysLeft })}
      </div>
      <div className="text-[11px] muted">{fmt.day(date)}</div>
    </div>
  );
}

export interface OutcomeTarget { cycleId: string; code: string; titleEn: string; titleAr: string | null }

const OPTIONS: { value: ReviewOutcome; icon: ReactElement }[] = [
  { value: 'no_change', icon: <Check /> }, { value: 'minor', icon: <PenLine /> }, { value: 'major', icon: <GitBranch /> }, { value: 'retire', icon: <Archive /> },
];

/**
 * Record outcome (M13 §7.2): No change resets the date; Minor and Major open a draft (completed when it is published); Retire needs notes and
 * starts M09's retirement with its 10-minute undo, plus the typed count when more than 500 people would be affected (BR-24).
 */
export function OutcomeModal({ target, onClose }: { target: OutcomeTarget; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const today = new Date().toLocaleDateString('en-CA');
  const [outcome, setOutcome] = useState<ReviewOutcome>('no_change');
  const [notes, setNotes] = useState('');
  const [effective, setEffective] = useState(today);
  const [mass, setMass] = useState<number | null>(null);
  const [typed, setTyped] = useState('');
  const [fieldErr, setFieldErr] = useState<Record<string, string>>({});
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const retire = outcome === 'retire';

  const undoRetire = async () => {
    try { await api.post(`/reviews/cycles/${target.cycleId}/undo-retire`, {}); toast.success(t('rev.o.undone')); await qc.invalidateQueries({ queryKey: REV_KEY }); }
    catch (e) { onError(e); }
  };

  const submit = async () => {
    if (retire && !notes.trim()) { setFieldErr({ notes: t('rev.err.review_notes_required') }); return; }
    setBusy(true); setErr(null); setFieldErr({});
    try {
      const r = await api.post<OutcomeResult>(`/reviews/cycles/${target.cycleId}/outcome`, {
        outcome, notes: notes.trim() || null, retireEffectiveDate: retire ? effective : null, massConfirm: retire && mass !== null ? Number(typed) : null,
      });
      await qc.invalidateQueries({ queryKey: REV_KEY });
      onClose();
      if (outcome === 'no_change') toast.success(t('rev.o.savedNone', { date: r.nextReviewDate ? fmt.day(r.nextReviewDate) : '—', count: r.frequencyMonths }));
      else if (retire) toast.info(t('rev.o.retired'), { duration: 9000, undo: { label: t('rev.o.undo'), onUndo: () => void undoRetire() } });
      else toast.success(t('rev.o.draft', { code: r.documentCode }), { duration: 9000, undo: { label: t('rev.o.openDraft'), onUndo: () => void navigate({ to: '/documents/$code/edit', params: { code: r.documentCode } }) } });
    } catch (e) {
      if (e instanceof ApiError && e.code === 'mass_confirmation_required') {
        setMass(Number(e.fieldErrors.count?.[0] ?? 0));
        setErr(null);
      } else if (e instanceof ApiError && e.status === 400 && Object.keys(e.fieldErrors).length) {
        setFieldErr(Object.fromEntries(Object.entries(e.fieldErrors).map(([k, v]) => [k, t(`rev.err.${v[0]}`, { defaultValue: v[0] })])));
      } else if (e instanceof ApiError && (e.status === 409 || e.status === 403 || e.status === 422)) {
        setErr(t(`rev.err.${e.code}`, { defaultValue: e.message }));
      } else onError(e);
    } finally { setBusy(false); }
  };

  const blocked = busy || (retire && mass !== null && Number(typed) !== mass);
  return (
    <Modal open size="lg" onOpenChange={(o) => !o && onClose()} title={t('rev.o.title')} closeLabel={t('common.cancel')}
      description={<><span className="ltr">{target.code}</span> · {L(target.titleEn, target.titleAr)}</>}
      footer={<>
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant={retire ? 'danger' : 'primary'} loading={busy} disabled={blocked} onClick={() => void submit()} data-testid="rev-o-save">{t(retire ? 'rev.o.retireBtn' : 'common.save')}</Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="rev-outcome-modal">
        {err && <div data-testid="rev-o-error"><Callout icon={<AlertTriangle className="c-danger" />}>{err}</Callout></div>}
        <RadioCards name="rev-outcome" label={t('rev.o.title')} columns={2} value={outcome} onChange={(v) => { setOutcome(v as ReviewOutcome); setMass(null); setTyped(''); }}
          options={OPTIONS.map((o) => ({ value: o.value, icon: o.icon, title: t(`rev.o.${o.value}`), description: t(`rev.o.${o.value}D`) }))} />
        <Field label={t('rev.o.notes')} required={retire} error={fieldErr.notes}>
          {(id) => <Textarea id={id} rows={3} value={notes} placeholder={t(retire ? 'rev.o.notesRetirePh' : 'rev.o.notesPh')} onChange={(e) => setNotes(e.target.value)} data-testid="rev-o-notes" />}
        </Field>
        {retire && (
          <Field label={t('rev.o.effective')} required>
            {(id) => <Input id={id} type="date" min={today} value={effective} onChange={(e) => setEffective(e.target.value)} data-testid="rev-o-date" />}
          </Field>
        )}
        {retire && mass !== null && (
          <Field label={t('rev.o.massLabel', { n: num(mass) })} required help={t('rev.o.massHelp')}>
            {(id) => <Input id={id} inputMode="numeric" dir="ltr" value={typed} onChange={(e) => setTyped(e.target.value.replace(/\D/g, ''))} data-testid="rev-o-mass" />}
          </Field>
        )}
      </div>
    </Modal>
  );
}
