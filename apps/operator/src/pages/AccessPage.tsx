import { useState } from 'react';
import { ExternalLink, Plus, ShieldCheck } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Button, Callout, Card, Field, Modal, ScreenState, Select, Textarea, toast } from '@epms/ui';
import { api } from '../lib/api';
import { useFormat, tenantName } from '../lib/format';
import { invalidate, useMutation, useQuery } from '../lib/query';
import { P, useOperator } from '../lib/session';
import type { AccessRequest, Paged, TenantRow } from '../lib/types';
import { Loaded, PageWrap, StatusChip, useErrorToast } from './common';

export const MIN_REASON = 10;

/** "New access request" (§7.1 e): tenant, reason (≥ 10 characters), window 2/4/8 h. Pre-filled from the tenant page. */
export function AccessRequestModal({ open, onOpenChange, tenantId }: { open: boolean; onOpenChange: (o: boolean) => void; tenantId?: string }) {
  const { t } = useTranslation();
  const f = useFormat();
  const tenants = useQuery<Paged<TenantRow>>(open && !tenantId ? '/tenants?limit=200' : null);
  const [tenant, setTenant] = useState(tenantId ?? '');
  const [reason, setReason] = useState('');
  const [windowHours, setWindow] = useState('2');
  const [touched, setTouched] = useState(false);
  const onError = useErrorToast();
  const { run, busy } = useMutation((body: unknown) => api.post<AccessRequest>('/access-requests', body));
  const target = tenantId ?? tenant;
  const reasonError = touched && reason.trim().length < MIN_REASON ? t('op.access.reasonMin', { n: MIN_REASON }) : undefined;
  const tenantError = touched && !target ? t('op.access.tenantRequired') : undefined;
  const ticket = /#\s?(\d{2,})/.exec(reason)?.[1];
  const submit = async () => {
    setTouched(true);
    if (!target || reason.trim().length < MIN_REASON) return;
    try {
      await run({ tenantId: target, reason: reason.trim(), ticketRef: ticket ? `#${ticket}` : null, windowHours: Number(windowHours) });
      toast.success(t('op.access.sent'));
      invalidate('/access-requests');
      setReason(''); setTouched(false);
      onOpenChange(false);
    } catch (e) { onError(e); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} title={t('op.access.new')} description={t('op.access.newD')} closeLabel={t('op.close')}
      footer={<><Button variant="ghost" onClick={() => onOpenChange(false)}>{t('op.cancel')}</Button><Button onClick={() => void submit()} disabled={busy} data-testid="op-access-send">{t('op.access.send')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="op-access-modal">
        {!tenantId && (
          <Field label={t('op.col.tenant')} required error={tenantError}>
            {(id, d) => <Select id={id} aria-describedby={d} value={tenant} onChange={(e) => setTenant(e.target.value)} invalid={!!tenantError} data-testid="op-access-tenant"
              options={[{ value: '', label: t('op.select') }, ...(tenants.data?.items ?? []).filter((x) => x.status !== 'purged').map((x) => ({ value: x.id, label: tenantName(x, f.ar) }))]} />}
          </Field>
        )}
        <Field label={t('op.access.reason')} required error={reasonError}>
          {(id, d) => <Textarea id={id} aria-describedby={d} value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('op.access.reasonPh')} invalid={!!reasonError} data-testid="op-access-reason" />}
        </Field>
        <Field label={t('op.access.window')}>
          {(id) => <Select id={id} value={windowHours} onChange={(e) => setWindow(e.target.value)} data-testid="op-access-window" options={[2, 4, 8].map((h) => ({ value: String(h), label: t('op.hours', { n: h }) }))} />}
        </Field>
      </div>
    </Modal>
  );
}

/** Operator access (§7.1 e): TEN-09 requests and, for an approved active one, a read-only session into the tenant. */
export function AccessPage() {
  const { t } = useTranslation();
  const f = useFormat();
  const { can } = useOperator();
  const q = useQuery<AccessRequest[]>('/access-requests', { refetchMs: 30_000 });
  const [open, setOpen] = useState(false);
  const onError = useErrorToast();
  const openSession = async (r: AccessRequest) => {
    try {
      const { url } = await api.post<{ url: string }>(`/access-requests/${r.id}/session`);
      window.open(url, '_blank', 'noopener');
    } catch (e) { onError(e); invalidate('/access-requests'); }
  };
  return (
    <PageWrap title={t('op.nav.access')} subtitle={t('op.access.sub')} testId="op-access"
      actions={can(P.accessRequest) && <Button icon={<Plus />} onClick={() => setOpen(true)} data-testid="op-access-new">{t('op.access.new')}</Button>}>
      <Card>
        <Loaded q={q} card={false}>
          {(rows) => rows.length === 0 ? <ScreenState kind="empty" title={t('op.access.empty')} /> : (
            <div className="tbl-wrap">
              <table className="tbl">
                <caption className="sr-only">{t('op.nav.access')}</caption>
                <thead><tr>
                  <th scope="col">{t('op.col.tenant')}</th><th scope="col">{t('op.access.reason')}</th><th scope="col" className="hidden md:table-cell">{t('op.access.window')}</th>
                  <th scope="col" className="hidden md:table-cell">{t('op.access.by')}</th><th scope="col">{t('op.col.status')}</th><th scope="col"><span className="sr-only">{t('op.actions')}</span></th>
                </tr></thead>
                <tbody>
                  {rows.map((r) => (
                    <tr key={r.id} data-testid="op-access-row" data-status={r.status}>
                      <td className="strong">{tenantName({ nameEn: r.tenantNameEn, nameAr: r.tenantNameAr }, f.ar)}</td>
                      <td className="max-w-[320px] truncate" title={r.reason}>{r.reason}</td>
                      <td className="hidden md:table-cell">{t('op.hours', { n: r.windowHours })}</td>
                      <td className="hidden md:table-cell">{r.requestedBy}<div className="text-[11.5px] muted">{f.dateTime(r.requestedAt)}</div></td>
                      <td>
                        <StatusChip status={r.status} />
                        {r.active && r.remainingMinutes !== null && <div className="text-[11.5px] muted mt-1" data-testid="op-access-remaining">{t('op.access.remaining', { h: Math.floor(r.remainingMinutes / 60), m: r.remainingMinutes % 60 })}</div>}
                      </td>
                      <td className="text-end">
                        {r.active && <Button size="sm" variant="secondary" icon={<ExternalLink />} onClick={() => void openSession(r)} data-testid="op-access-open">{t('op.access.open')}</Button>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </Loaded>
      </Card>
      <Callout className="mt-4 text-[12.5px]" icon={<ShieldCheck className="c-info" />}>{t('op.access.note')}</Callout>
      <AccessRequestModal open={open} onOpenChange={setOpen} />
    </PageWrap>
  );
}
