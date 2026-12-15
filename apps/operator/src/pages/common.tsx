import type { ReactNode } from 'react';
import { useTranslation } from '@epms/i18n';
import { Card, Chip, ScreenState, toast } from '@epms/ui';
import { OpApiError } from '../lib/api';
import { STATUS_TONE } from '../lib/format';
import type { QueryResult } from '../lib/query';

export function PageWrap({ title, subtitle, actions, children, testId }: { title?: string; subtitle?: string; actions?: ReactNode; children: ReactNode; testId?: string }) {
  return (
    <div className="page" data-testid={testId}>
      {(title || actions) && (
        <div className="page-h">
          <div>{title && <h2 className="page-title">{title}</h2>}{subtitle && <p className="page-sub">{subtitle}</p>}</div>
          {actions && <div className="flex gap-2 flex-wrap">{actions}</div>}
        </div>
      )}
      {children}
    </div>
  );
}

/** Loading / error / success for one query (SDC-11). */
export function Loaded<T>({ q, children, card = true }: { q: QueryResult<T>; children: (data: T) => ReactNode; card?: boolean }) {
  if (q.loading) return card ? <Card><ScreenState kind="loading" /></Card> : <ScreenState kind="loading" />;
  if (q.data === undefined) {
    const notFound = q.error?.status === 404;
    const st = <ScreenState kind={notFound ? 'notFound' : 'error'} traceId={q.error?.traceId} onRetry={notFound ? undefined : q.refetch} homeHref="/tenants" />;
    return card ? <Card>{st}</Card> : st;
  }
  return <>{children(q.data)}</>;
}

export function StatusChip({ status }: { status: keyof typeof STATUS_TONE }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONE[status]} data-status={status}>{t(`op.st.${status}`)}</Chip>;
}

/** Toast for a failed mutation: the server's localized title when it sent one, else the generic error. */
export function useErrorToast() {
  const { t, i18n } = useTranslation();
  return (e: unknown) => {
    if (e instanceof OpApiError) {
      const key = `op.err.${e.code}`;
      toast.error(i18n.exists(key) ? t(key) : e.message && !e.message.startsWith('HTTP') ? e.message : t('state.error.t'));
    } else toast.error(t('state.error.t'));
  };
}
