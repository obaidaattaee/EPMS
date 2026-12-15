import { useRef, useState } from 'react';
import { Link, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Ban, Check, CircleX, Clock, Download, FileWarning, History, Info, Paperclip, RefreshCw, Scale, ShieldCheck, Trash2, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Callout, Card, CardHeader, Chip, Field, Modal, ScreenState, Select, Skeleton, Tag, Textarea, Timeline, Tracker, toast, type TrackerState } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { FileRejectedError, download, uploadScanned } from '../../adm/lib';
import { fileSize } from '../../authoring/lib';
import { EXC_KEY, ExcRiskMatrix, ExcStatusChip, RISK_FILL, RiskChip, useDaysText } from '../lib';
import type { ExcAttachment, ExcDetail, ExcPerson, ExcRouteStep, ExcSettings } from '../types';

type Dialog = 'reject' | 'renew' | 'close' | 'revoke' | null;

/**
 * Exception detail (M14 §7.3): facts, justification, compensating controls, the period bar, risk position, the M08 approval route and the
 * event history. Approve/Reject go to the workflow task (`/wf/tasks/{id}/decision`); Renew, Close and Revoke are offered only when the
 * server says so (`actions`), so the page never shows a button the API would refuse.
 */
export function ExceptionPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const daysText = useDaysText();
  const { code } = useParams({ strict: false }) as { code: string };
  const q = useApiQuery<ExcDetail>([...EXC_KEY, 'detail', code], `/exceptions/${encodeURIComponent(code)}`);
  const [dialog, setDialog] = useState<Dialog>(null);
  const [busy, setBusy] = useState(false);

  if (q.isPending) return <div className="page max-w-[1300px]"><Skeleton className="h-28" /><div className="grid xl:grid-cols-3 gap-4 mt-4"><Skeleton className="h-96 xl:col-span-2" /><Skeleton className="h-96" /></div></div>;
  if (q.error) return <div className="page"><ScreenState kind={q.error.status === 404 ? 'notFound' : q.error.status === 403 ? 'forbidden' : 'error'} traceId={q.error.traceId} onRetry={() => void q.refetch()} /></div>;

  const d = q.data;
  const e = d.row;
  const a = d.actions;
  const refresh = () => void qc.invalidateQueries({ queryKey: EXC_KEY });
  const approve = async () => {
    if (!a.myTaskId) return;
    setBusy(true);
    try {
      await api.post(`/wf/tasks/${a.myTaskId}/decision`, { decision: 'approve' });
      toast.success(t('exc.d.approvedToast'));
      refresh();
    } catch (err) { onError(err); } finally { setBusy(false); }
  };
  const person = (p: ExcPerson | null) => (p ? <span className="inline-flex items-center gap-2 min-w-0"><Avatar name={L(p.nameEn, p.nameAr)} seed={p.id} size="sm" /><span className="truncate">{L(p.nameEn, p.nameAr)}</span></span> : '—');
  const facts: [string, React.ReactNode][] = [
    ['exc.f.requester', person(e.requester)],
    ['exc.f.department', L(e.departmentEn, e.departmentAr) || e.department || '—'],
    ['exc.f.start', fmt.day(e.startDate)],
    ['exc.f.expiry', <>{fmt.day(e.expiryDate)}{['approved', 'expired'].includes(e.status) && <span className="muted text-[12px] ms-1">({daysText(e.daysLeft)})</span>}</>],
    ['exc.f.scope', d.scopeText ? <span dir="auto">{d.scopeText}</span> : '—'],
    ['exc.f.routing', d.workflowName ? L(d.workflowName, d.workflowNameAr) : t('exc.d.byRisk')],
    ['exc.f.owner', person(d.documentOwner)],
    ['exc.f.duration', t('exc.months', { count: d.requestedMonths })],
  ];

  return (
    <div className="page max-w-[1300px]" data-testid="exc-detail" data-code={e.code} data-status={e.status}>
      <Card className="p-5 flex flex-col lg:flex-row gap-4 lg:items-center">
        <span className="tile lg t-gold" aria-hidden><FileWarning className="ic" /></span>
        <div className="flex-1 min-w-0">
          <div className="flex flex-wrap items-center gap-2"><span className="id c-brand font-bold" dir="ltr">{e.code}</span><ExcStatusChip status={e.status} /><RiskChip level={e.riskLevel} />
            {d.imported && <Chip tone="slate" dot={false}>{t('exc.d.imported')}</Chip>}</div>
          <h1 className="text-[22px] font-bold mt-1" dir="auto">{L(e.titleEn, e.titleAr)}</h1>
          <div className="text-[13px] muted mt-1">
            <Link to="/documents/$code" params={{ code: e.documentCode }} className="link" dir="ltr">{e.documentCode}{e.clauses.length ? ` §${e.clauses.join(', §')}` : ''}</Link>
            {' · '}<span dir="auto">{L(e.documentTitleEn, e.documentTitleAr)}</span>
          </div>
        </div>
        <div className="flex gap-2 flex-wrap" data-testid="exc-actions">
          {a.canDecide && <>
            <Button variant="success" onClick={() => void approve()} disabled={busy} data-testid="exc-approve"><Check className="ic" aria-hidden />{t('exc.d.approve')}</Button>
            <Button variant="danger" onClick={() => setDialog('reject')} disabled={busy} data-testid="exc-reject"><X className="ic" aria-hidden />{t('exc.d.reject')}</Button>
          </>}
          {a.canRenew && <Button variant="secondary" onClick={() => setDialog('renew')} data-testid="exc-renew"><RefreshCw className="ic" aria-hidden />{t('exc.d.renew')}</Button>}
          {a.canClose && <Button variant="secondary" onClick={() => setDialog('close')} data-testid="exc-close"><CircleX className="ic" aria-hidden />{t(e.status === 'pending' || e.status === 'draft' ? 'exc.d.withdraw' : 'exc.d.close')}</Button>}
          {a.canRevoke && <Button variant="ghost" className="c-danger" onClick={() => setDialog('revoke')} data-testid="exc-revoke"><Ban className="ic" aria-hidden />{t('exc.d.revoke')}</Button>}
        </div>
      </Card>

      {(d.revokedReason || d.closedReason || d.renewalCode || e.renewalOfCode) && (
        <div className="flex flex-col gap-2 mt-4">
          {d.revokedReason && <Callout icon={<Ban className="ic" />}><span data-testid="exc-revoked-reason">{t('exc.d.revokedBecause', { reason: d.revokedReason })}</span></Callout>}
          {d.closedReason && !d.revokedReason && <Callout icon={<Info className="ic" />}><span data-testid="exc-closed-reason">{t(`exc.closed.${d.closedReason}`)}{d.closeNote ? ` · ${d.closeNote}` : ''}</span></Callout>}
          {d.renewalCode && <Callout icon={<RefreshCw className="ic" />}>{t('exc.d.renewalIs', { status: t(`exc.status.${d.renewalStatus ?? 'pending'}`) })} <Link to="/exceptions/$code" params={{ code: d.renewalCode }} className="link" dir="ltr">{d.renewalCode}</Link></Callout>}
          {e.renewalOfCode && <Callout icon={<History className="ic" />}>{t('exc.d.renews')} <Link to="/exceptions/$code" params={{ code: e.renewalOfCode }} className="link" dir="ltr">{e.renewalOfCode}</Link></Callout>}
        </div>
      )}

      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4 mt-4">
        <Card className="xl:col-span-2">
          <div className="card-b flex flex-col gap-5">
            <dl className="grid sm:grid-cols-2 gap-4 text-[13px]" data-testid="exc-facts">
              {facts.map(([k, v]) => <div key={k}><dt className="muted text-[12px]">{t(k)}</dt><dd className="font-semibold mt-0.5 min-w-0">{v}</dd></div>)}
            </dl>
            <div className="divider" />
            <section><h2 className="font-semibold mb-1">{t('exc.f.justification')}</h2><p className="text-2 text-[13.5px] leading-relaxed whitespace-pre-wrap" dir="auto" data-testid="exc-justification-text">{d.justification}</p></section>
            <section><h2 className="font-semibold mb-1">{t('exc.f.controls')}</h2>
              {e.compensatingControls.length ? <div className="flex flex-wrap gap-2">{e.compensatingControls.map((c) => <Tag key={c} className="!h-8 !px-3"><ShieldCheck className="ic c-success" aria-hidden /><span dir="auto">{c}</span></Tag>)}</div>
                : <p className="muted text-[13px]">{t('exc.d.noControls')}</p>}
            </section>
            <Attachments detail={d} onChange={refresh} />
            {d.scopeSystems.length > 0 && <section><h2 className="font-semibold mb-1">{t('exc.f.systems')}</h2><div className="flex flex-wrap gap-2">{d.scopeSystems.map((s) => <Tag key={s}>{s}</Tag>)}</div></section>}
            <section><h2 className="font-semibold mb-3">{t('exc.d.period')}</h2><PeriodBar start={e.startDate} expiry={e.expiryDate} expired={e.status === 'expired'} /></section>
            {d.approverEvidence && <section><h2 className="font-semibold mb-1">{t('exc.d.evidence')}</h2><p className="text-[13px]" dir="auto">{d.approverEvidence}</p></section>}
          </div>
        </Card>
        <aside className="flex flex-col gap-4">
          <Card>
            <CardHeader title={t('exc.d.position')} />
            <div className="card-b !pt-1">
              <ExcRiskMatrix mark={[e.likelihood, e.impact]} />
              <div className="text-center mt-3"><span className="text-[28px] font-bold num" style={{ color: e.riskLevel === 'medium' ? '#946200' : RISK_FILL[e.riskLevel] }} data-testid="exc-score">{e.riskScore}</span>
                <span className="muted text-[12px]">{t('exc.d.scoreOf', { l: e.likelihood, i: e.impact })}</span></div>
            </div>
          </Card>
          <Card>
            <CardHeader title={t('exc.d.route')} />
            <div className="card-b" data-testid="exc-route">
              {d.route.length ? <RouteTracker steps={d.route} /> : <p className="muted text-[13px]">{t('exc.d.noRoute')}</p>}
              {d.sodAdjusted && <Callout icon={<Scale className="ic" />} className="mt-3"><span data-testid="exc-sod-adjusted">{t('exc.d.sodAdjusted')}</span></Callout>}
              <p className="text-[11.5px] muted mt-3">{t('exc.d.br09')}</p>
            </div>
          </Card>
          <Card>
            <CardHeader title={t('exc.d.history')} />
            <div className="card-b" data-testid="exc-events">
              <Timeline items={[...d.events].reverse().map((ev) => ({
                icon: <Clock className="ic" />, title: t(`exc.ev.${ev.type}`, { defaultValue: ev.type }),
                meta: <>{ev.actor ? `${L(ev.actor.nameEn, ev.actor.nameAr)} · ` : ''}{fmt.dateTime(ev.at)}</>,
              }))} />
            </div>
          </Card>
        </aside>
      </div>

      {dialog === 'reject' && <ReasonDialog kind="reject" onClose={() => setDialog(null)} onSubmit={async (reason) => {
        await api.post(`/wf/tasks/${a.myTaskId}/decision`, { decision: 'reject', comment: reason });
        toast.success(t('exc.d.rejectedToast')); refresh();
      }} />}
      {dialog === 'close' && <ReasonDialog kind={e.status === 'pending' || e.status === 'draft' ? 'withdraw' : 'close'} onClose={() => setDialog(null)} onSubmit={async (reason) => {
        await api.post(`/exceptions/${e.id}/close`, { reason }); toast.success(t('exc.d.closedToast')); refresh();
      }} />}
      {dialog === 'revoke' && <ReasonDialog kind="revoke" onClose={() => setDialog(null)} onSubmit={async (reason) => {
        await api.post(`/exceptions/${e.id}/revoke`, { reason }); toast.success(t('exc.d.revokedToast')); refresh();
      }} />}
      {dialog === 'renew' && <RenewDialog detail={d} onClose={() => setDialog(null)} />}
    </div>
  );
}

/** Supporting evidence (M14 §4): files scanned before they are attached; the requester adds and removes them until a decision. */
function Attachments({ detail, onChange }: { detail: ExcDetail; onChange: () => void }) {
  const { t, i18n } = useTranslation();
  const onError = useApiErrorToast();
  const input = useRef<HTMLInputElement>(null);
  const [uploading, setUploading] = useState<string[]>([]);
  const e = detail.row;
  if (!detail.attachments.length && !detail.canAttach) return null;
  const add = async (files: FileList | null) => {
    for (const file of [...(files ?? [])]) {
      setUploading((u) => [...u, file.name]);
      try {
        const fileId = await uploadScanned(file, 'exc');
        await api.post(`/exceptions/${e.id}/attachments`, { fileId });
        toast.success(t('exc.att.added', { name: file.name }));
      } catch (err) {
        if (err instanceof FileRejectedError) toast.error(t('exc.att.rejected', { name: file.name }));
        else onError(err);
      } finally {
        setUploading((u) => u.filter((x) => x !== file.name));
        onChange();
      }
    }
    if (input.current) input.current.value = '';
  };
  const remove = async (a: ExcAttachment) => {
    try { await api.delete(`/exceptions/${e.id}/attachments/${a.fileId}`); toast.success(t('exc.att.removed', { name: a.name })); onChange(); } catch (err) { onError(err); }
  };
  const get = (a: ExcAttachment) => void download(`/exceptions/${encodeURIComponent(e.code)}/attachments/${a.fileId}`, a.name).catch(onError);
  return (
    <section data-testid="exc-attachments">
      <h2 className="font-semibold mb-1">{t('exc.att.title')}</h2>
      {detail.attachments.length === 0 && !uploading.length && <p className="muted text-[13px]">{t('exc.att.none')}</p>}
      <ul className="flex flex-col gap-2" aria-live="polite">
        {detail.attachments.map((a) => (
          <li key={a.fileId} className="flex items-center gap-2 p-2 rounded-lg border border-[var(--border)]" data-testid="exc-attachment">
            <Paperclip className="ic muted shrink-0" aria-hidden />
            <span className="flex-1 min-w-0 truncate text-[13px]" dir="auto">{a.name}</span>
            <span className="muted text-[12px] num">{fileSize(a.size, i18n.language)}</span>
            <Button size="sm" variant="ghost" icon={<Download />} onClick={() => get(a)} aria-label={t('exc.att.download', { name: a.name })} />
            {a.canRemove && <Button size="sm" variant="ghost" icon={<Trash2 />} onClick={() => void remove(a)} aria-label={t('exc.att.remove', { name: a.name })} data-testid="exc-attachment-remove" />}
          </li>
        ))}
        {uploading.map((n) => <li key={n} className="flex items-center gap-2 p-2 text-[13px] muted"><Paperclip className="ic" aria-hidden /><span className="truncate" dir="auto">{n}</span><span>{t('exc.att.scanning')}</span></li>)}
      </ul>
      {detail.canAttach && (
        <>
          <input ref={input} type="file" multiple className="sr-only" tabIndex={-1} aria-hidden onChange={(ev) => void add(ev.target.files)} data-testid="exc-attachment-input" />
          <Button size="sm" variant="secondary" className="mt-2" icon={<Paperclip />} onClick={() => input.current?.click()} data-testid="exc-attachment-add">{t('exc.att.add')}</Button>
          <p className="help mt-1">{t('exc.att.help')}</p>
        </>
      )}
    </section>
  );
}

function RouteTracker({ steps }: { steps: ExcRouteStep[] }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const state = (s: ExcRouteStep): TrackerState => {
    if (s.status === 'rejected' || s.tasks.some((x) => x.decision === 'reject')) return 'rej';
    if (s.status === 'completed') return 'done';
    if (s.status === 'active' || s.status === 'paused') return 'cur';
    return 'todo';
  };
  return (
    <Tracker steps={steps.map((s) => {
      const decided = s.tasks.find((x) => x.decidedAt);
      const who = (decided ?? s.tasks[0])?.assignee;
      return {
        title: <span data-testid="exc-step" data-node={s.nodeId}>{L(s.nameEn, s.nameAr)}</span>,
        state: state(s),
        meta: <>{who ? L(who.nameEn, who.nameAr) : state(s) === 'todo' ? t('exc.d.notStarted') : t('exc.d.unassigned')}{decided?.decidedAt ? ` · ${fmt.dateTime(decided.decidedAt)}` : ''}</>,
      };
    })} />
  );
}

/** Period bar: start → expiry with a "today" marker (logical start/end, so it mirrors in Arabic). */
function PeriodBar({ start, expiry, expired }: { start: string; expiry: string; expired: boolean }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const s = Date.parse(start), x = Date.parse(expiry), n = Date.now();
  const pct = Math.max(0, Math.min(100, ((n - s) / Math.max(1, x - s)) * 100));
  return (
    <div className="relative h-14" data-testid="exc-period" role="img" aria-label={t('exc.d.periodAria', { start: fmt.day(start), expiry: fmt.day(expiry), pct: Math.round(pct) })}>
      <div className="absolute top-6 inset-x-0 h-2 rounded-full bg-[var(--surface-3)]" />
      <div className={`absolute top-6 h-2 rounded-full ${expired ? 'bg-danger' : 'bg-brand'}`} style={{ insetInlineStart: 0, width: `${pct}%` }} />
      <div className={`absolute top-4 w-6 h-6 rounded-full border-4 border-[var(--surface)] shadow ${expired ? 'bg-danger' : 'bg-gold'}`} style={{ insetInlineStart: `calc(${pct}% - 12px)` }} />
      <div className="absolute top-10 start-0 text-[11.5px] muted">{fmt.day(start)}</div>
      <div className="absolute top-10 end-0 text-[11.5px] muted">{fmt.day(expiry)}</div>
      <div className="absolute -top-1 text-[11.5px] font-semibold" style={{ insetInlineStart: `clamp(0px, calc(${pct}% - 20px), calc(100% - 48px))` }}>{t('exc.days.today')}</div>
    </div>
  );
}

function ReasonDialog({ kind, onClose, onSubmit }: { kind: 'reject' | 'close' | 'withdraw' | 'revoke'; onClose: () => void; onSubmit: (reason: string) => Promise<void> }) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const go = async () => {
    if (!reason.trim()) { setError(t('exc.dlg.reasonRequired')); return; }
    setBusy(true);
    try { await onSubmit(reason.trim()); onClose(); } catch (err) { onError(err); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t(`exc.dlg.${kind}.title`)} description={t(`exc.dlg.${kind}.sub`)} closeLabel={t('hdr.close')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant={kind === 'close' || kind === 'withdraw' ? 'primary' : 'danger'} onClick={() => void go()} disabled={busy} data-testid="exc-dlg-confirm">{t(`exc.dlg.${kind}.confirm`)}</Button></>}>
      <Field label={t('exc.dlg.reason')} required error={error}>
        {(id, d) => <Textarea id={id} aria-describedby={d} invalid={!!error} rows={4} maxLength={2000} value={reason} onChange={(e) => { setReason(e.target.value); setError(undefined); }} dir="auto" data-testid="exc-dlg-reason" />}
      </Field>
    </Modal>
  );
}

function RenewDialog({ detail, onClose }: { detail: ExcDetail; onClose: () => void }) {
  const { t } = useTranslation();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const settings = useApiQuery<ExcSettings>([...EXC_KEY, 'settings'], '/exceptions/settings');
  const [months, setMonths] = useState(String(detail.requestedMonths));
  const [justification, setJustification] = useState('');
  const [busy, setBusy] = useState(false);
  const [key] = useState(() => crypto.randomUUID());
  const next = new Date(Date.parse(detail.row.expiryDate) + 86_400_000).toISOString().slice(0, 10);
  const go = async () => {
    setBusy(true);
    try {
      const r = await api.post<ExcDetail>(`/exceptions/${detail.row.id}/renew`, { months: Number(months), justification: justification.trim() || null }, key);
      toast.success(t('exc.d.renewToast', { code: r.row.code }));
      void qc.invalidateQueries({ queryKey: EXC_KEY });
      onClose();
    } catch (err) { onError(err); } finally { setBusy(false); }
  };
  const choices = settings.data?.durationChoices ?? [Number(months)];
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t('exc.dlg.renew.title')} description={t('exc.dlg.renew.sub', { date: fmt.day(next) })} closeLabel={t('hdr.close')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button onClick={() => void go()} disabled={busy} data-testid="exc-dlg-confirm"><RefreshCw className="ic" aria-hidden />{t('exc.dlg.renew.confirm')}</Button></>}>
      <div className="flex flex-col gap-4">
        <Field label={t('exc.f.duration')} required>
          {(id) => <Select id={id} value={months} onChange={(e) => setMonths(e.target.value)} data-testid="exc-renew-months" options={choices.map((m) => ({ value: String(m), label: t('exc.months', { count: m }) }))} />}
        </Field>
        <Field label={t('exc.dlg.renew.why')} optionalLabel={t('common.optional')}>
          {(id) => <Textarea id={id} rows={3} maxLength={4000} value={justification} onChange={(e) => setJustification(e.target.value)} dir="auto" />}
        </Field>
      </div>
    </Modal>
  );
}
