import { useRef, useState } from 'react';
import { Link, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, ExternalLink, FileText, Gavel, History, Lock, MessageSquare, Paperclip, ShieldAlert, StickyNote, Trash2, Upload, User, UserPlus, Users, VenetianMask } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Card, CardHeader, Chip, Field, Modal, ScreenState, Select, Skeleton, Tabs, Textarea, Timeline, toast } from '@epms/ui';
import { useApiErrorToast } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { CaseStatusChip, CaseStepper, SEVERITIES, SeverityChip, VIO_KEY, uploadEvidence } from '../lib';
import type { CaseDetail, CaseStatus, PersonRef } from '../types';

const STEPS = ['new', 'triage', 'investigating', 'closed_sub'] as const;
const BODY_MAX = 10_000;

/**
 * Case workspace (M16 §7.5): the report, the reporter thread (what the reporter sees), private team notes (never shown to the reporter),
 * evidence, the team and the status history. Every open is audited server-side; a person outside the case team gets 404.
 */
export function CasePage() {
  const { t } = useTranslation();
  const { ref } = useParams({ strict: false }) as { ref: string };
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const q = useApiQuery<CaseDetail>([...VIO_KEY, 'case', ref], `/violations/cases/${encodeURIComponent(ref)}`, { retry: false });
  const [tab, setTab] = useState<'thread' | 'notes'>('thread');
  const [message, setMessage] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [statusTo, setStatusTo] = useState<CaseStatus | null>(null);
  const [assign, setAssign] = useState(false);
  const fileInput = useRef<HTMLInputElement>(null);
  const base = `/violations/cases/${encodeURIComponent(ref)}`;
  const refresh = () => qc.invalidateQueries({ queryKey: VIO_KEY });

  if (q.isPending) return <div className="page"><Skeleton className="h-8 w-60" /><Card className="mt-4"><ScreenState kind="loading" /></Card></div>;
  if (q.isError) return q.error.status === 404 || q.error.status === 403
    ? <div className="page"><Card><ScreenState kind="empty" title={t('vio.case.notFound')} description={t('vio.case.notFoundD')} /></Card></div>
    : <div className="page"><Card><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card></div>;
  const c = q.data;
  const closed = c.status.startsWith('closed');

  const run = async (fn: () => Promise<unknown>, ok?: string) => {
    setBusy(true);
    try { await fn(); if (ok) toast.success(ok); await refresh(); return true; } catch (e) { onError(e); return false; } finally { setBusy(false); }
  };
  const send = (kind: 'messages' | 'notes') => {
    const body = (kind === 'messages' ? message : note).trim();
    if (!body) return;
    void run(() => api.post(`${base}/${kind}`, { body }), t(kind === 'messages' ? 'vio.case.sent' : 'vio.case.noted')).then((ok) => { if (ok) (kind === 'messages' ? setMessage : setNote)(''); });
  };
  const addEvidence = (files: FileList | null) => {
    const list = Array.from(files ?? []);
    if (list.length === 0) return;
    void run(async () => {
      const ids = [];
      for (const f of list) ids.push(await uploadEvidence(f, '/api/v1/violations', false, 'team')); // kept intact (not the reporter channel)
      await api.post(`${base}/evidence`, { fileIds: ids });
    }, t('vio.case.evidenceAdded'));
  };
  const openEvidence = (id: string) => void api.get<{ url: string }>(`${base}/evidence/${id}`).then((r) => window.open(r.url, '_blank', 'noopener')).catch(onError);

  return (
    <div className="page" data-testid="vio-case" data-ref={c.ref} data-status={c.status}>
      <Link to="/$page" params={{ page: 'cases' }} className="link text-[13px] inline-flex items-center gap-1"><ArrowLeft className="ic rtl:rotate-180" aria-hidden />{t('nav.cases')}</Link>
      <div className="page-h mt-2">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2">
            <h2 className="page-title font-mono" dir="ltr">{c.key}</h2>
            <CaseStatusChip status={c.status} />
            {c.severity && <SeverityChip severity={c.severity} />}
            {c.anonymous ? <Chip tone="violet" dot={false} icon={<VenetianMask className="ic" aria-hidden />}>{t('vio.reporter.anon')}</Chip>
              : <Chip tone="slate" dot={false} icon={<User className="ic" aria-hidden />}>{c.reporterName ?? t('vio.reporter.named')}</Chip>}
          </div>
          <p className="page-sub"><span dir="ltr">{c.ref}</span> · {c.category} · {t('vio.case.opened', { date: fmt.dateOf(c.openedAt) })}</p>
          <p className="text-[12.5px] mt-1 flex items-center gap-1.5 c-danger" data-testid="vio-logged"><Lock className="ic" aria-hidden />{t('vio.case.logged')}</p>
        </div>
        <div className="flex flex-wrap gap-2">
          {c.canTransition && c.nextStatuses.map((s) => (
            <Button key={s} variant={s.startsWith('closed') ? 'secondary' : 'primary'} size="sm" disabled={busy} onClick={() => setStatusTo(s)} data-testid={`vio-to-${s}`}>
              {closed ? t('vio.action.reopen') : t(`vio.action.${s}`)}
            </Button>
          ))}
          {c.itsmEnabled && <Button size="sm" variant="ghost" disabled={busy} data-testid="vio-itsm"
            onClick={() => void run(() => api.post(`${base}/export-itsm`), t('vio.case.itsmDone'))}><ExternalLink className="ic" aria-hidden />{t('vio.case.itsm')}</Button>}
        </div>
      </div>

      <Card className="mt-4 p-5"><CaseStepper steps={STEPS} current={c.status} label={t('vio.case.progress')} /></Card>

      <div className="grid grid-cols-1 lg:grid-cols-[1fr_320px] gap-4 mt-4">
        <div className="flex flex-col gap-4 min-w-0">
          <Card>
            <CardHeader icon={<ShieldAlert />} tone="t-red" title={t('vio.case.report')} />
            <div className="px-5 pt-4 pb-5">
              {c.documentCode && <div className="text-[13px] mb-2"><FileText className="ic inline me-1" aria-hidden /><span className="id" dir="ltr">{c.documentCode}</span> {c.documentTitle}</div>}
              <p className="whitespace-pre-wrap text-[14px] leading-relaxed" dir="auto" data-testid="vio-description">{c.description}</p>
              {c.finding && <div className="callout mt-4" data-testid="vio-finding"><div className="font-semibold text-[13px] mb-1"><Gavel className="ic inline me-1" aria-hidden />{t('vio.case.finding')}</div><p className="whitespace-pre-wrap" dir="auto">{c.finding}</p></div>}
            </div>
          </Card>

          <Card>
            <Tabs label={t('vio.case.conversation')} value={tab} onChange={(v) => setTab(v as 'thread' | 'notes')}
              items={[{ id: 'thread', label: t('vio.case.thread'), count: c.messages.length, testId: 'vio-tab-thread' }, { id: 'notes', label: t('vio.case.notes'), count: c.notes.length, testId: 'vio-tab-notes' }]} />
            {tab === 'thread' ? (
              <div className="p-5">
                <p className="text-[12.5px] muted mb-3 flex items-center gap-1.5"><MessageSquare className="ic" aria-hidden />{t('vio.case.threadHint')}</p>
                <div className="flex flex-col gap-3" role="log" aria-label={t('vio.case.thread')} data-testid="vio-thread">
                  {c.messages.length === 0 && <p className="muted text-[13px]">{t('vio.case.noMessages')}</p>}
                  {c.messages.map((m) => (
                    <div key={m.id} className={m.side === 'team' ? 'chat-u' : 'chat-a'} data-testid="vio-msg" data-side={m.side}>
                      <div className="text-[11.5px] opacity-80 mb-1">{m.side === 'team' ? (m.author ?? t('vio.side.team')) : t('vio.side.reporter')} · {fmt.dateTime(m.at)}</div>
                      <div className="whitespace-pre-wrap text-[13.5px]" dir="auto">{m.body}</div>
                    </div>
                  ))}
                </div>
                {!closed && (
                  <div className="mt-4 flex flex-col gap-2">
                    <Textarea rows={3} maxLength={BODY_MAX} value={message} onChange={(e) => setMessage(e.target.value)} aria-label={t('vio.case.messagePh')} placeholder={t('vio.case.messagePh')} data-testid="vio-message" />
                    <div className="flex justify-end"><Button variant="primary" size="sm" disabled={busy || !message.trim()} onClick={() => send('messages')} data-testid="vio-send">{t('vio.case.send')}</Button></div>
                  </div>
                )}
              </div>
            ) : (
              <div className="p-5">
                <p className="text-[12.5px] muted mb-3 flex items-center gap-1.5"><Lock className="ic" aria-hidden />{t('vio.case.notesHint')}</p>
                <ol className="flex flex-col gap-3" data-testid="vio-notes">
                  {c.notes.length === 0 && <li className="muted text-[13px]">{t('vio.case.noNotes')}</li>}
                  {c.notes.map((n) => (
                    <li key={n.id} className="p-3 rounded-xl bg-[var(--surface-2)] border border-[var(--border)]" data-testid="vio-note">
                      <div className="flex items-center gap-2 text-[12px] muted mb-1"><Avatar name={n.author.name} seed={n.author.id} size="sm" />{n.author.name} · {fmt.dateTime(n.at)}</div>
                      <div className="whitespace-pre-wrap text-[13.5px]" dir="auto">{n.body}</div>
                    </li>
                  ))}
                </ol>
                <div className="mt-4 flex flex-col gap-2">
                  <Textarea rows={3} maxLength={BODY_MAX} value={note} onChange={(e) => setNote(e.target.value)} aria-label={t('vio.case.notePh')} placeholder={t('vio.case.notePh')} data-testid="vio-note-input" />
                  <div className="flex justify-end"><Button size="sm" disabled={busy || !note.trim()} onClick={() => send('notes')} data-testid="vio-add-note"><StickyNote className="ic" aria-hidden />{t('vio.case.addNote')}</Button></div>
                </div>
              </div>
            )}
          </Card>
        </div>

        <div className="flex flex-col gap-4 min-w-0">
          <Card>
            <CardHeader icon={<Gavel />} tone="t-amber" title={t('vio.col.severity')} />
            <div className="px-5 pt-4 pb-5">
              <Select aria-label={t('vio.col.severity')} value={c.severity ?? ''} disabled={busy || closed || !c.canTransition} data-testid="vio-severity-select"
                onChange={(e) => void run(() => api.patch(base, { severity: e.target.value || null }), t('vio.case.saved'))}
                options={[{ value: '', label: t('vio.sev.unset') }, ...SEVERITIES.map((s) => ({ value: s, label: t(`vio.sev.${s}`) }))]} />
            </div>
          </Card>
          <Card>
            <CardHeader icon={<Users />} tone="t-violet" title={t('vio.case.team')} count={String(c.team.length)}
              actions={c.canAssign ? <Button size="sm" variant="ghost" onClick={() => setAssign(true)} data-testid="vio-assign"><UserPlus className="ic" aria-hidden />{t('vio.case.addMember')}</Button> : undefined} />
            <ul className="px-5 pt-4 pb-5 flex flex-col gap-2" data-testid="vio-team">
              {c.team.map((m) => (
                <li key={m.userId} className="flex items-center gap-2" data-testid="vio-member">
                  <Avatar name={m.name} seed={m.userId} size="sm" />
                  <span className="flex-1 min-w-0 truncate text-[13.5px]">{m.name}</span>
                  <Chip tone={m.role === 'lead' ? 'navy' : 'slate'} dot={false}>{t(`vio.role.${m.role}`)}</Chip>
                  {c.canAssign && <button type="button" className="icon-btn" aria-label={t('vio.case.removeMember', { name: m.name })} disabled={busy}
                    onClick={() => void run(() => api.delete(`${base}/members/${m.userId}`), t('vio.case.removed'))}><Trash2 className="ic" aria-hidden /></button>}
                </li>
              ))}
            </ul>
          </Card>
          <Card>
            <CardHeader icon={<Paperclip />} tone="t-teal" title={t('vio.case.evidence')} count={String(c.evidence.length)}
              actions={!closed ? <Button size="sm" variant="ghost" disabled={busy} onClick={() => fileInput.current?.click()} data-testid="vio-add-evidence"><Upload className="ic" aria-hidden />{t('vio.case.upload')}</Button> : undefined} />
            <input ref={fileInput} type="file" multiple className="sr-only" tabIndex={-1} aria-hidden data-testid="vio-evidence-file" onChange={(e) => { addEvidence(e.target.files); e.target.value = ''; }} />
            <ul className="px-5 pt-4 pb-5 flex flex-col gap-2" data-testid="vio-evidence">
              {c.evidence.length === 0 && <li className="muted text-[13px]">{t('vio.case.noEvidence')}</li>}
              {c.evidence.map((ev) => (
                <li key={ev.id} className="flex items-center gap-2 text-[13px]">
                  <FileText className="ic muted" aria-hidden />
                  <button type="button" className="link truncate flex-1 text-start" dir="auto" disabled={ev.status !== 'clean'} onClick={() => openEvidence(ev.id)}>{ev.name}</button>
                  <Chip tone={ev.side === 'reporter' ? 'violet' : 'slate'} dot={false}>{t(`vio.side.${ev.side}`)}</Chip>
                </li>
              ))}
            </ul>
          </Card>
          <Card>
            <CardHeader icon={<History />} title={t('vio.case.history')} />
            <div className="px-5 pt-4 pb-5" data-testid="vio-history">
              <Timeline items={[...c.history].reverse().map((h) => ({
                icon: <History />, tone: h.to.startsWith('closed') ? 'green' : 'navy',
                title: <>{t(`vio.status.${h.to}`)}{h.reason ? <span className="muted"> — {h.reason}</span> : null}</>,
                meta: `${h.by ?? t('vio.side.system')} · ${fmt.dateTime(h.at)}`,
              }))} />
            </div>
          </Card>
        </div>
      </div>

      {statusTo && <StatusModal to={statusTo} reopen={closed} busy={busy} onClose={() => setStatusTo(null)}
        onConfirm={(reason, finding) => void run(() => api.post(`${base}/status`, { to: statusTo, reason, finding }), t('vio.case.statusDone')).then((ok) => { if (ok) setStatusTo(null); })} />}
      {assign && <AssignModal exclude={c.team.map((m) => m.userId)} busy={busy} onClose={() => setAssign(false)}
        onConfirm={(userId, role) => void run(() => api.post(`${base}/members`, { userId, role }), t('vio.case.added')).then((ok) => { if (ok) setAssign(false); })} />}
    </div>
  );
}

function StatusModal({ to, reopen, busy, onClose, onConfirm }: { to: CaseStatus; reopen: boolean; busy: boolean; onClose: () => void; onConfirm: (reason: string | null, finding: string | null) => void }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState('');
  const [finding, setFinding] = useState('');
  const closing = to.startsWith('closed');
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} closeLabel={t('vio.form.cancel')} title={reopen ? t('vio.action.reopen') : t(`vio.action.${to}`)} description={closing ? t('vio.case.closeHint') : undefined}
      footer={<><Button variant="ghost" onClick={onClose}>{t('vio.form.cancel')}</Button>
        <Button variant="primary" disabled={busy || (closing && !finding.trim())} onClick={() => onConfirm(reason.trim() || null, closing ? finding.trim() : null)} data-testid="vio-status-confirm">{t('vio.case.confirm')}</Button></>}>
      {closing && <Field label={t('vio.case.finding')} required>{(id, d) => <Textarea id={id} aria-describedby={d} rows={4} maxLength={BODY_MAX} value={finding} onChange={(e) => setFinding(e.target.value)} data-testid="vio-finding-input" />}</Field>}
      <Field label={t('vio.case.reason')}>{(id, d) => <Textarea id={id} aria-describedby={d} rows={2} maxLength={1000} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="vio-reason" />}</Field>
    </Modal>
  );
}

function AssignModal({ exclude, busy, onClose, onConfirm }: { exclude: string[]; busy: boolean; onClose: () => void; onConfirm: (userId: string, role: 'lead' | 'member') => void }) {
  const { t } = useTranslation();
  const people = useApiQuery<{ items: PersonRef[] }>([...VIO_KEY, 'investigators'], '/violations/investigators');
  const [user, setUser] = useState('');
  const [role, setRole] = useState<'lead' | 'member'>('member');
  const options = (people.data?.items ?? []).filter((p) => !exclude.includes(p.id));
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} closeLabel={t('vio.form.cancel')} title={t('vio.case.addMember')} description={t('vio.case.addMemberD')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('vio.form.cancel')}</Button><Button variant="primary" disabled={busy || !user} onClick={() => onConfirm(user, role)} data-testid="vio-assign-confirm">{t('vio.case.addMember')}</Button></>}>
      <Field label={t('vio.case.person')} required>{(id, d) => <Select id={id} aria-describedby={d} value={user} onChange={(e) => setUser(e.target.value)} data-testid="vio-assign-user"
        options={[{ value: '', label: people.isPending ? t('vio.form.loading') : t('vio.form.select') }, ...options.map((p) => ({ value: p.id, label: p.name }))]} />}</Field>
      <Field label={t('vio.case.role')}>{(id, d) => <Select id={id} aria-describedby={d} value={role} onChange={(e) => setRole(e.target.value as 'lead' | 'member')} data-testid="vio-assign-role"
        options={[{ value: 'member', label: t('vio.role.member') }, { value: 'lead', label: t('vio.role.lead') }]} />}</Field>
    </Modal>
  );
}
