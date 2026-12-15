import { useState } from 'react';
import { Eye, Headset } from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, ScreenState, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import { TEN_KEY } from './lib';
import type { AccessStatus, OperatorAccessRow } from './types';

const TONE: Record<AccessStatus, 'amber' | 'green' | 'red' | 'grey' | 'slate'> = { pending: 'amber', approved: 'green', denied: 'red', expired: 'grey', revoked: 'slate' };

/** Security › Operator access (M19 §7.2 i, TEN-09): approve, deny or revoke time-boxed vendor access. Needs operator_access.approve (the API re-checks). */
export function OperatorAccessSection() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const key = [...TEN_KEY, 'operator-access'];
  const q = useApiQuery<OperatorAccessRow[]>(key, '/tenant/operator-access', { refetchInterval: 60_000 });
  const [busy, setBusy] = useState<string | null>(null);
  const locale = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en';
  const when = (iso: string) => new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(iso));
  const act = async (r: OperatorAccessRow, action: 'approve' | 'deny' | 'revoke') => {
    setBusy(r.id);
    try {
      await api.post(`/tenant/operator-access/${r.id}/${action}`);
      toast.success(t(`ten.op.done.${action}`));
      await qc.invalidateQueries({ queryKey: key });
    } catch (e) { onError(e); } finally { setBusy(null); }
  };
  return (
    <Card data-testid="ten-op-section">
      <CardHeader icon={<Headset />} tone="t-gold" title={t('sec.op.title')} subtitle={t('ten.op.sub')} />
      {q.isPending ? <ScreenState kind="loading" /> : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
        : (q.data ?? []).length === 0 ? <ScreenState kind="empty" title={t('sec.op.empty')} /> : (
          <ul>
            {q.data!.map((r) => (
              <li key={r.id} className="flex flex-wrap items-center gap-4 px-5 py-4 border-b border-[var(--border)]" data-testid="ten-op-row" data-status={r.status} data-active={r.active}>
                <span className="avatar" style={{ background: '#00A35C' }} aria-hidden>OP</span>
                <div className="flex-1 min-w-[200px]">
                  <div className="font-semibold text-[13.5px]">{r.reason}</div>
                  <div className="text-[12px] muted">
                    {r.operatorName} · {when(r.requestedAt)} · {t('ten.op.window', { n: r.windowHours })}
                    {r.active && r.endsAt && <> · <span data-testid="ten-op-until">{t('ten.op.until', { time: when(r.endsAt) })}</span></>}
                  </div>
                </div>
                <Chip tone={r.active ? 'green' : TONE[r.status]}>{t(r.active ? 'ten.op.st.active' : `ten.op.st.${r.status}`)}</Chip>
                {r.status === 'pending' && (
                  <div className="flex gap-2">
                    <Button size="sm" variant="success" disabled={busy === r.id} onClick={() => void act(r, 'approve')} data-testid="ten-op-approve">{t('ten.op.approve')}</Button>
                    <Button size="sm" variant="ghost" className="c-danger" disabled={busy === r.id} onClick={() => void act(r, 'deny')} data-testid="ten-op-deny">{t('ten.op.deny')}</Button>
                  </div>
                )}
                {r.active && <Button size="sm" variant="danger" disabled={busy === r.id} onClick={() => void act(r, 'revoke')} data-testid="ten-op-revoke">{t('ten.op.revoke')}</Button>}
              </li>
            ))}
          </ul>
        )}
      <div className="p-4 text-[12px] muted flex gap-2"><Eye className="ic" aria-hidden /><span>{t('sec.op.note')}</span></div>
    </Card>
  );
}
