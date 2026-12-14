import { useEffect, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { BookPlus, CircleCheck, FilePlus2, Inbox, MessageCircleQuestion, MessageCircleReply } from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Card, CardHeader, Chip, Drawer, Field, Input, PillTabs, ScreenState, TableSkeleton, Tabs, Textarea, toast, type ChipTone } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { PRT_KEY } from '../lib';
import type { Question, QuestionStatus } from '../types';
import { perm } from '@epms/permissions';
import { useSession } from '../../../lib/session';
import { EXC_KEY } from '../../exc/lib';
import { RequestModal } from '../../exc/RequestModal';
import { RegisterTable } from '../../exc/RegisterTable';
import type { ExcRow } from '../../exc/types';
import { MyReports } from '../../vio/MyReports';
import { ReportModal } from '../../vio/ReportModal';

const STATUS_TONE: Record<QuestionStatus, ChipTone> = { open: 'amber', answered: 'green', closed: 'slate' };
export function QuestionStatusChip({ status }: { status: QuestionStatus }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONE[status]} data-testid="q-status" data-status={status}>{t(`prt.q.status.${status}`)}</Chip>;
}

const ANSWER_MAX = 4000, FAQ_MAX = 2000;
const ARABIC = /[\u0600-\u06FF\u0750-\u077F]/;

/** Owner inbox (M12 §7.2): questions on documents I own (or answer for as a delegate / policy administration); answer, then promote to the FAQ. */
export function OwnerQuestionsPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const search = useSearch({ strict: false }) as { document?: string };
  const [status, setStatus] = useState<'open' | 'all'>('open');
  const [openId, setOpenId] = useState<string | null>(null);
  const q = useApiQuery<{ items: Question[] }>([...PRT_KEY, 'questions', 'owner', status], `/prt/questions?role=owner${status === 'open' ? '&status=open' : ''}`);
  // ?document=POL-IT-0012 (notification link, document header button) narrows the list to that document.
  const items = (q.data?.items ?? []).filter((x) => !search.document || x.documentCode === search.document);
  return (
    <div className="page" data-testid="owner-questions">
      <div className="page-h">
        <div><h2 className="page-title">{t('prt.inbox.title')}</h2><p className="page-sub">{t('prt.inbox.sub')}</p></div>
        <PillTabs label={t('prt.inbox.filter')} value={status} onChange={(v) => setStatus(v as 'open' | 'all')} items={[{ id: 'open', label: t('prt.inbox.open'), testId: 'inbox-open' }, { id: 'all', label: t('prt.inbox.all'), testId: 'inbox-all' }]} />
      </div>
      <Card>
        <CardHeader icon={<Inbox />} title={t('prt.inbox.questions')} count={q.data ? items.length : undefined}
          actions={search.document ? <Link to="/documents/questions" className="btn btn-ghost btn-sm" data-testid="inbox-clear-doc">{t('prt.inbox.allDocs', { code: search.document })}</Link> : undefined} />
        {q.isPending ? <TableSkeleton rows={5} cols={5} />
          : q.error ? <ScreenState kind={q.error.status === 403 ? 'forbidden' : 'error'} traceId={q.error.traceId} onRetry={() => void q.refetch()} />
          : items.length === 0 ? <ScreenState kind={status === 'open' ? 'success' : 'empty'} title={t(status === 'open' ? 'prt.inbox.emptyOpen' : 'prt.inbox.empty')} />
          : (
            <div className="tbl-wrap">
              <table className="tbl" data-testid="inbox-table">
                <thead><tr><th>{t('prt.col.document')}</th><th className="hidden md:table-cell">{t('prt.q.clause')}</th><th>{t('prt.q.question')}</th><th className="hidden lg:table-cell">{t('prt.q.asked')}</th><th>{t('prt.col.status')}</th></tr></thead>
                <tbody>
                  {items.map((x) => (
                    <tr key={x.id} className="cursor-pointer" onClick={() => setOpenId(x.id)} data-testid="inbox-row" data-code={x.documentCode}>
                      <td className="max-w-[240px]"><div className="strong truncate" dir="auto">{L(x.titleEn, x.titleAr)}</div><div className="id">{x.documentCode}</div></td>
                      <td className="hidden md:table-cell num" dir="ltr">{x.clauseNumber ? `§${x.clauseNumber}` : '—'}</td>
                      <td className="max-w-[320px]">
                        <button type="button" className="truncate block max-w-full text-start hover:underline" dir="auto" onClick={(e) => { e.stopPropagation(); setOpenId(x.id); }} data-testid="inbox-open-q">{x.body}</button>
                      </td>
                      <td className="hidden lg:table-cell text-[12.5px]">{fmt.dateTime(x.createdAt)}</td>
                      <td><QuestionStatusChip status={x.status} />{x.promoted && <Chip tone="violet" dot={false} className="ms-1">{t('prt.q.inFaq')}</Chip>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
      </Card>
      {openId && <AnswerDrawerLoader id={openId} onClose={() => setOpenId(null)} />}
    </div>
  );
}

/** The drawer reads the question by id, so it stays open after answering even when the list only shows open questions. */
function AnswerDrawerLoader({ id, onClose }: { id: string; onClose: () => void }) {
  const q = useApiQuery<Question>([...PRT_KEY, 'questions', 'one', id], `/prt/questions/${id}`);
  return q.data ? <AnswerDrawer q={q.data} onClose={onClose} /> : null;
}

function AnswerDrawer({ q, onClose }: { q: Question; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [answer, setAnswer] = useState('');
  const [busy, setBusy] = useState(false);
  const [promoting, setPromoting] = useState(false);
  const [faq, setFaq] = useState({ qEn: '', qAr: '', aEn: '', aAr: '' });
  // Prefill each FAQ field from the question and answer, by the script they are written in (each may be in either language).
  useEffect(() => {
    const ar = (x: string | null) => !!x && ARABIC.test(x);
    const answer = q.answer ?? '';
    setFaq({ qEn: ar(q.body) ? '' : q.body, qAr: ar(q.body) ? q.body : '', aEn: ar(answer) ? '' : answer, aAr: ar(answer) ? answer : '' });
  }, [q.id, q.body, q.answer]);
  const refresh = () => qc.invalidateQueries({ queryKey: [...PRT_KEY, 'questions'] });
  const send = async () => {
    if (!answer.trim()) return;
    setBusy(true);
    try { await api.post(`/prt/questions/${q.id}/answer`, { body: answer.trim() }); toast.success(t('prt.inbox.answered')); setAnswer(''); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const need = (v: string, required: boolean) => (required && !v.trim()) || v.length > FAQ_MAX;
  const faqInvalid = need(faq.qEn, true) || need(faq.aEn, true) || need(faq.qAr, q.requiresArabic) || need(faq.aAr, q.requiresArabic);
  const promote = async () => {
    if (faqInvalid) return;
    setBusy(true);
    try {
      await api.post(`/prt/questions/${q.id}/promote`, { qEn: faq.qEn, qAr: faq.qAr || null, aEn: faq.aEn, aAr: faq.aAr || null });
      toast.success(t('prt.inbox.promoted'));
      setPromoting(false);
      await refresh();
      void qc.invalidateQueries({ queryKey: ['trn'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const footer = q.canAnswer
    ? <Button variant="primary" icon={<MessageCircleReply />} loading={busy} disabled={!answer.trim()} onClick={() => void send()} data-testid="answer-submit">{t('prt.inbox.answer')}</Button>
    : promoting ? <><Button variant="secondary" onClick={() => setPromoting(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} disabled={faqInvalid} onClick={() => void promote()} data-testid="promote-submit">{t('prt.inbox.promote')}</Button></>
    : q.canPromote ? <Button variant="primary" icon={<BookPlus />} onClick={() => setPromoting(true)} data-testid="promote-start">{t('prt.inbox.promote')}</Button>
    : undefined;
  return (
    <Drawer open onOpenChange={(o) => { if (!o) onClose(); }} title={t('prt.inbox.drawer')} closeLabel={t('hdr.close')} footer={footer}>
      <div className="flex flex-col gap-4" data-testid="answer-drawer">
        <div>
          <Link to="/documents/$code" params={{ code: q.documentCode }} hash={q.clauseKey ? `c${q.clauseNumber}` : undefined} className="strong hover:underline" dir="auto">{L(q.titleEn, q.titleAr)}</Link>
          <div className="flex flex-wrap items-center gap-2 mt-1"><span className="id">{q.documentCode}</span>{q.clauseNumber && <Chip tone="slate" dot={false}>§{q.clauseNumber}</Chip>}<QuestionStatusChip status={q.status} /></div>
        </div>
        <div className="p-3 rounded-xl bg-[var(--surface-2)]">
          <div className="flex items-center gap-2 text-[12.5px] muted">
            {q.asker && <Avatar name={L(q.asker.nameEn, q.asker.nameAr)} seed={q.asker.id} size="sm" />}
            <span>{q.asker ? L(q.asker.nameEn, q.asker.nameAr) : ''}</span><span>·</span><span>{fmt.dateTime(q.createdAt)}</span>
          </div>
          <p className="mt-2 whitespace-pre-wrap" dir="auto" lang={q.language} data-testid="drawer-question">{q.body}</p>
        </div>
        {q.answer && (
          <div className="p-3 rounded-xl border border-[var(--border)]" data-testid="drawer-answer">
            <div className="flex items-center gap-2 text-[12.5px] muted"><CircleCheck className="ic c-success" aria-hidden />{q.answeredBy ? L(q.answeredBy.nameEn, q.answeredBy.nameAr) : ''}{q.answeredAt && <> · {fmt.dateTime(q.answeredAt)}</>}</div>
            <p className="mt-2 whitespace-pre-wrap" dir="auto">{q.answer}</p>
          </div>
        )}
        {q.canAnswer && (
          <Field label={t('prt.inbox.yourAnswer')} required help={t('prt.inbox.answerHelp')}>
            {(id, describedBy) => <Textarea id={id} aria-describedby={describedBy} rows={6} maxLength={ANSWER_MAX} value={answer} onChange={(e) => setAnswer(e.target.value)} data-testid="answer-body" />}
          </Field>
        )}
        {q.promoted && <Chip tone="violet" dot={false} icon={<BookPlus />}>{t('prt.q.inFaq')}</Chip>}
        {promoting && (
          <div className="flex flex-col gap-3" data-testid="promote-form">
            <p className="text-[12.5px] muted">{t('prt.inbox.promoteNote')}</p>
            <Field label={t('prt.inbox.qEn')} required>{(id, describedBy) => <Input id={id} aria-describedby={describedBy} lang="en" dir="ltr" value={faq.qEn} maxLength={FAQ_MAX} onChange={(e) => setFaq({ ...faq, qEn: e.target.value })} data-testid="faq-q-en" />}</Field>
            <Field label={t('prt.inbox.aEn')} required>{(id, describedBy) => <Textarea id={id} aria-describedby={describedBy} lang="en" dir="ltr" rows={3} value={faq.aEn} maxLength={FAQ_MAX} onChange={(e) => setFaq({ ...faq, aEn: e.target.value })} data-testid="faq-a-en" />}</Field>
            <Field label={t('prt.inbox.qAr')} required={q.requiresArabic} optionalLabel={q.requiresArabic ? undefined : t('common.optional')}>{(id, describedBy) => <Input id={id} aria-describedby={describedBy} lang="ar" dir="rtl" value={faq.qAr} maxLength={FAQ_MAX} onChange={(e) => setFaq({ ...faq, qAr: e.target.value })} data-testid="faq-q-ar" />}</Field>
            <Field label={t('prt.inbox.aAr')} required={q.requiresArabic} optionalLabel={q.requiresArabic ? undefined : t('common.optional')}>{(id, describedBy) => <Textarea id={id} aria-describedby={describedBy} lang="ar" dir="rtl" rows={3} value={faq.aAr} maxLength={FAQ_MAX} onChange={(e) => setFaq({ ...faq, aAr: e.target.value })} data-testid="faq-a-ar" />}</Field>
          </div>
        )}
      </div>
    </Drawer>
  );
}

/** My requests (`/requests`): M12 adds "My questions"; exceptions (M14) and reports (M16) add their own sections. */
export function RequestsPage() {
  const { t } = useTranslation();
  const { can, flags } = useSession();
  const search = useSearch({ from: '/$page' }) as { section?: string; modal?: string; doc?: string };
  const navigate = useNavigate();
  const mayRequest = can(perm('exc.request')) && !!flags.exceptions;
  const mayReport = can(perm('vio.report')) && !!flags.violations;
  const section = search.section ?? (mayRequest ? 'exceptions' : mayReport ? 'reports' : 'questions');
  const go = (patch: { section?: string; modal?: string; doc?: string }) =>
    void navigate({ to: '/$page', params: { page: 'requests' }, search: { section, ...patch }, replace: true });
  const tabs = [
    ...(mayRequest ? [{ id: 'exceptions', label: t('exc.mine.tab'), testId: 'req-tab-exceptions' }] : []),
    ...(mayReport ? [{ id: 'reports', label: t('vio.mine.tab'), testId: 'req-tab-reports' }] : []),
    { id: 'questions', label: t('prt.requests.questions'), testId: 'req-tab-questions' },
  ];
  return (
    <div className="page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.requests')}</h2><p className="page-sub">{t('prt.requests.sub')}</p></div></div>
      <Card>
        <Tabs label={t('nav.requests')} value={section} onChange={(v) => go({ section: v })} items={tabs} />
        {section === 'exceptions' && mayRequest ? <MyExceptions onNew={() => go({ section: 'exceptions', modal: 'add' })} />
          : section === 'reports' && mayReport ? <MyReports onNew={() => go({ section: 'reports', modal: 'report' })} />
          : <MyQuestions />}
      </Card>
      {mayRequest && search.modal === 'add' && <RequestModal open initialDoc={search.doc} onClose={() => go({ section: 'exceptions' })} />}
      {mayReport && search.modal === 'report' && <ReportModal open initialDoc={search.doc} onClose={() => go({ section: 'reports' })} />}
    </div>
  );
}

/** My exception requests (M14 §7.1): status and expiry of what I asked for, and the New request button. */
function MyExceptions({ onNew }: { onNew: () => void }) {
  const { t } = useTranslation();
  const q = useApiQuery<{ items: ExcRow[] }>([...EXC_KEY, 'mine'], '/exceptions/mine');
  return (
    <div data-testid="my-exceptions">
      <div className="flex items-center justify-between gap-3 px-5 py-3">
        <div><div className="font-semibold">{t('exc.mine.title')}{q.data && <span className="card-count"> · {q.data.items.length}</span>}</div><div className="text-[12.5px] muted">{t('exc.mine.sub')}</div></div>
        <Button variant="primary" size="sm" onClick={onNew} data-testid="exc-new"><FilePlus2 className="ic" aria-hidden />{t('exc.mine.new')}</Button>
      </div>
      {q.isPending ? <TableSkeleton rows={4} cols={5} />
        : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
        : q.data.items.length === 0 ? <ScreenState kind="empty" title={t('exc.mine.empty')} description={t('exc.mine.emptyD')} />
        : <RegisterTable rows={q.data.items} compact />}
    </div>
  );
}

function MyQuestions() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const q = useApiQuery<{ items: Question[] }>([...PRT_KEY, 'questions', 'mine'], '/prt/questions');
  if (q.isPending) return <TableSkeleton rows={4} cols={3} />;
  if (q.error) return <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />;
  if (q.data.items.length === 0) return <ScreenState kind="empty" title={t('prt.mine.empty.t')} description={t('prt.mine.empty.d')} />;
  return (
    <ul className="divide-y divide-[var(--border)]" data-testid="my-questions">
      {q.data.items.map((x) => (
        <li key={x.id} className="p-4 flex flex-col gap-2" data-testid="my-question" data-code={x.documentCode} data-status={x.status}>
          <div className="flex flex-wrap items-center gap-2">
            <span className="tile sm t-violet" aria-hidden><MessageCircleQuestion className="ic" /></span>
            <Link to="/documents/$code" params={{ code: x.documentCode }} className="strong hover:underline" dir="auto">{L(x.titleEn, x.titleAr)}</Link>
            <span className="id">{x.documentCode}</span>
            {x.clauseNumber && <Chip tone="slate" dot={false}>§{x.clauseNumber}</Chip>}
            <QuestionStatusChip status={x.status} />
            <span className="text-[12px] muted ms-auto">{fmt.dateTime(x.createdAt)}</span>
          </div>
          <p className="whitespace-pre-wrap" dir="auto" lang={x.language}>{x.body}</p>
          {x.answer ? (
            <div className="p-3 rounded-xl bg-[var(--success-soft)]" data-testid="my-answer">
              <div className="text-[12.5px] font-semibold flex items-center gap-1.5"><MessageCircleReply className="ic" aria-hidden />{t('prt.mine.answeredBy', { name: x.answeredBy ? L(x.answeredBy.nameEn, x.answeredBy.nameAr) : '' })}</div>
              <p className="mt-1 whitespace-pre-wrap" dir="auto">{x.answer}</p>
            </div>
          ) : <p className="text-[12.5px] muted">{t('prt.mine.waiting')}</p>}
        </li>
      ))}
    </ul>
  );
}
