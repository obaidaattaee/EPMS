import { useMemo, useState } from 'react';
import { Link, useNavigate, useParams, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeft, Ban, Check, CircleCheck, CircleX, Gavel, MessageCircleQuestion, Route, ShieldAlert, Sparkles, Stamp, Undo2, UserRoundCog, UsersRound,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { AiLabel, Avatar, Button, Callout, Card, Chip, Combobox, Field, Input, Modal, PillTabs, ScreenState, Skeleton, Tabs, Textarea, cn, toast } from '@epms/ui';
import { useBilingual, useApiErrorToast } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { ClassChip, VersionCompare } from '../../versions/components';
import { ApprovalTracker, FastTrackChip } from '../components';
import { WF_KEY, mentionedIds, needsComment, slaInfo } from '../lib';
import type { CommentView, ContentClause, Decision, Person, TaskView } from '../types';
import { approvalContextPanels } from '../slots';

type Tab = 'summary' | 'redline' | 'full' | 'comments';
const DECISIONS: { k: Decision; icon: typeof CircleCheck; cls: string }[] = [
  { k: 'approve', icon: CircleCheck, cls: 'c-success' }, { k: 'return', icon: Undo2, cls: 'c-warning' },
  { k: 'info', icon: MessageCircleQuestion, cls: 'c-info' }, { k: 'reject', icon: CircleX, cls: 'c-danger' },
];

/** Approval task (M08 §7.4): change context in either content language, the decision card, the tracker, delegation and admin actions. */
export function ApprovalPage() {
  const { taskId } = useParams({ from: '/approvals/$taskId' });
  const { t } = useTranslation();
  const q = useApiQuery<TaskView>([...WF_KEY, 'task', taskId], `/wf/tasks/${encodeURIComponent(taskId)}`, { retry: (n, e) => e.status !== 404 && n < 2 });
  if (q.isPending) return <div className="page"><Card className="p-5"><Skeleton className="h-6 w-1/3" /><Skeleton className="h-8 w-2/3 mt-3" /></Card><Card className="mt-4 p-5"><Skeleton className="h-40 w-full" /></Card></div>;
  if (q.error) return <div className="page"><Card><ScreenState kind={q.error.status === 404 ? 'notFound' : 'error'} title={q.error.status === 404 ? t('wf.task.notFound') : undefined} traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card></div>;
  return <TaskScreen v={q.data} />;
}

function TaskScreen({ v }: { v: TaskView }) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const s = v.subject;
  const [tab, setTab] = useState<Tab>('summary');
  const [lang, setLang] = useState<'en' | 'ar'>(() => (s.languages.includes(i18n.language) ? (i18n.language as 'en' | 'ar') : s.masterLanguage));
  const sla = slaInfo(v.dueAt);
  const overdue = sla.overdue && v.status === 'open';
  const closed = v.instanceStatus !== 'running' && v.instanceStatus !== 'info_requested';

  return (
    <div className="page">
      <div className="mb-3"><Link to="/$page" params={{ page: 'approvals' }} className="btn btn-ghost btn-sm"><ArrowLeft className="ic flip-rtl" aria-hidden />{t('nav.approvals')}</Link></div>
      <Card className="p-5 flex flex-col lg:flex-row gap-4 lg:items-center" data-testid="task-header">
        <span className="tile lg t-amber" aria-hidden><Stamp className="ic" /></span>
        <div className="flex-1 min-w-0">
          <div className="flex flex-wrap items-center gap-2">
            <span className="id c-brand font-bold" dir="ltr">{s.displayId}{s.label ? ` · ${s.label}` : ''}</span>
            <Chip tone={closed ? (v.instanceStatus === 'approved' ? 'green' : 'slate') : 'amber'}>{t(`wf.inst.${v.instanceStatus}`)}</Chip>
            <ClassChip value={s.changeClass} />
            {v.fastTrack && <FastTrackChip />}
            <span className="text-[11.5px] muted font-mono" dir="ltr">{v.code}</span>
          </div>
          <h2 className="text-[22px] font-bold mt-1">{L(s.titleEn, s.titleAr)}</h2>
          <div className="text-[13px] muted mt-1 flex flex-wrap gap-x-4 gap-y-1">
            <span>{t('wf.submittedBy')} <b className="text-2">{v.startedBy ? L(v.startedBy.nameEn, v.startedBy.nameAr) : '—'}</b> · {fmt.dateTime(v.startedAt)}</span>
            <span>{t('wf.col.step')} <b className="text-2">{t('wf.stepNameOf', { n: v.stepNo, total: v.stepCount, name: L(v.stepNameEn, v.stepNameAr) })}</b></span>
            <span>{t('wf.template', { name: L(v.templateNameEn, v.templateNameAr), v: v.templateVersion })}</span>
          </div>
          {v.fastTrack && v.justification && <p className="text-[12.5px] mt-2"><b>{t('wf.justification')}:</b> {v.justification}</p>}
        </div>
        {v.status === 'open' && v.dueAt && (
          <div className={cn('text-center px-4 py-3 rounded-2xl', overdue ? 'bg-[var(--danger-soft)]' : 'bg-[var(--warning-soft)]')} data-testid="sla-box">
            <div className="text-[11.5px] font-semibold muted">{t('wf.col.sla')}</div>
            <div className={cn('text-[20px] font-bold', overdue ? 'c-danger' : 'c-warning')}>{t(sla.key, { count: sla.n })}</div>
            <div className="text-[11.5px] muted">{fmt.day(v.dueAt)}</div>
          </div>
        )}
      </Card>

      <div className="grid grid-cols-1 xl:grid-cols-[1fr_360px] gap-4 mt-4 items-start">
        <Card className="min-w-0">
          <div className="flex items-center gap-2 pe-3 border-b border-[var(--border)] [&_.tabs]:shadow-none flex-wrap">
            <div className="flex-1 min-w-0">
              <Tabs label={t('wf.task.tabs')} value={tab} onChange={(x) => setTab(x as Tab)} items={[
                { id: 'summary', label: t('wf.t.summary') },
                { id: 'redline', label: s.compareWithLabel ? t('wf.t.redlineVs', { v: s.compareWithLabel }) : t('wf.t.redline') },
                { id: 'full', label: t('wf.t.full') },
                { id: 'comments', label: t('wf.t.comments'), count: v.comments.length },
              ]} />
            </div>
            {s.languages.length > 1 && (
              <div className="shrink-0" data-testid="content-lang"><PillTabs label={t('wf.contentLang')} value={lang} onChange={(x) => setLang(x as 'en' | 'ar')} items={[{ id: 'en', label: 'EN' }, { id: 'ar', label: 'ع' }]} /></div>
            )}
          </div>
          <div className="card-b lg:!p-7">
            {tab === 'summary' && <Summary v={v} lang={lang} />}
            {tab === 'redline' && (s.compareWithId
              ? <VersionCompare a={s.compareWithId} b={s.subjectId} lang={lang} view="redline" changesOnly labels={{ a: s.compareWithLabel ?? '', b: s.label ?? '' }} legend path={`/wf/tasks/${v.code}/redline`} />
              : <ScreenState kind="empty" title={t('wf.noBase')} description={t('wf.noBaseD')} />)}
            {tab === 'full' && <FullText code={v.code} lang={lang} />}
            {tab === 'comments' && <Comments v={v} />}
          </div>
        </Card>

        <aside className="flex flex-col gap-4 xl:sticky xl:top-20">
          {v.instanceStatus === 'info_requested' && v.isAuthor && <InfoReply v={v} />}
          {v.canDecide || v.sodBlocked ? <DecisionCard v={v} /> : <RecordedDecision v={v} />}
          {v.canAdmin && !closed && <AdminCard v={v} />}
          <Card>
            <div className="card-h"><span className="tile t-violet" aria-hidden><Route className="ic" /></span><div className="card-title">{t('wf.tracker')}</div></div>
            <div className="card-b"><ApprovalTracker steps={v.steps} startedBy={v.startedBy} startedAt={v.startedAt} /></div>
          </Card>
        </aside>
      </div>
    </div>
  );
}

function Summary({ v, lang }: { v: TaskView; lang: 'en' | 'ar' }) {
  const { t } = useTranslation();
  const s = v.subject;
  const pick = (en: string | null, ar: string | null) => (lang === 'ar' ? ar ?? en : en ?? ar);
  const what = pick(s.whatChangedEn, s.whatChangedAr);
  const summary = pick(s.summaryEn, s.summaryAr);
  return (
    <div dir={lang === 'ar' ? 'rtl' : 'ltr'} lang={lang} data-testid="task-summary">
      {(what || summary) && (
        <div className={cn('p-4 rounded-2xl', s.whatChangedAiSourced ? 'ai-glow' : 'bg-[var(--surface-2)]')}>
          <div className="flex flex-wrap items-center gap-2 mb-2">
            {s.whatChangedAiSourced ? <AiLabel><Sparkles className="ic" aria-hidden />{t('ver.whatChanged')}</AiLabel> : <span className="font-semibold text-[13px]">{t('ver.whatChanged')}</span>}
            <span className="text-[11px] muted">{s.whatChangedAiSourced ? (s.whatChangedConfirmed ? t('wf.aiConfirmed') : t('wf.aiUnconfirmed')) : t('wf.authorWritten')}</span>
          </div>
          {what && <p className="text-[14px] leading-relaxed">{what}</p>}
          {summary && summary !== what && <p className="text-[13px] muted mt-2"><b>{t('wf.changeSummary')}:</b> {summary}</p>}
        </div>
      )}
      {s.documentId && approvalContextPanels().map((p) => <p.component key={p.id} documentId={s.documentId!} changeClass={s.changeClass} />)}
      {s.diff && (
        <div className="grid sm:grid-cols-3 gap-3 mt-5" data-testid="diff-stats">
          <Stat n={s.diff.added} label={t('wf.stat.added', { count: s.diff.added })} cls="c-success" />
          <Stat n={s.diff.modified} label={t('wf.stat.modified', { count: s.diff.modified })} cls="c-warning" />
          <Stat n={s.diff.removed} label={t('wf.stat.removed', { count: s.diff.removed })} cls="c-danger" />
        </div>
      )}
      {v.plannedEffectiveDate && <p className="text-[13px] muted mt-4">{t('wf.effective')}: <b className="text-2">{v.plannedEffectiveDate}</b></p>}
    </div>
  );
}

function Stat({ n, label, cls }: { n: number; label: string; cls: string }) {
  return <div className="p-4 rounded-2xl border border-[var(--border)]"><div className={cn('text-[24px] font-bold num', cls)}>{n}</div><div className="text-[12px] muted">{label}</div></div>;
}

function FullText({ code, lang }: { code: string; lang: 'en' | 'ar' }) {
  const { t } = useTranslation();
  const q = useApiQuery<ContentClause[]>([...WF_KEY, 'content', code, lang], `/wf/tasks/${code}/content?lang=${lang}`);
  if (q.isPending) return <div className="flex flex-col gap-3"><Skeleton className="h-5 w-2/3" /><Skeleton className="h-5 w-full" /></div>;
  if (q.error) return <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />;
  if (!q.data.length) return <ScreenState kind="empty" title={t('wf.noText')} />;
  return (
    <div className="doc-body" dir={lang === 'ar' ? 'rtl' : 'ltr'} lang={lang} data-testid="full-text">
      {q.data.map((c) => c.heading
        ? <h3 key={c.stableKey} className="font-bold text-[15px] mt-4 mb-2"><span className="clause-n">{c.number}.</span> {c.text}</h3>
        : <p key={c.stableKey} className="flex gap-3 mb-2"><span className="clause-n shrink-0 font-mono" dir="ltr">{c.number}</span><span>{c.text}</span></p>)}
    </div>
  );
}

/** People on this approval (author, assignees, commenters) for @mentions. */
function participants(v: TaskView): Person[] {
  const map = new Map<string, Person>();
  const add = (p: Person | null | undefined) => { if (p) map.set(p.id, p); };
  add(v.startedBy);
  v.steps.forEach((s) => s.units.forEach((u) => u.tasks.forEach((x) => { add(x.assignee); add(x.delegatedFrom); })));
  v.comments.forEach((c) => add(c.author));
  return [...map.values()];
}

function Comments({ v }: { v: TaskView }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [body, setBody] = useState('');
  const [busy, setBusy] = useState(false);
  const people = useMemo(() => participants(v).map((p) => ({ id: p.id, names: [p.nameEn.split(' ')[0]!, p.nameEn, p.nameAr ?? '', (p.nameAr ?? '').split(' ')[0] ?? ''] })), [v]);
  const post = async () => {
    if (!body.trim()) return;
    setBusy(true);
    try {
      await api.post<CommentView>(`/wf/instances/${v.instanceId}/comments`, { body: body.trim(), mentions: mentionedIds(body, people), taskCode: v.code });
      setBody('');
      toast.success(t('wf.commentPosted'));
      await qc.invalidateQueries({ queryKey: [...WF_KEY, 'task'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <div className="flex flex-col gap-4" data-testid="comments">
      {v.comments.length === 0 && <p className="muted">{t('wf.noComments')}</p>}
      {v.comments.map((c) => (
        <div key={c.id} className="flex gap-3" data-testid="comment">
          <PersonAvatar p={c.author} />
          <div className="flex-1 p-3 rounded-2xl bg-[var(--surface-2)] min-w-0">
            <div className="flex flex-wrap items-center gap-2 text-[12.5px]"><b>{c.author ? L(c.author.nameEn, c.author.nameAr) : '—'}</b><span className="muted">{fmt.dateTime(c.createdAt)}</span>
              {c.clauseKey && <span className="tag" dir="ltr">§{c.clauseKey.replace(/^c/, '').replace(/-/g, '.')}</span>}</div>
            <p className="text-[13.5px] mt-1 whitespace-pre-wrap">{c.body}</p>
          </div>
        </div>
      ))}
      <div className="flex gap-2">
        <Input value={body} onChange={(e) => setBody(e.target.value)} placeholder={t('wf.commentPh')} aria-label={t('wf.commentPh')} data-testid="comment-input"
          onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); void post(); } }} />
        <Button variant="secondary" loading={busy} onClick={() => void post()} disabled={!body.trim()} data-testid="comment-post">{t('wf.post')}</Button>
      </div>
    </div>
  );
}

function PersonAvatar({ p }: { p: Person | null }) {
  const L = useBilingual();
  return <span className="shrink-0">{p ? <Avatar name={L(p.nameEn, p.nameAr)} seed={p.id} size="sm" /> : null}</span>;
}

function DecisionCard({ v }: { v: TaskView }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const search = useSearch({ strict: false }) as { modal?: string };
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [dec, setDec] = useState<Decision | ''>('');
  const [note, setNote] = useState('');
  const [err, setErr] = useState(false);
  const [busy, setBusy] = useState(false);
  const [key] = useState(() => crypto.randomUUID());
  const locked = v.sodBlocked;
  const submit = async () => {
    if (!dec) return;
    if (needsComment(dec) && !note.trim()) { setErr(true); return; }
    setErr(false);
    setBusy(true);
    try {
      await api.post(`/wf/tasks/${v.taskId}/decision`, { decision: dec, comment: note.trim() || null }, `${key}:${dec}`);
      toast.success(t(dec === 'info' ? 'wf.done.info' : 'wf.done.decided'));
      // The sidebar's Approvals badge drops with the Pending KPI, not at its next poll (FS-M08-2).
      await Promise.all([qc.invalidateQueries({ queryKey: WF_KEY }), qc.invalidateQueries({ queryKey: ['nav-badge'] })]);
      void navigate({ to: '/$page', params: { page: 'approvals' } });
    } catch (e) {
      if (e instanceof ApiError && (e.code === 'already_decided' || e.code === 'task_closed' || e.code === 'subject_changed')) await qc.invalidateQueries({ queryKey: WF_KEY });
      onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Card data-testid="decision-card">
      <div className="card-h"><span className="tile t-navy" aria-hidden><Gavel className="ic" /></span><div className="card-title">{t('wf.decision')}</div></div>
      <div className="card-b flex flex-col gap-3">
        {locked && <Callout icon={<ShieldAlert className="c-danger" />} className="!bg-[var(--danger-soft)] text-[12.5px]"><span data-testid="sod-callout">{t('wf.sodWarn')}</span></Callout>}
        <div className="grid grid-cols-2 gap-2" role="radiogroup" aria-label={t('wf.decision')}>
          {DECISIONS.map((d) => {
            const Icon = d.icon;
            return (
              <button key={d.k} type="button" role="radio" aria-checked={dec === d.k} disabled={locked} className={cn('option-card !p-3 text-start disabled:opacity-50 disabled:cursor-not-allowed', dec === d.k && 'on')}
                onClick={() => { setDec(d.k); setErr(false); }} data-testid={`dec-${d.k}`}>
                <Icon className={cn('ic', d.cls)} aria-hidden /><div className="font-semibold text-[13px] mt-1">{t(`wf.dec.${d.k}`)}</div>
              </button>
            );
          })}
        </div>
        <Field label={t('wf.comment')} required={needsComment(dec)} error={err ? t('wf.commentRequired') : undefined}>
          {(id) => <Textarea id={id} value={note} onChange={(e) => setNote(e.target.value)} placeholder={t('wf.notePh')} invalid={err} disabled={locked} rows={4} data-testid="dec-comment" />}
        </Field>
        <Button size="lg" className="w-full" variant={dec === 'reject' ? 'danger' : dec === 'approve' ? 'success' : 'primary'} disabled={!dec || locked} loading={busy}
          icon={<Check />} onClick={() => void submit()} data-testid="dec-submit">{t('wf.submitDecision')}</Button>
        {!locked && v.canDecide && <Button variant="ghost" size="sm" icon={<UserRoundCog />} onClick={() => void navigate({ to: '.', search: { modal: 'delegate' } })} data-testid="delegate-open">{t('wf.delegate')}</Button>}
        <p className="text-[11.5px] muted text-center">{t('wf.recordedNote')}</p>
      </div>
      {search.modal === 'delegate' && <DelegateModal v={v} onClose={() => void navigate({ to: '.', search: {} })} />}
    </Card>
  );
}

function RecordedDecision({ v }: { v: TaskView }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const decided = v.steps.flatMap((s) => s.units.flatMap((u) => u.tasks.map((x) => ({ s, x })))).filter((r) => r.x.decision);
  return (
    <Card data-testid="recorded-decisions">
      <div className="card-h"><span className="tile t-slate" aria-hidden><Gavel className="ic" /></span><div><div className="card-title">{t('wf.recorded')}</div>{v.readOnly && <div className="card-sub">{t('wf.readOnlyNote')}</div>}</div></div>
      <div className="card-b flex flex-col gap-3">
        {decided.length === 0 && <p className="muted text-[13px]">{t('wf.noDecisions')}</p>}
        {decided.map(({ s, x }) => (
          <div key={x.taskId} className="p-3 rounded-xl bg-[var(--surface-2)] text-[12.5px]">
            <div className="font-semibold">{L(s.nameEn, s.nameAr)} · {t(`wf.dec.${x.decision}`)}</div>
            <div className="muted mt-0.5">{x.assignee ? L(x.assignee.nameEn, x.assignee.nameAr) : '—'}{x.decidedRole ? ` · ${x.decidedRole}` : ''} · {x.decidedAt ? fmt.dateTime(x.decidedAt) : ''}</div>
            {x.hash && <div className="muted font-mono text-[11px] mt-0.5 truncate" dir="ltr" title={x.hash}>{t('wf.hash')}: {x.hash.slice(0, 16)}…</div>}
            {x.sodDisabled && <Chip tone="outline" dot={false} className="mt-1">{t('wf.sodDisabled')}</Chip>}
            {x.comment && <p className="mt-1">{x.comment}</p>}
          </div>
        ))}
      </div>
    </Card>
  );
}

function DelegateModal({ v, onClose }: { v: TaskView; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const navigate = useNavigate();
  const people = useApiQuery<Person[]>([...WF_KEY, 'delegates', v.code], `/wf/tasks/${v.code}/delegates`);
  const [to, setTo] = useState<string | null>(null);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const save = async () => {
    if (!to) return;
    setBusy(true);
    try {
      await api.post(`/wf/tasks/${v.taskId}/delegate`, { toUserId: to, note: note.trim() || null });
      toast.success(t('wf.delegated'));
      await Promise.all([qc.invalidateQueries({ queryKey: WF_KEY }), qc.invalidateQueries({ queryKey: ['nav-badge'] })]);
      void navigate({ to: '/$page', params: { page: 'approvals' } });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('wf.delegate')} description={t('wf.delegateD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" disabled={!to} loading={busy} onClick={() => void save()} data-testid="delegate-save">{t('wf.delegateBtn')}</Button></>}>
      <div className="flex flex-col gap-4">
        <Field label={t('wf.delegateTo')} required>
          {(id) => <Combobox id={id} value={to} onChange={setTo} placeholder={t('wf.select')} searchPlaceholder={t('common.search')} emptyText={people.isPending ? t('wf.loading') : t('wf.noDelegates')}
            options={(people.data ?? []).map((p) => ({ value: p.id, label: L(p.nameEn, p.nameAr) }))} />}
        </Field>
        <Field label={t('wf.comment')}>{(id) => <Input id={id} value={note} onChange={(e) => setNote(e.target.value)} placeholder={t('wf.delegatePh')} />}</Field>
      </div>
    </Modal>
  );
}

/** Author's reply to "Request info": the workflow resumes with the SLA it had left. */
function InfoReply({ v }: { v: TaskView }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [body, setBody] = useState('');
  const [busy, setBusy] = useState(false);
  const send = async () => {
    setBusy(true);
    try {
      await api.post(`/wf/instances/${v.instanceId}/info-reply`, { body: body.trim() });
      toast.success(t('wf.replied'));
      setBody('');
      await qc.invalidateQueries({ queryKey: WF_KEY });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-testid="info-reply">
      <div className="card-h"><span className="tile t-sky" aria-hidden><MessageCircleQuestion className="ic" /></span><div><div className="card-title">{t('wf.infoAsked')}</div><div className="card-sub">{t('wf.infoAskedD')}</div></div></div>
      <div className="card-b flex flex-col gap-3">
        <Field label={t('wf.reply')} required>{(id) => <Textarea id={id} value={body} onChange={(e) => setBody(e.target.value)} rows={3} />}</Field>
        <Button variant="primary" disabled={!body.trim()} loading={busy} onClick={() => void send()}>{t('wf.sendReply')}</Button>
      </div>
    </Card>
  );
}

/** WF-12: reassign the open task or cancel the approval, each with a reason (holders of config.documents). */
function AdminCard({ v }: { v: TaskView }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const [mode, setMode] = useState<'reassign' | 'cancel' | null>(null);
  const [to, setTo] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const people = useApiQuery<Person[]>([...WF_KEY, 'delegates', v.code], `/wf/tasks/${v.code}/delegates`, { enabled: mode === 'reassign' });
  const run = async () => {
    setBusy(true);
    try {
      if (mode === 'reassign') await api.post(`/wf/tasks/${v.taskId}/reassign`, { toUserId: to, reason: reason.trim() });
      else await api.post(`/wf/instances/${v.instanceId}/cancel`, { reason: reason.trim() });
      toast.success(t(mode === 'reassign' ? 'wf.adm.reassigned' : 'wf.adm.cancelled'));
      setMode(null);
      await Promise.all([qc.invalidateQueries({ queryKey: WF_KEY }), qc.invalidateQueries({ queryKey: ['nav-badge'] })]);
      if (mode === 'cancel') void navigate({ to: '/$page', params: { page: 'approvals' } });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-testid="admin-card">
      <div className="card-h"><span className="tile t-slate" aria-hidden><UsersRound className="ic" /></span><div><div className="card-title">{t('wf.adm.title')}</div><div className="card-sub">{t('wf.adm.sub')}</div></div></div>
      <div className="card-b flex flex-wrap gap-2">
        {v.status === 'open' && <Button size="sm" variant="secondary" icon={<UserRoundCog />} onClick={() => { setMode('reassign'); setReason(''); setTo(null); }} data-testid="adm-reassign">{t('wf.adm.reassign')}</Button>}
        <Button size="sm" variant="ghost" icon={<Ban />} onClick={() => { setMode('cancel'); setReason(''); }} data-testid="adm-cancel">{t('wf.adm.cancel')}</Button>
      </div>
      {mode && (
        <Modal open onOpenChange={(o) => !o && setMode(null)} title={t(mode === 'reassign' ? 'wf.adm.reassign' : 'wf.adm.cancel')} description={t(mode === 'reassign' ? 'wf.adm.reassignD' : 'wf.adm.cancelD')} closeLabel={t('common.cancel')}
          footer={<><Button variant="ghost" onClick={() => setMode(null)}>{t('common.cancel')}</Button>
            <Button variant={mode === 'cancel' ? 'danger' : 'primary'} disabled={!reason.trim() || (mode === 'reassign' && !to)} loading={busy} onClick={() => void run()} data-testid="adm-confirm">{t(mode === 'reassign' ? 'wf.adm.reassign' : 'wf.adm.cancelConfirm')}</Button></>}>
          <div className="flex flex-col gap-4">
            {mode === 'reassign' && (
              <Field label={t('wf.delegateTo')} required>
                {(id) => <Combobox id={id} value={to} onChange={setTo} placeholder={t('wf.select')} searchPlaceholder={t('common.search')} emptyText={people.isPending ? t('wf.loading') : t('wf.noDelegates')}
                  options={(people.data ?? []).map((p) => ({ value: p.id, label: L(p.nameEn, p.nameAr) }))} />}
              </Field>
            )}
            <Field label={t('wf.adm.reason')} required>{(id) => <Textarea id={id} value={reason} onChange={(e) => setReason(e.target.value)} rows={3} data-testid="adm-reason" />}</Field>
          </div>
        </Modal>
      )}
    </Card>
  );
}

