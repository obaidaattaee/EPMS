import { useState } from 'react';
import { useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { CircleCheck, GraduationCap, Link2, MessagesSquare, Unlink } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Field, Input, ScreenState, TableSkeleton, toast } from '@epms/ui';
import { ConfirmModal } from '../adm/components';
import { useApiErrorToast } from '../iam/lib';
import type { DocumentDetail } from '../lib/types';
import { INT_KEY, launchHref } from './lib';
import { useIntFmt } from './components';

interface ChatLink { platform: 'teams' | 'slack'; linkedAt: string }
interface ChatLinkPreview { platform: 'teams' | 'slack'; workspace: string | null; displayName: string | null; externalUserId: string; expiresAt: string }
const LINKS_KEY = [...INT_KEY, 'chat-links'];

/**
 * `/link-chat?token=` (M20 §7.4): the first Teams/Slack interaction sends the person here. The page shows whose chat account this is and links
 * only after the person types the code the bot showed in chat and confirms (nothing is linked on load; the token is single use, 15 minutes).
 */
export function LinkChatPage() {
  const { t } = useTranslation();
  const { token } = useSearch({ strict: false }) as { token?: string };
  const preview = useApiQuery<ChatLinkPreview>([...INT_KEY, 'chat-link-preview', token ?? ''], `/int/chat/link?token=${encodeURIComponent(token ?? '')}`,
    { enabled: !!token, retry: false });
  const [code, setCode] = useState('');
  const [codeError, setCodeError] = useState<string | undefined>();
  const [state, setState] = useState<{ kind: 'idle' | 'busy' } | { kind: 'done'; link: ChatLink } | { kind: 'invalid' } | { kind: 'error'; traceId?: string }>({ kind: token ? 'idle' : 'invalid' });
  const confirm = async () => {
    setState({ kind: 'busy' }); setCodeError(undefined);
    try { setState({ kind: 'done', link: await api.post<ChatLink>('/int/chat/link', { token, code: code.trim(), confirm: true }) }); }
    catch (e) {
      if (e instanceof ApiError && e.code === 'chat_link_code_invalid') { setCodeError(t('int.chat.codeWrong')); setState({ kind: 'idle' }); return; }
      setState(e instanceof ApiError && (e.code === 'chat_link_invalid' || e.status === 404 || e.status === 410) ? { kind: 'invalid' } : { kind: 'error', traceId: e instanceof ApiError ? e.traceId : undefined });
    }
  };
  const invalid = state.kind === 'invalid' || (preview.error instanceof ApiError && (preview.error.status === 410 || preview.error.status === 404));
  return (
    <div className="min-h-screen bg-[var(--bg)] flex items-center justify-center p-4">
      <Card className="w-full max-w-md p-6" data-testid="link-chat">
        {state.kind === 'done' ? (
          <div className="flex flex-col items-center text-center gap-3" role="status">
            <span className="tile lg t-green" aria-hidden><CircleCheck className="ic" /></span>
            <h1 className="text-[18px] font-bold">{t('int.chat.linked')}</h1>
            <p className="muted text-[13.5px]" data-testid="link-chat-done">{t('int.chat.linkedD', { platform: t(`int.chat.p.${state.link.platform}`) })}</p>
          </div>
        ) : invalid ? (
          <ScreenState kind="error" title={t('int.chat.invalid')} description={t('int.chat.invalidD')} />
        ) : state.kind === 'error' ? (
          <ScreenState kind="error" traceId={state.traceId} onRetry={() => void confirm()} />
        ) : preview.isPending ? (
          <TableSkeleton rows={3} cols={1} />
        ) : preview.error ? (
          <ScreenState kind="error" traceId={preview.error.traceId} onRetry={() => void preview.refetch()} />
        ) : (
          <form className="flex flex-col items-center text-center gap-3" onSubmit={(e) => { e.preventDefault(); if (code.trim().length === 6) void confirm(); }}>
            <span className="tile lg t-violet" aria-hidden><MessagesSquare className="ic" /></span>
            <h1 className="text-[18px] font-bold">{t('int.chat.title')}</h1>
            <dl className="w-full rounded-xl bg-[var(--surface-2)] p-3 text-start text-[13px] grid grid-cols-[auto_1fr] gap-x-3 gap-y-1" data-testid="link-chat-preview">
              <dt className="muted">{t('int.chat.platform')}</dt><dd>{t(`int.chat.p.${preview.data!.platform}`)}</dd>
              <dt className="muted">{t('int.chat.workspace')}</dt><dd dir="ltr" className="font-mono text-[12px]">{preview.data!.workspace ?? '—'}</dd>
              <dt className="muted">{t('int.chat.account')}</dt><dd dir="auto">{preview.data!.displayName ?? preview.data!.externalUserId}</dd>
            </dl>
            <p className="muted text-[13.5px]">{t('int.chat.sub')}</p>
            <p className="text-[13px]">{t('int.chat.notYou')}</p>
            <div className="w-full text-start">
              <Field label={t('int.chat.code')} error={codeError} help={t('int.chat.codeHelp')}>
                {(id, describedBy) => <Input id={id} aria-describedby={describedBy} dir="ltr" inputMode="numeric" autoComplete="one-time-code" maxLength={6}
                  value={code} invalid={!!codeError} onChange={(e) => { setCode(e.target.value.replace(/\D/g, '')); setCodeError(undefined); }} data-testid="link-chat-code" />}
              </Field>
            </div>
            <Button type="submit" variant="primary" icon={<Link2 />} loading={state.kind === 'busy'} disabled={code.trim().length !== 6} data-testid="link-chat-confirm">{t('int.chat.confirm')}</Button>
          </form>
        )}
      </Card>
    </div>
  );
}

/** Profile card: the chat apps linked to my account, with Unlink. */
export function ChatLinksSection() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const links = useApiQuery<{ items: ChatLink[] }>(LINKS_KEY, '/int/chat/links/me', { retry: false });
  const [unlinking, setUnlinking] = useState<ChatLink | null>(null);
  const [busy, setBusy] = useState(false);
  if (links.error?.status === 404) return null; // the tenant has no chat apps connected
  const unlink = async () => {
    if (!unlinking) return;
    setBusy(true);
    try { await api.delete(`/int/chat/links/${unlinking.platform}`); toast.success(t('int.chat.unlinked')); setUnlinking(null); await qc.invalidateQueries({ queryKey: LINKS_KEY }); }
    catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-testid="chat-links">
      <CardHeader icon={<MessagesSquare />} tone="t-violet" title={t('int.chat.card')} subtitle={t('int.chat.cardD')} />
      {links.isPending ? <TableSkeleton rows={2} cols={2} /> : links.error ? <ScreenState kind="error" traceId={links.error.traceId} onRetry={() => void links.refetch()} />
        : links.data.items.length === 0 ? <ScreenState kind="empty" className="!py-4" title={t('int.chat.none')} description={t('int.chat.noneD')} /> : (
          <ul className="card-b flex flex-col gap-2">
            {links.data.items.map((l) => (
              <li key={l.platform} className="flex items-center gap-3" data-testid="chat-link" data-platform={l.platform}>
                <div className="flex-1 min-w-0"><div className="font-semibold">{t(`int.chat.p.${l.platform}`)}</div><div className="text-[12px] muted">{t('int.chat.since', { when: fmt.dateTime(l.linkedAt) })}</div></div>
                <Button size="sm" variant="ghost" className="c-danger" icon={<Unlink />} onClick={() => setUnlinking(l)} data-testid="chat-unlink">{t('int.chat.unlink')}</Button>
              </li>
            ))}
          </ul>
        )}
      <ConfirmModal open={!!unlinking} danger busy={busy} title={t('int.chat.unlinkQ', { platform: unlinking ? t(`int.chat.p.${unlinking.platform}`) : '' })} body={t('int.chat.unlinkD')}
        confirmLabel={t('int.chat.unlink')} onConfirm={() => void unlink()} onClose={() => setUnlinking(null)} />
    </Card>
  );
}

/** Document header action: "Open course" when the document is linked to an LTI 1.3 course (M20-US-10); hidden otherwise. */
export function OpenCourseAction({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const course = useApiQuery<{ linked: boolean; launchUrl: string | null }>([...INT_KEY, 'lms-course', detail.document.id], `/int/lms/documents/${detail.document.id}/course`, { retry: false, staleTime: 300_000 });
  if (!course.data?.linked || !course.data.launchUrl) return null;
  return (
    <a className="btn btn-secondary btn-sm" href={launchHref(course.data.launchUrl)} target="_blank" rel="noopener noreferrer" data-testid="open-course">
      <GraduationCap className="ic" aria-hidden />{t('int.lms.open')}<span className="sr-only"> {t('int.newTab')}</span>
    </a>
  );
}
