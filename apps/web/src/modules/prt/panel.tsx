import { useMemo, useState } from 'react';
import { useRouter } from '@tanstack/react-router';
import { ChevronRight, Flag, MessageCircleQuestion, ShieldAlert, Sparkles, TicketCheck } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import { Avatar, Button, Card, CardHeader, Chip, Field, Modal, Select, Textarea, cn, toast } from '@epms/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useSession } from '../../lib/session';
import { useApiErrorToast, useBilingual } from '../iam/lib';
import type { DocumentDetail, PublishedContent } from '../lib/types';
import { useReadingLanguage } from '../lib/reading';
import { PRT_KEY, requestQuickTarget, useAckStates } from './lib';
import type { Question } from './types';

const BODY_MIN = 5, BODY_MAX = 2000;

/** Header chip "Overdue" when my acknowledgment of this document is overdue (M12 §7.2). */
export function MyOverdueFlag({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const { map } = useAckStates();
  if (map.get(detail.document.id)?.state !== 'overdue') return null;
  return <Chip tone="red" dot={false} icon={<Flag />} data-testid="my-overdue-flag">{t('prt.doc.myOverdue')}</Chip>;
}

/** Quick actions card on the document page (M12 §7.2): ask the owner, the assistant (flag), request an exception, report a concern. */
export function QuickActions({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const { can, flags, me } = useSession();
  const router = useRouter();
  const [ask, setAsk] = useState(false);
  const doc = detail.document;
  const published = doc.status === 'published' || doc.status === 'under_revision';
  const isOwner = !!me && doc.owner?.id === me.userId;
  const target = { published, flags, can: (p: string) => can(perm(p)), code: doc.code };
  const excTarget = requestQuickTarget('exception', target);
  const reportTarget = requestQuickTarget('report', target);
  const rows = [
    published && !isOwner && { id: 'ask', icon: MessageCircleQuestion, tone: 't-violet', onClick: () => setAsk(true) },
    published && flags['ai.assistant'] && can(perm('ai.qa')) && { id: 'ai', icon: Sparkles, tone: 't-sky', onClick: () => window.dispatchEvent(new CustomEvent('epms:assistant', { detail: { documentId: doc.id } })) },
    excTarget && { id: 'exception', icon: TicketCheck, tone: 't-green', onClick: () => void router.navigate({ to: '/$page', params: { page: 'requests' }, search: excTarget }) },
    reportTarget && { id: 'report', icon: ShieldAlert, tone: 't-red', onClick: () => void router.navigate({ to: '/$page', params: { page: 'requests' }, search: reportTarget }) },
  ].filter(Boolean) as { id: string; icon: typeof Sparkles; tone: string; onClick: () => void }[];
  if (rows.length === 0) return null;
  return (
    <Card data-testid="quick-actions">
      <CardHeader title={t('prt.qa.title')} />
      <ul className="px-2 pb-2">
        {rows.map((r) => (
          <li key={r.id}>
            <button type="button" onClick={r.onClick} className="w-full flex items-center gap-3 p-2.5 rounded-xl hover:bg-[var(--surface-2)] text-start min-h-[44px]" data-testid={`qa-${r.id}`}>
              <span className={cn('tile sm', r.tone)} aria-hidden><r.icon className="ic" /></span>
              <span className="min-w-0 flex-1"><span className="strong block">{t(`prt.qa.${r.id}`)}</span><span className="text-[12px] muted block">{t(`prt.qa.${r.id}Sub`)}</span></span>
              <ChevronRight className="ic muted rtl:-scale-x-100" aria-hidden />
            </button>
          </li>
        ))}
      </ul>
      {ask && <AskOwnerModal detail={detail} onClose={() => setAsk(false)} />}
    </Card>
  );
}

function AskOwnerModal({ detail, onClose }: { detail: DocumentDetail; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const doc = detail.document;
  const code = doc.code;
  const content = useApiQuery<PublishedContent>(['lib', 'content', code], `/lib/documents/${encodeURIComponent(code)}/content`);
  const [clause, setClause] = useState('');
  const [body, setBody] = useState('');
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  // Clause labels and the question's language follow the content language the reader picked, not the UI language.
  const contentLang = useReadingLanguage(code, i18n.language === 'ar' ? 'ar' : 'en');
  const options = useMemo(() => [{ value: '', label: t('prt.ask.noClause') }, ...(content.data?.clauses ?? []).filter((c) => !c.heading).map((c) => {
    const text = (contentLang === 'ar' ? c.textAr ?? c.textEn : c.textEn ?? c.textAr) ?? '';
    return { value: c.stableKey, label: `${c.number} — ${text.length > 60 ? `${text.slice(0, 60)}…` : text}` };
  })], [content.data, contentLang, t]);
  const trimmed = body.trim();
  const error = !trimmed ? t('prt.ask.required') : trimmed.length < BODY_MIN ? t('prt.ask.tooShort', { n: BODY_MIN }) : trimmed.length > BODY_MAX ? t('prt.ask.tooLong', { n: BODY_MAX }) : null;
  const submit = async () => {
    setTouched(true);
    if (error) return;
    setBusy(true);
    try {
      await api.post<Question>(`/prt/documents/${doc.id}/questions`, { clauseKey: clause || null, body: trimmed });
      toast.success(t('prt.ask.sent'));
      void qc.invalidateQueries({ queryKey: [...PRT_KEY, 'questions'] });
      onClose();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const owner = doc.owner;
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t('prt.ask.title')} closeLabel={t('hdr.close')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void submit()} data-testid="ask-submit">{t('prt.ask.submit')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="ask-modal">
        <div className="flex items-center gap-3">
          <span className="tile t-violet" aria-hidden><MessageCircleQuestion className="ic" /></span>
          {owner && <div className="flex items-center gap-2 min-w-0"><Avatar name={L(owner.nameEn, owner.nameAr)} seed={owner.id} size="sm" /><span className="truncate">{t('prt.ask.owner', { name: L(owner.nameEn, owner.nameAr) })}</span></div>}
        </div>
        <Field label={t('prt.ask.clause')} optionalLabel={t('common.optional')}>
          {(id, describedBy) => <Select id={id} aria-describedby={describedBy} options={options} value={clause} onChange={(e) => setClause(e.target.value)} data-testid="ask-clause" />}
        </Field>
        <Field label={t('prt.ask.question')} required error={touched ? error ?? undefined : undefined} help={t('prt.ask.help')}>
          {(id, describedBy) => <Textarea id={id} aria-describedby={describedBy} rows={5} value={body} maxLength={BODY_MAX} onChange={(e) => setBody(e.target.value)} onBlur={() => setTouched(true)} invalid={touched && !!error}
            placeholder={t('prt.ask.placeholder')} data-testid="ask-body" />}
        </Field>
      </div>
    </Modal>
  );
}

/** Header button for the owner (and policy administration): open this document's questions in the owner inbox. */
export function OwnerQuestionsButton({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const { me, can } = useSession();
  const router = useRouter();
  const doc = detail.document;
  if (!(me && doc.owner?.id === me.userId) && !can(perm('pub.publish_retire'))) return null;
  return (
    <Button variant="secondary" size="sm" icon={<MessageCircleQuestion />} data-testid="owner-questions-btn"
      onClick={() => void router.navigate({ to: '/documents/questions', search: { document: doc.code } })}>{t('prt.doc.questions')}</Button>
  );
}
