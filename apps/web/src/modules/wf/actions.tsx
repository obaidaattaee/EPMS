import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, CalendarClock, Send, Stamp, Trash2, UserRoundPlus, Zap } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, Chip, Field, IconButton, Input, Modal, ScreenState, Select, Switch, TableSkeleton, Textarea, toast } from '@epms/ui';
import { useBilingual, useApiErrorToast } from '../iam/lib';
import { useFmt } from '../adm/components';
import { PeoplePicker } from '../authoring/components';
import { checkLabel } from '../authoring/lib';
import type { EditorPanelProps } from '../authoring/slots';
import { useSession } from '../../lib/session';
import { PersonLine } from './components';
import { submitFailure, WF_KEY } from './lib';
import type { DelegationView, LatestApproval, SimulationResult, SubmissionPreview } from './types';
import type { DocumentDetail } from '../lib/types';

const CHANGE_CLASSES = ['major', 'minor', 'editorial'] as const;
export const MIN_JUSTIFICATION = 20;

/** Label of a submission blocker code from the API ("check:metadata", "metadata:owner_unit", "effective_date_missing"). */
export function useBlockerLabel(clauses?: EditorPanelProps['view']['clauses'], fields?: readonly { key: string; labelEn: string; labelAr: string }[]) {
  const { t } = useTranslation();
  const L = useBilingual();
  return (code: string) => {
    if (code.startsWith('check:')) return checkLabel(t, code.slice(6), clauses);
    if (code.startsWith('metadata:')) {
      // The custom field's label in the reader's language, not its key (FS-M08-3).
      const key = code.slice(9);
      const f = fields?.find((x) => x.key === key);
      return t('wf.blk.metadata', { field: f ? L(f.labelEn, f.labelAr) : key });
    }
    return t(`wf.blk.${code}`);
  };
}

/** Editor header action (M08 §7.5): "Submit for approval" on a draft, "In review · open task" once submitted. */
export function SubmitAction({ view }: EditorPanelProps) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const status = view.version.status;
  const latest = useApiQuery<LatestApproval | null>([...WF_KEY, 'latest', view.version.id], `/wf/subjects/${view.version.id}/latest`, { enabled: status !== 'draft', retry: false });
  if (status === 'in_review') {
    const code = latest.data?.taskCode;
    return code
      ? <Link to="/approvals/$taskId" params={{ taskId: code }} className="btn btn-secondary btn-sm" data-testid="open-approval"><Stamp className="ic" aria-hidden />{t('wf.sub.openTask')}</Link>
      : <Chip tone="amber" data-testid="in-review">{t('wf.sub.inReview')}</Chip>;
  }
  if (status !== 'draft' || !view.canEdit) return null;
  return (
    <>
      <Button size="sm" variant="primary" icon={<Send className="flip-rtl" />} onClick={() => setOpen(true)} data-testid="submit-approval">{t('wf.sub.button')}</Button>
      {open && <SubmitDialog versionId={view.version.id} documentCode={view.document.code} clauses={view.clauses} onClose={() => setOpen(false)} />}
    </>
  );
}

function SubmitDialog({ versionId, documentCode, clauses, onClose }: { versionId: string; documentCode: string; clauses?: EditorPanelProps['view']['clauses']; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const doc = useApiQuery<DocumentDetail>(['lib', 'doc', documentCode], `/lib/documents/${encodeURIComponent(documentCode)}`, { retry: false });
  const blockerLabel = useBlockerLabel(clauses, doc.data?.custom);
  const [changeClass, setChangeClass] = useState<string>('');
  const [fast, setFast] = useState(false);
  const qs = `versionId=${versionId}${changeClass ? `&changeClass=${changeClass}` : ''}&fastTrack=${fast}`;
  const preview = useApiQuery<SubmissionPreview>([...WF_KEY, 'preview', versionId, changeClass, fast], `/wf/submissions/preview?${qs}`, { placeholderData: (p) => p });
  const [summaryEn, setSummaryEn] = useState<string | null>(null);
  const [summaryAr, setSummaryAr] = useState<string | null>(null);
  const [effective, setEffective] = useState('');
  const [justification, setJustification] = useState('');
  const [blockers, setBlockers] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<{ message: string; traceId?: string } | null>(null);
  const [key] = useState(() => crypto.randomUUID());
  const p = preview.data;

  useEffect(() => {
    if (!p) return;
    if (!changeClass && (p.changeClass ?? p.suggestedChangeClass)) setChangeClass(p.changeClass ?? p.suggestedChangeClass ?? '');
    if (summaryEn === null) setSummaryEn(p.changeSummaryEn ?? '');
    if (summaryAr === null) setSummaryAr(p.changeSummaryAr ?? '');
  }, [p, changeClass, summaryEn, summaryAr]);

  const masterAr = p?.masterLanguage === 'ar';
  const summaryOk = masterAr ? !!summaryAr?.trim() : !!summaryEn?.trim();
  const justOk = !fast || justification.trim().length >= MIN_JUSTIFICATION;
  // Content blockers come from the preview; the form's own fields are checked here so the list updates as the author types.
  const shown = useMemo(() => {
    const fromApi = (blockers ?? p?.blockers ?? []).filter((b) => !['effective_date_missing', 'change_summary_missing', 'change_class_missing'].includes(b));
    const local = [...(!effective ? ['effective_date_missing'] : []), ...(!summaryOk ? ['change_summary_missing'] : []), ...(!changeClass ? ['change_class_missing'] : [])];
    return [...fromApi, ...local];
  }, [blockers, p, effective, summaryOk, changeClass]);
  const canSubmit = shown.length === 0 && justOk && !!p?.templateId;

  const submit = async () => {
    setBusy(true); setFailure(null);
    try {
      await api.post('/wf/submissions', {
        versionId, changeSummaryEn: summaryEn?.trim() || null, changeSummaryAr: summaryAr?.trim() || null, changeClass, effectiveDate: effective,
        fastTrack: fast, justification: fast ? justification.trim() : null,
      }, key);
      toast.success(t('wf.sub.done', { name: L(p?.templateNameEn ?? '', p?.templateNameAr ?? '') }));
      await Promise.all([qc.invalidateQueries({ queryKey: WF_KEY }), qc.invalidateQueries({ queryKey: ['nav-badge'] }), qc.invalidateQueries()]);
      onClose();
      void navigate({ to: '/documents/$code', params: { code: documentCode } });
    } catch (e) {
      if (e instanceof ApiError && e.code === 'submission_blocked') setBlockers(e.fieldErrors.blockers ?? []);
      else { setFailure(submitFailure(e, t('wf.sub.failed'))); onError(e); } // shown in the dialog too: a toast can be missed behind it
    } finally { setBusy(false); }
  };

  return (
    <Modal open size="lg" onOpenChange={(o) => !o && onClose()} title={t('wf.sub.title')} description={t('wf.sub.desc')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" icon={<Send className="flip-rtl" />} disabled={!canSubmit} loading={busy} onClick={() => void submit()} data-testid="submit-confirm">{t('wf.sub.confirm')}</Button></>}>
      {preview.isPending ? <TableSkeleton rows={3} cols={2} /> : preview.error ? <ScreenState kind="error" traceId={preview.error.traceId} onRetry={() => void preview.refetch()} /> : (
        <div className="flex flex-col gap-4" data-testid="submit-dialog">
          <div className="grid sm:grid-cols-2 gap-4">
            <Field label={t('wf.sub.changeClass')} required>{(id) => <Select id={id} value={changeClass} onChange={(e) => { setChangeClass(e.target.value); setBlockers(null); }} data-testid="sub-class"
              options={[{ value: '', label: t('wf.select') }, ...CHANGE_CLASSES.map((c) => ({ value: c, label: t(`ver.cc.${c}`) }))]} />}</Field>
            <Field label={t('wf.sub.effective')} required help={t('wf.sub.effectiveHelp')}>{(id, d) => <Input id={id} aria-describedby={d} type="date" value={effective} min={new Date().toISOString().slice(0, 10)} onChange={(e) => { setEffective(e.target.value); setBlockers(null); }} data-testid="sub-effective" />}</Field>
          </div>
          <Field label={t('wf.sub.summaryEn')} required={!masterAr}>{(id) => <Textarea id={id} rows={2} dir="ltr" value={summaryEn ?? ''} onChange={(e) => setSummaryEn(e.target.value)} data-testid="sub-summary-en" />}</Field>
          <Field label={t('wf.sub.summaryAr')} required={masterAr}>{(id) => <Textarea id={id} rows={2} dir="rtl" lang="ar" value={summaryAr ?? ''} onChange={(e) => setSummaryAr(e.target.value)} data-testid="sub-summary-ar" />}</Field>
          <Switch label={t('wf.sub.fast')} checked={fast} onChange={(e) => { setFast(e.target.checked); setBlockers(null); }} data-testid="sub-fast" />
          {fast && (
            <Field label={t('wf.sub.justification')} required help={t('wf.sub.justificationHelp', { n: MIN_JUSTIFICATION, len: justification.trim().length })}
              error={justification && !justOk ? t('wf.sub.justificationShort', { n: MIN_JUSTIFICATION }) : undefined}>
              {(id, d) => <Textarea id={id} aria-describedby={d} rows={2} value={justification} onChange={(e) => setJustification(e.target.value)} invalid={!!justification && !justOk} data-testid="sub-justification" />}
            </Field>
          )}
          {failure && (
            <div role="alert" data-testid="sub-error" className="flex items-start gap-2 rounded-xl border border-[var(--danger)] bg-[var(--danger-soft)] p-3 text-[13px]">
              <AlertTriangle className="c-danger w-4 h-4 mt-0.5 shrink-0" aria-hidden />
              <div>{failure.message}{failure.traceId && <div className="muted text-[12px] mt-1">{t('state.traceId')}: <span className="font-mono" dir="ltr">{failure.traceId}</span></div>}</div>
            </div>
          )}
          {shown.length > 0 && (
            <div data-testid="sub-blockers"><Callout icon={<AlertTriangle className="c-warning" />}>
              <div className="font-semibold text-[13px]">{t('wf.sub.blockers', { count: shown.length })}</div>
              <ul className="list-disc ps-5 text-[12.5px] mt-1">{shown.map((b) => <li key={b} data-code={b}>{blockerLabel(b)}</li>)}</ul>
            </Callout></div>
          )}
          {p?.route && <RoutePreview route={p.route} name={L(p.templateNameEn ?? '', p.templateNameAr ?? '')} fast={fast} />}
        </div>
      )}
    </Modal>
  );
}

/** Who the version goes to, resolved now (step order, people, estimate). */
export function RoutePreview({ route, name, fast }: { route: SimulationResult; name: string; fast?: boolean }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  return (
    <div className="rounded-xl border border-[var(--border)] p-3" data-testid="route-preview">
      <div className="flex items-center gap-2 text-[13px] font-semibold"><Stamp className="ic" aria-hidden />{t('wf.sub.route', { name })}{fast && <Chip tone="amber" icon={<Zap />}>{t('wf.fast')}</Chip>}</div>
      <ol className="mt-2 flex flex-col gap-1.5 text-[12.5px]">
        {route.steps.map((s, i) => (
          <li key={s.nodeId} className="flex gap-2">
            <span className="w-5 h-5 rounded-full bg-[var(--surface-2)] grid place-items-center text-[11px] font-bold shrink-0">{i + 1}</span>
            <span><b>{L(s.nameEn, s.nameAr)}</b> · {s.units.flatMap((u) => u.people).map((x) => L(x.nameEn, x.nameAr)).join(', ') || <span className="c-danger">{t('wf.d.nobody')}</span>}</span>
          </li>
        ))}
      </ol>
      <div className="text-[12px] muted mt-2 flex items-center gap-1.5"><CalendarClock className="ic" aria-hidden />{t('wf.sub.estimate', { days: route.estimatedWorkingDays, date: fmt.day(route.estimatedDue) })}</div>
    </div>
  );
}

/**
 * Profile card (M08 §7.6): my delegations, add and remove. Active ones divert new approval tasks to the delegate.
 * With `userId` (Users › user drawer, config.org; G-M08-6) an administrator manages that person's delegations.
 */
export function DelegationsSection({ userId }: { userId?: string } = {}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const { me } = useSession();
  const subject = userId ?? me?.userId;
  const list = useApiQuery<DelegationView[]>([...WF_KEY, 'delegations', userId ?? 'me'], `/wf/delegations${userId ? `?userId=${userId}` : ''}`);
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<DelegationView | null>(null);
  const remove = async (d: DelegationView) => {
    try { await api.delete(`/wf/delegations/${d.id}`); toast.success(t('wf.dl.removed')); await qc.invalidateQueries({ queryKey: [...WF_KEY, 'delegations'] }); } catch (e) { onError(e); }
    setRemoving(null);
  };
  const mine = (list.data ?? []).filter((d) => d.from?.id === subject);
  const toMe = (list.data ?? []).filter((d) => d.to?.id === subject);
  return (
    <Card className="mt-4" data-testid="delegations">
      <div className="card-h">
        <span className="tile sm t-amber"><UserRoundPlus className="ic" aria-hidden /></span>
        <div className="flex-1"><h3 className="card-title">{t('wf.dl.title')}</h3><div className="card-sub">{t('wf.dl.sub')}</div></div>
        <Button size="sm" variant="secondary" icon={<UserRoundPlus />} onClick={() => setAdding(true)} data-testid="dl-add">{t('wf.dl.add')}</Button>
      </div>
      {list.isPending ? <TableSkeleton rows={2} cols={3} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : mine.length + toMe.length === 0 ? (
        <ScreenState kind="empty" title={t('wf.dl.empty')} description={t('wf.dl.emptyD')} />
      ) : (
        <ul>
          {[...mine, ...toMe].map((d) => (
            <li key={d.id} className="flex flex-wrap items-center gap-4 px-5 py-3 border-t border-[var(--border)]" data-testid="dl-row">
              <div className="flex-1 min-w-[220px]">
                <div className="text-[12px] muted">{d.from?.id === subject ? t('wf.dl.toLabel') : t('wf.dl.fromLabel')}</div>
                <PersonLine p={d.from?.id === subject ? d.to : d.from} />
              </div>
              <div className="text-[12.5px]">{t('wf.dl.range', { from: fmt.day(d.startsOn), to: fmt.day(d.endsOn) })}{d.note && <div className="muted">{d.note}</div>}</div>
              <Chip tone={d.active ? 'green' : 'grey'}>{d.active ? t('wf.dl.active') : new Date(`${d.endsOn}T23:59:59`) < new Date() ? t('wf.dl.ended') : t('wf.dl.scheduled')}</Chip>
              {d.from?.id === subject && <IconButton label={t('wf.dl.remove')} tone="danger" onClick={() => setRemoving(d)} data-testid="dl-remove"><Trash2 /></IconButton>}
            </li>
          ))}
        </ul>
      )}
      {adding && <AddDelegation fromUserId={userId} onClose={() => setAdding(false)} />}
      {removing && (
        <Modal open onOpenChange={(o) => !o && setRemoving(null)} title={t('wf.dl.remove')} description={t('wf.dl.removeD', { name: L(removing.to?.nameEn ?? '', removing.to?.nameAr ?? null) })} closeLabel={t('common.cancel')}
          footer={<><Button variant="ghost" onClick={() => setRemoving(null)}>{t('common.cancel')}</Button><Button variant="danger" onClick={() => void remove(removing)} data-testid="dl-remove-confirm">{t('wf.dl.remove')}</Button></>} />
      )}
    </Card>
  );
}

function AddDelegation({ onClose, fromUserId }: { onClose: () => void; fromUserId?: string }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const today = new Date().toISOString().slice(0, 10);
  const [to, setTo] = useState<{ id: string; label: string } | null>(null);
  const [from, setFrom] = useState(today);
  const [until, setUntil] = useState(today);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setErr(null);
    try {
      await api.post('/wf/delegations', { fromUserId: fromUserId ?? null, toUserId: to!.id, startsOn: from, endsOn: until, note: note.trim() || null });
      toast.success(t('wf.dl.saved'));
      await qc.invalidateQueries({ queryKey: [...WF_KEY, 'delegations'] });
      onClose();
    } catch (e) {
      if (e instanceof ApiError && (e.status === 422 || e.status === 409)) setErr(t(`wf.err.${e.code}`, { defaultValue: e.message }));
      else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('wf.dl.add')} description={t('wf.dl.addD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" disabled={!to || until < from} loading={busy} onClick={() => void save()} data-testid="dl-save">{t('common.save')}</Button></>}>
      <div className="flex flex-col gap-4">
        {err && <div data-testid="dl-error"><Callout icon={<AlertTriangle className="c-danger" />}>{err}</Callout></div>}
        <Field label={t('wf.dl.to')} required>{(id) => <PeoplePicker id={id} value={to?.id ?? null} valueLabel={to?.label} onChange={(v, label) => setTo({ id: v, label })} />}</Field>
        <div className="grid grid-cols-2 gap-4">
          <Field label={t('wf.dl.from')} required>{(id) => <Input id={id} type="date" min={today} value={from} onChange={(e) => { setFrom(e.target.value); if (until < e.target.value) setUntil(e.target.value); }} data-testid="dl-from" />}</Field>
          <Field label={t('wf.dl.until')} required>{(id) => <Input id={id} type="date" min={from} value={until} onChange={(e) => setUntil(e.target.value)} data-testid="dl-until" />}</Field>
        </div>
        <Field label={t('wf.dl.note')}>{(id) => <Input id={id} value={note} onChange={(e) => setNote(e.target.value)} />}</Field>
      </div>
    </Modal>
  );
}
