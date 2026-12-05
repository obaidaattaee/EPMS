import { useEffect, useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { BellRing, CalendarDays, Calculator, ChevronLeft, ChevronRight, PenLine, Plus, Trash2, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, CardHeader, Checkbox, Chip, Drawer, Field, IconButton, Input, Modal, ScreenState, Select, Switch, TableSkeleton, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { ConfirmModal, NameFields, useErrText, useFmt } from '../components';
import { etag, fieldErrorsOf } from '../lib';
import type { CalendarDto, ComputeDto, HolidayDto, ReminderPolicyDto, ReminderStep, ScheduledStepDto } from '../types';

const ACTIONS = ['remind', 'escalate', 'flag'] as const;
const TARGETS = ['assignee', 'owner', 'line_manager', 'department_head', 'assignee_manager', 'requester', 'register_flag'] as const;
const KIND_TONE: Record<string, string> = { attestation: 't-green', review: 't-sky', approval_sla: 't-violet', exception_expiry: 't-amber', ownership_transfer: 't-gold' };
const ACTION_TONE = { remind: 'sky', escalate: 'amber', flag: 'red' } as const;

const isoToday = () => new Date().toISOString().slice(0, 10);
const addDays = (iso: string, n: number) => { const d = new Date(`${iso}T00:00:00Z`); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10); };

/** "7 working days before the due date: remind the assignee". */
export function useStepText() {
  const { t } = useTranslation();
  return (s: ReminderStep, working: boolean, short = false) => {
    const n = Math.abs(s.offsetDays);
    const when = s.offsetDays === 0 ? t('adm.rm.onDue') : t(s.offsetDays < 0 ? (working ? 'adm.rm.beforeW' : 'adm.rm.before') : working ? 'adm.rm.afterW' : 'adm.rm.after', { count: n });
    const target = t(`adm.rm.target.${s.target}`);
    return short ? t('adm.rm.stepShort', { when, target }) : t('adm.rm.stepText', { when, action: t(`adm.rm.action.${s.action}`), target });
  };
}

export function RemindersPage() {
  const { t } = useTranslation();
  const policies = useApiQuery<ReminderPolicyDto[]>(['adm', 'reminder-policies'], '/adm/reminder-policies');
  const [editing, setEditing] = useState<ReminderPolicyDto | null>(null);
  return (
    <Page title={t('nav.reminders')} subtitle={t('adm.rm.sub')}>
      {policies.isPending ? <Card><TableSkeleton rows={5} cols={3} /></Card> : policies.error ? <Card><ScreenState kind="error" traceId={policies.error.traceId} onRetry={() => void policies.refetch()} /></Card> : (
        <div className="grid lg:grid-cols-2 gap-4" data-testid="policies">
          {policies.data!.map((p) => <PolicyCard key={p.kind} policy={p} onEdit={() => setEditing(p)} />)}
        </div>
      )}
      <CalendarCard />
      <PolicyDrawer policy={editing} onClose={() => setEditing(null)} />
    </Page>
  );
}

function PolicyCard({ policy: p, onEdit }: { policy: ReminderPolicyDto; onEdit: () => void }) {
  const { t } = useTranslation();
  const stepText = useStepText();
  const offsets = [0, ...p.steps.map((s) => s.offsetDays)];
  const min = Math.min(...offsets), max = Math.max(...offsets);
  const pos = (o: number) => (max === min ? 50 : 4 + (92 * (o - min)) / (max - min));
  const sorted = [...p.steps].sort((a, b) => a.offsetDays - b.offsetDays);
  return (
    <Card data-testid={`policy-${p.kind}`}>
      <div className="card-h">
        <span className={cn('tile sm', KIND_TONE[p.kind] ?? 't-navy')} aria-hidden><BellRing className="ic" /></span>
        <div className="flex-1 min-w-0"><h3 className="card-title">{t(`adm.rm.kind.${p.kind}`)}</h3><p className="card-sub">{t(`adm.rm.kind.${p.kind}D`)}</p></div>
        <IconButton label={t('adm.rm.editT', { name: t(`adm.rm.kind.${p.kind}`) })} onClick={onEdit} data-testid={`policy-edit-${p.kind}`}><PenLine /></IconButton>
      </div>
      <div className="card-b">
        <div className="relative h-14 mx-2" aria-hidden>
          <div className="absolute top-6 inset-x-0 h-0.5 bg-[var(--border)]" />
          <div className="absolute top-3 flex flex-col items-center -translate-x-1/2 rtl:translate-x-1/2" style={{ insetInlineStart: `${pos(0)}%` }}>
            <span className="w-3 h-3 rounded-full bg-[var(--text)] mt-2" /><span className="text-[10.5px] font-bold mt-1">{t('adm.rm.due')}</span>
          </div>
          {sorted.map((s, i) => (
            <span key={i} className={cn('absolute top-[19px] w-3 h-3 rounded-full border-2 border-[var(--surface)] -translate-x-1/2 rtl:translate-x-1/2',
              s.action === 'remind' ? 'bg-[var(--info)]' : s.action === 'escalate' ? 'bg-[var(--warning)]' : 'bg-[var(--danger)]')} style={{ insetInlineStart: `${pos(s.offsetDays)}%` }} />
          ))}
        </div>
        <ol className="flex flex-col gap-1.5 mt-2">
          {sorted.map((s, i) => (
            <li key={i} className="flex items-center gap-2 text-[13px]"><Chip tone={ACTION_TONE[s.action]} dot>{t(`adm.rm.action.${s.action}`)}</Chip><span className="min-w-0">{stepText(s, p.countWorkingDays, true)}</span></li>
          ))}
          {sorted.length === 0 && <li className="text-[13px] muted">{t('adm.rm.noSteps')}</li>}
        </ol>
        <div className="flex flex-wrap gap-2 mt-3 text-[12px]">
          {p.repeatEveryDays && <span className="tag">{t('adm.rm.repeatTag', { count: p.repeatEveryDays })}</span>}
          {p.defaultDueDays && <span className="tag">{t('adm.rm.dueTag', { count: p.defaultDueDays })}</span>}
          {p.maxMonths && <span className="tag">{t('adm.rm.maxTag', { count: p.maxMonths })}</span>}
          <span className="tag">{p.countWorkingDays ? t('adm.rm.workingDays') : t('adm.rm.calendarDays')}</span>
        </div>
      </div>
    </Card>
  );
}

function PolicyDrawer({ policy, onClose }: { policy: ReminderPolicyDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Drawer open={!!policy} onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={policy ? t('adm.rm.editT', { name: t(`adm.rm.kind.${policy.kind}`) }) : ''}>
      {policy && <PolicyForm key={`${policy.kind}-${policy.version}`} policy={policy} onClose={onClose} />}
    </Drawer>
  );
}

function PolicyForm({ policy, onClose }: { policy: ReminderPolicyDto; onClose: () => void }) {
  const { t } = useTranslation();
  const err = useErrText();
  const fmt = useFmt();
  const stepText = useStepText();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const [form, setForm] = useState({ ...policy, steps: policy.steps.map((s) => ({ ...s })) });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [preview, setPreview] = useState<ScheduledStepDto[] | null>(null);
  const due = addDays(isoToday(), form.defaultDueDays ?? 30);
  const setStep = (i: number, patch: Partial<ReminderStep>) => setForm({ ...form, steps: form.steps.map((s, j) => (j === i ? { ...s, ...patch } : s)) });

  const local = useMemo(() => {
    const e: Record<string, string> = {};
    form.steps.forEach((s, i) => {
      if (!Number.isInteger(s.offsetDays) || s.offsetDays < -365 || s.offsetDays > 365) e[`steps[${i}]`] = 'offset_out_of_range';
      else if ((s.action === 'escalate' && s.offsetDays <= 0) || (s.action === 'flag' && s.offsetDays < 0)) e[`steps[${i}]`] = 'escalation_before_due';
      else if (form.steps.slice(0, i).some((p) => p.offsetDays === s.offsetDays && p.action === s.action && p.target === s.target)) e[`steps[${i}]`] = 'duplicate_step';
    });
    if (form.repeatEveryDays !== null && (form.repeatEveryDays < 1 || form.repeatEveryDays > 60)) e.repeatEveryDays = '1–60';
    if (form.defaultDueDays !== null && (form.defaultDueDays < 1 || form.defaultDueDays > 365)) e.defaultDueDays = '1–365';
    if (form.maxMonths !== null && (form.maxMonths < 1 || form.maxMonths > 60)) e.maxMonths = '1–60';
    return e;
  }, [form]);

  // The schedule preview comes from the server, so it uses the tenant's working days and holidays.
  useEffect(() => {
    if (Object.keys(local).length) { setPreview(null); return; }
    const h = setTimeout(() => {
      api.post<ScheduledStepDto[]>('/adm/reminder-policies/preview', { steps: form.steps, repeatEveryDays: form.repeatEveryDays, countWorkingDays: form.countWorkingDays, due })
        .then(setPreview).catch(() => setPreview(null));
    }, 350);
    return () => clearTimeout(h);
  }, [form.steps, form.repeatEveryDays, form.countWorkingDays, due, local]);

  const save = async () => {
    setErrors(local);
    if (Object.keys(local).length) return;
    setBusy(true);
    try {
      await api.put(`/adm/reminder-policies/${policy.kind}`, { steps: form.steps, repeatEveryDays: form.repeatEveryDays, defaultDueDays: form.defaultDueDays, countWorkingDays: form.countWorkingDays, maxMonths: form.maxMonths }, etag(policy.version));
      toast.success(t('adm.saved'));
      await qc.invalidateQueries({ queryKey: ['adm'] });
      onClose();
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };
  const shown = { ...local, ...errors };
  const num = (v: string) => (v.trim() === '' ? null : Number(v));

  return (
    <div className="flex flex-col gap-4" data-testid="policy-form">
      <fieldset>
        <legend className="label mb-2">{t('adm.rm.steps')}</legend>
        <ul className="flex flex-col gap-2">
          {form.steps.map((s, i) => (
            <li key={i} className="p-3 rounded-lg border border-[var(--border)]" data-testid="policy-step">
              <div className="grid grid-cols-[90px_1fr_1fr_auto] gap-2 items-center">
                <Input inputSize="sm" type="number" aria-label={t('adm.rm.offset', { n: i + 1 })} value={s.offsetDays} onChange={(e) => setStep(i, { offsetDays: Number(e.target.value) })} />
                <Select className="input-sm" aria-label={t('adm.rm.actionN', { n: i + 1 })} value={s.action} onChange={(e) => setStep(i, { action: e.target.value as ReminderStep['action'] })} options={ACTIONS.map((a) => ({ value: a, label: t(`adm.rm.action.${a}`) }))} />
                <Select className="input-sm" aria-label={t('adm.rm.targetN', { n: i + 1 })} value={s.target} onChange={(e) => setStep(i, { target: e.target.value })} options={TARGETS.map((a) => ({ value: a, label: t(`adm.rm.target.${a}`) }))} />
                <IconButton tone="danger" label={t('adm.rm.removeStep', { n: i + 1 })} onClick={() => setForm({ ...form, steps: form.steps.filter((_, j) => j !== i) })}><X /></IconButton>
              </div>
              <p className="text-[12px] muted mt-1.5">{stepText(s, form.countWorkingDays)}</p>
              {shown[`steps[${i}]`] && <p className="err" role="alert">{err(shown[`steps[${i}]`])}</p>}
            </li>
          ))}
        </ul>
        <Button size="sm" variant="secondary" className="mt-2" icon={<Plus />} disabled={form.steps.length >= 12}
          onClick={() => setForm({ ...form, steps: [...form.steps, { offsetDays: 1, anchor: 'due', action: 'remind', target: 'assignee' }] })} data-testid="step-add">{t('adm.rm.addStep')}</Button>
        <p className="help mt-1">{t('adm.rm.offsetHelp')}</p>
      </fieldset>
      <div className="grid grid-cols-3 gap-3">
        <Field label={t('adm.rm.repeat')} optionalLabel={t('common.optional')} error={err(shown.repeatEveryDays)}>{(id, d) => <Input id={id} aria-describedby={d} type="number" value={form.repeatEveryDays ?? ''} onChange={(e) => setForm({ ...form, repeatEveryDays: num(e.target.value) })} />}</Field>
        <Field label={t('adm.rm.defaultDue')} optionalLabel={t('common.optional')} error={err(shown.defaultDueDays)}>{(id, d) => <Input id={id} aria-describedby={d} type="number" value={form.defaultDueDays ?? ''} onChange={(e) => setForm({ ...form, defaultDueDays: num(e.target.value) })} data-testid="policy-due" />}</Field>
        <Field label={t('adm.rm.maxMonths')} optionalLabel={t('common.optional')} error={err(shown.maxMonths)}>{(id, d) => <Input id={id} aria-describedby={d} type="number" value={form.maxMonths ?? ''} onChange={(e) => setForm({ ...form, maxMonths: num(e.target.value) })} />}</Field>
      </div>
      <Switch label={t('adm.rm.countWorking')} checked={form.countWorkingDays} onChange={(e) => setForm({ ...form, countWorkingDays: e.target.checked })} />
      <div className="p-3 rounded-xl bg-[var(--surface-2)]" data-testid="policy-preview">
        <div className="text-[12px] font-bold muted">{t('adm.rm.previewT', { date: fmt.day(due) })}</div>
        {preview === null ? <p className="text-[13px] muted mt-1">{Object.keys(local).length ? t('adm.rm.previewFix') : t('state.loading')}</p> : preview.length === 0 ? <p className="text-[13px] muted mt-1">{t('adm.rm.noSteps')}</p> : (
          <ol className="flex flex-col gap-1 mt-2" aria-live="polite">
            {preview.map((p, i) => (
              <li key={i} className="flex gap-2 text-[12.5px]"><span className="font-semibold whitespace-nowrap">{fmt.day(p.date, { weekday: 'short', day: 'numeric', month: 'short' })}</span>
                <span className="text-2">{p.repeat ? t('adm.rm.repeatLine', { action: t(`adm.rm.action.${p.step.action}`), target: t(`adm.rm.target.${p.step.target}`) }) : `${t(`adm.rm.action.${p.step.action}`)} · ${t(`adm.rm.target.${p.step.target}`)}`}</span></li>
            ))}
          </ol>
        )}
      </div>
      <Callout>{t('adm.rm.appliesNew')}</Callout>
      <div className="flex gap-2 justify-end border-t border-[var(--border)] pt-4">
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} onClick={() => void save()} data-testid="policy-save">{t('common.save')}</Button>
      </div>
    </div>
  );
}

/* ---------- Working calendar ---------- */

function CalendarCard() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const err = useErrText();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const [year, setYear] = useState<number | null>(null);
  const cal = useApiQuery<CalendarDto>(['adm', 'calendar', year], `/adm/calendar${year ? `?year=${year}` : ''}`);
  const c = cal.data;
  const [form, setForm] = useState<{ timeZone: string; workingDays: number[]; display: CalendarDto['display'] } | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [adding, setAdding] = useState(false);
  const [del, setDel] = useState<HolidayDto | null>(null);
  useEffect(() => { if (c) setForm({ timeZone: c.timeZone, workingDays: [...c.workingDays].sort(), display: c.display }); }, [c]);
  const dirty = !!c && !!form && (form.timeZone !== c.timeZone || form.display !== c.display || [...form.workingDays].sort().join() !== [...c.workingDays].sort().join());
  const refresh = () => qc.invalidateQueries({ queryKey: ['adm', 'calendar'] });

  const save = async () => {
    if (!c || !form) return;
    if (form.workingDays.length === 0) { setErrors({ workingDays: 'working_days_min' }); return; }
    setBusy(true);
    try { await api.put('/adm/calendar', form, etag(c.version)); setErrors({}); toast.success(t('adm.saved')); await refresh(); } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };
  const removeHoliday = async () => {
    if (!del) return;
    setBusy(true);
    try { await api.delete(`/adm/calendar/holidays/${del.id}`); toast.success(t('adm.deleted')); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); setDel(null); }
  };

  return (
    <Card className="mt-4" data-testid="calendar-card">
      <CardHeader title={t('adm.rm.calendar')} subtitle={t('adm.rm.calendarSub')} icon={<CalendarDays />}
        actions={<Button size="sm" variant="primary" disabled={!dirty} loading={busy} onClick={() => void save()} data-testid="calendar-save">{t('common.save')}</Button>} />
      {cal.isPending || !form ? <TableSkeleton rows={4} cols={4} /> : cal.error ? <ScreenState kind="error" traceId={cal.error.traceId} onRetry={() => void cal.refetch()} /> : c && (
        <div className="card-b grid lg:grid-cols-2 gap-6">
          <div className="flex flex-col gap-4">
            <fieldset>
              <legend className="label mb-2">{t('adm.rm.workingDaysL')}</legend>
              <div className="flex flex-wrap gap-2" data-testid="working-days">
                {[0, 1, 2, 3, 4, 5, 6].map((d) => {
                  const on = form.workingDays.includes(d);
                  return (
                    <button key={d} type="button" aria-pressed={on} title={fmt.weekday(d, 'long')} onClick={() => setForm({ ...form, workingDays: on ? form.workingDays.filter((x) => x !== d) : [...form.workingDays, d] })}
                      className={cn('h-9 min-w-12 px-3 rounded-full border text-[13px] font-semibold', on ? 'bg-[var(--green-dark)] text-white border-transparent' : 'border-[var(--border)] text-2')}>{fmt.weekday(d)}</button>
                  );
                })}
              </div>
              {errors.workingDays && <p className="err mt-1" role="alert">{err(errors.workingDays)}</p>}
            </fieldset>
            <Field label={t('adm.rm.timeZone')} help={t('adm.org.timeZoneHelp')} error={err(errors.timeZone)}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={form.timeZone} onChange={(e) => setForm({ ...form, timeZone: e.target.value })} />}</Field>
            <Field label={t('adm.rm.display')} help={t('adm.rm.displayHelp')}>{(id, d) => (
              <Select id={id} aria-describedby={d} value={form.display} onChange={(e) => setForm({ ...form, display: e.target.value as CalendarDto['display'] })}
                options={(['both', 'gregorian', 'hijri'] as const).map((x) => ({ value: x, label: t(`adm.rm.display.${x}`) }))} />
            )}</Field>
            <ComputeTool />
          </div>
          <div>
            <div className="flex items-center gap-2 mb-2">
              <h3 className="font-semibold flex-1">{t('adm.rm.holidays', { year: c.year })}</h3>
              <IconButton label={t('adm.rm.prevYear')} onClick={() => setYear(c.year - 1)}><ChevronLeft className="flip-rtl" /></IconButton>
              <IconButton label={t('adm.rm.nextYear')} onClick={() => setYear(c.year + 1)}><ChevronRight className="flip-rtl" /></IconButton>
              <Button size="sm" icon={<Plus />} onClick={() => setAdding(true)} data-testid="holiday-add">{t('adm.rm.addHoliday')}</Button>
            </div>
            {c.holidays.length === 0 ? <p className="text-[13px] muted">{t('adm.rm.noHolidays')}</p> : (
              <ul className="flex flex-col gap-2" data-testid="holidays">
                {c.holidays.map((h) => (
                  <li key={`${h.id}-${h.from}`} className="flex items-center gap-3 p-2.5 rounded-lg border border-[var(--border)]">
                    <span className="tile sm t-gold" aria-hidden><CalendarDays className="ic" /></span>
                    <div className="flex-1 min-w-0">
                      <div className="text-[13px] font-semibold truncate">{L(h.nameEn, h.nameAr)}</div>
                      <div className="text-[12px] muted">{h.from === h.to ? fmt.day(h.from) : t('adm.rm.range', { from: fmt.day(h.from), to: fmt.day(h.to) })}</div>
                    </div>
                    {h.recurringHijri && <Chip tone="teal" dot={false}>{t('adm.rm.hijriRecurring')}</Chip>}
                    {h.projected ? <Chip tone="outline" dot={false}>{t('adm.rm.projected')}</Chip>
                      : <IconButton tone="danger" label={t('adm.rm.removeHoliday', { name: L(h.nameEn, h.nameAr) })} onClick={() => setDel(h)}><Trash2 /></IconButton>}
                  </li>
                ))}
              </ul>
            )}
          </div>
        </div>
      )}
      {adding && <HolidayModal year={c?.year ?? new Date().getFullYear()} onClose={() => setAdding(false)} onSaved={() => void refresh()} />}
      <ConfirmModal open={!!del} danger busy={busy} title={t('adm.deleteT', { name: del ? L(del.nameEn, del.nameAr) : '' })} body={t('adm.rm.holidayDeleteD')} confirmLabel={t('common.delete')} onClose={() => setDel(null)} onConfirm={() => void removeHoliday()} />
    </Card>
  );
}

function HolidayModal({ year, onClose, onSaved }: { year: number; onClose: () => void; onSaved: () => void }) {
  const { t } = useTranslation();
  const err = useErrText();
  const onError = useApiErrorToast();
  const [form, setForm] = useState({ nameEn: '', nameAr: '', from: `${year}-01-01`, to: `${year}-01-01`, recurringHijri: false });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const save = async () => {
    const e: Record<string, string> = {};
    if (!form.nameEn.trim()) e.nameEn = 'required';
    if (!form.nameAr.trim()) e.nameAr = 'required';
    if (!form.from || !form.to || form.to < form.from) e.to = 'date_order';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try { await api.post('/adm/calendar/holidays', { ...form, nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() }); toast.success(t('adm.saved')); onSaved(); onClose(); }
    catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={t('adm.rm.addHoliday')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="holiday-save">{t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <NameFields en={form.nameEn} ar={form.nameAr} onEn={(v) => setForm({ ...form, nameEn: v })} onAr={(v) => setForm({ ...form, nameAr: v })} errors={{ en: err(errors.nameEn), ar: err(errors.nameAr) }} testId="holiday-name" />
        <Field label={t('adm.rm.from')} required error={err(errors.from)}>{(id, d) => <Input id={id} aria-describedby={d} type="date" value={form.from} onChange={(e) => setForm({ ...form, from: e.target.value, to: form.to < e.target.value ? e.target.value : form.to })} />}</Field>
        <Field label={t('adm.rm.to')} required error={err(errors.to)}>{(id, d) => <Input id={id} aria-describedby={d} type="date" value={form.to} invalid={!!errors.to} onChange={(e) => setForm({ ...form, to: e.target.value })} />}</Field>
      </div>
      <div className="mt-4"><Checkbox label={t('adm.rm.hijriRecurringL')} checked={form.recurringHijri} onChange={(e) => setForm({ ...form, recurringHijri: e.target.checked })} /></div>
      <p className="help mt-1">{t('adm.rm.hijriHelp')}</p>
    </Modal>
  );
}

function ComputeTool() {
  const { t, i18n } = useTranslation();
  const [from, setFrom] = useState(isoToday());
  const [add, setAdd] = useState(5);
  const [result, setResult] = useState<ComputeDto | null>(null);
  const [busy, setBusy] = useState(false);
  const onError = useApiErrorToast();
  const run = async () => {
    setBusy(true);
    try { setResult(await api.get<ComputeDto>(`/adm/calendar/compute?from=${from}&add=${add}&workingDays=true`)); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <div className="p-3 rounded-xl bg-[var(--surface-2)]" data-testid="compute-tool">
      <div className="text-[12px] font-bold muted flex items-center gap-1"><Calculator className="w-3.5 h-3.5" aria-hidden />{t('adm.rm.computeT')}</div>
      <div className="flex gap-2 items-end mt-2 flex-wrap">
        <Field label={t('adm.rm.from')}>{(id) => <Input id={id} inputSize="sm" type="date" value={from} onChange={(e) => setFrom(e.target.value)} />}</Field>
        <Field label={t('adm.rm.addWorking')}>{(id) => <Input id={id} inputSize="sm" type="number" className="w-24" value={add} onChange={(e) => setAdd(Number(e.target.value))} />}</Field>
        <Button size="sm" loading={busy} onClick={() => void run()}>{t('adm.rm.compute')}</Button>
      </div>
      {result && <p className="text-[13px] mt-2 font-semibold" role="status">{i18n.language === 'ar' ? result.textAr : result.textEn}</p>}
    </div>
  );
}
