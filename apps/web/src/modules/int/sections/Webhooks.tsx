import { useCallback, useMemo, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { PenLine, Plus, RotateCcw, Send, Trash2, Webhook } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiList, useApiQuery } from '@epms/api-client';
import {
  Button, Card, CardHeader, Chart, Checkbox, Chip, Drawer, Field, IconButton, Input, Modal, ScreenState, Select, Skeleton, Switch, TableSkeleton, toast, type ChartTheme,
} from '@epms/ui';
import { ConfirmModal } from '../../adm/components';
import { fieldErrorsOf } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { DELIVERY_TONE, INT_KEY, eventSelected, eventTree, formatRate, groupState, queryString, successTone, toggleEvent, toggleGroup } from '../lib';
import { SecretOnce, useIntErrText, useIntFmt } from '../components';
import type { DeliveryDto, DeliveryStatus, WebhookDto, WebhookListDto, WebhookSecretDto, WebhookStatsDto } from '../types';

export const HOOKS_KEY = [...INT_KEY, 'webhooks'];
export const useWebhooks = () => useApiQuery<WebhookListDto>(HOOKS_KEY, '/int/webhooks');

const SINCE_HOURS = [1, 24, 168, 336] as const;

/** Webhooks (M20 §7.1c): signed event delivery, 14-day chart, replay. */
export function Webhooks() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const list = useWebhooks();
  const [editing, setEditing] = useState<WebhookDto | 'new' | null>(null);
  const [deleting, setDeleting] = useState<WebhookDto | null>(null);
  const [replaying, setReplaying] = useState<WebhookDto | null>(null);
  const [since, setSince] = useState<number>(24);
  const [viewing, setViewing] = useState<WebhookDto | null>(null);
  const [busy, setBusy] = useState(false);

  const remove = async () => {
    if (!deleting) return;
    setBusy(true);
    try { await api.delete(`/int/webhooks/${deleting.id}`); toast.success(t('int.hooks.deleted')); setDeleting(null); await qc.invalidateQueries({ queryKey: HOOKS_KEY }); }
    catch (e) { onError(e); } finally { setBusy(false); }
  };
  const replay = async () => {
    if (!replaying) return;
    setBusy(true);
    try {
      const from = new Date(Date.now() - since * 3_600_000).toISOString();
      const r = await api.post<{ requeued: number }>(`/int/webhooks/${replaying.id}/replay${queryString({ status: 'failed', since: from })}`);
      toast.success(t('int.hooks.requeued', { count: r.requeued, n: fmt.num(r.requeued) }));
      setReplaying(null);
      await qc.invalidateQueries({ queryKey: INT_KEY });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Card data-testid="int-hooks">
      <CardHeader icon={<Webhook />} tone="t-violet" title={t('int.s.hooks')} subtitle={t('int.hooks.sub')}
        actions={<Button variant="primary" size="sm" icon={<Plus />} onClick={() => setEditing('new')} data-testid="int-hook-new">{t('int.hooks.add')}</Button>} />
      <DeliveryChart />
      {list.isPending ? <TableSkeleton rows={2} cols={4} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data.items.length === 0 ? (
        <ScreenState kind="empty" title={t('int.hooks.none')} description={t('int.hooks.noneD')} />
      ) : (
        <div className="tbl-wrap">
          <table className="tbl" data-testid="int-hook-table">
            <caption className="sr-only">{t('int.s.hooks')}</caption>
            <thead><tr><th scope="col">{t('int.hooks.url')}</th><th scope="col">{t('int.hooks.events')}</th><th scope="col">{t('int.hooks.success')}</th><th scope="col"><span className="sr-only">{t('int.actions')}</span></th></tr></thead>
            <tbody>
              {list.data.items.map((h) => {
                const rate = formatRate(h.successRate, fmt.loc);
                return (
                  <tr key={h.id} className="cursor-pointer" onClick={() => setViewing(h)} data-testid="int-hook-row" data-id={h.id}>
                    <td>
                      <button type="button" className="mono text-[12px] text-start break-all hover:underline" dir="ltr" onClick={(e) => { e.stopPropagation(); setViewing(h); }}
                        aria-label={t('int.hooks.deliveriesOf', { url: h.url })} data-testid="int-hook-open">{h.url}</button>
                      {!h.active && <Chip tone="slate" className="ms-2">{t('int.hooks.paused')}</Chip>}
                    </td>
                    <td><div className="flex gap-1 flex-wrap">{h.events.map((e) => <span key={e} className="tag" dir="ltr">{e}</span>)}</div></td>
                    <td><Chip tone={successTone(h.successRate)} data-testid="int-hook-rate"><span dir="ltr">{rate ?? t('int.hooks.noDeliveries')}</span></Chip></td>
                    <td onClick={(e) => e.stopPropagation()}>
                      <div className="actions">
                        <IconButton label={t('int.hooks.replayX', { url: h.url })} disabled={h.failed14d === 0} onClick={() => setReplaying(h)} data-testid="int-hook-replay"><RotateCcw /></IconButton>
                        <IconButton label={t('int.hooks.editX', { url: h.url })} onClick={() => setEditing(h)} data-testid="int-hook-edit"><PenLine /></IconButton>
                        <IconButton label={t('int.hooks.deleteX', { url: h.url })} tone="danger" onClick={() => setDeleting(h)} data-testid="int-hook-delete"><Trash2 /></IconButton>
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      {editing && list.data && <WebhookModal hook={editing === 'new' ? null : editing} catalogue={list.data.catalogue} onClose={() => setEditing(null)} />}
      {viewing && <DeliveriesDrawer hook={viewing} onClose={() => setViewing(null)} />}
      <ConfirmModal open={!!deleting} danger busy={busy} title={t('int.hooks.deleteQ')} body={deleting?.url} confirmLabel={t('int.delete')} onConfirm={() => void remove()} onClose={() => setDeleting(null)} />
      <ConfirmModal open={!!replaying} busy={busy} title={t('int.hooks.replay')} body={t('int.hooks.replayD')} confirmLabel={t('int.hooks.replay')} onConfirm={() => void replay()} onClose={() => setReplaying(null)}>
        <div className="mt-3"><Field label={t('int.hooks.since')}>{(id) => <Select id={id} value={String(since)} onChange={(e) => setSince(Number(e.target.value))} data-testid="int-hook-since"
          options={SINCE_HOURS.map((h) => ({ value: String(h), label: t(`int.hooks.since.${h}`) }))} />}</Field></div>
      </ConfirmModal>
    </Card>
  );
}

function DeliveryChart() {
  const { t } = useTranslation();
  const fmt = useIntFmt();
  const stats = useApiQuery<WebhookStatsDto>([...INT_KEY, 'webhook-stats'], '/int/webhooks/stats?days=14');
  const days = stats.data?.days;
  const option = useCallback((th: ChartTheme) => ({
    grid: { left: 8, right: 8, top: 28, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' } },
    legend: { top: 0, [th.rtl ? 'left' : 'right']: 0 },
    xAxis: { type: 'category', inverse: th.rtl, data: (days ?? []).map((d) => fmt.day(d.date)), axisLabel: { color: th.muted }, axisTick: { show: false } },
    yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [
      { name: t('int.hooks.delivered'), type: 'bar', stack: 'd', barMaxWidth: 18, data: (days ?? []).map((d) => d.delivered), itemStyle: { color: '#00A35C' } },
      { name: t('int.hooks.failed'), type: 'bar', stack: 'd', barMaxWidth: 18, data: (days ?? []).map((d) => d.failed), itemStyle: { color: '#DB3030', borderRadius: [3, 3, 0, 0] } },
    ],
  }), [days, fmt, t]);
  if (stats.isPending) return <div className="card-b"><Skeleton className="h-[160px]" /></div>;
  if (stats.error || !days?.length) return null;
  const delivered = days.reduce((a, d) => a + d.delivered, 0), failed = days.reduce((a, d) => a + d.failed, 0);
  return <div className="card-b" data-testid="int-hook-chart"><Chart option={option} height={160} label={t('int.hooks.chartLabel', { delivered: fmt.num(delivered), failed: fmt.num(failed) })} /></div>;
}

function WebhookModal({ hook, catalogue, onClose }: { hook: WebhookDto | null; catalogue: readonly string[]; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const errText = useIntErrText();
  const tree = useMemo(() => eventTree(catalogue), [catalogue]);
  const [url, setUrl] = useState(hook?.url ?? 'https://');
  const [events, setEvents] = useState<string[]>(hook?.events ?? []);
  const [active, setActive] = useState(hook?.active ?? true);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [secret, setSecret] = useState<string | null>(null);

  const save = async () => {
    setBusy(true); setErrors({});
    try {
      if (hook) {
        await api.patch<WebhookDto>(`/int/webhooks/${hook.id}`, { url: url.trim(), events, active });
        toast.success(t('int.saved')); onClose();
      } else {
        const r = await api.post<WebhookSecretDto>('/int/webhooks', { url: url.trim(), events });
        setSecret(r.secret); toast.success(t('int.hooks.created'));
      }
      await qc.invalidateQueries({ queryKey: HOOKS_KEY });
    } catch (e) { const fe = fieldErrorsOf(e); if (fe) setErrors(fe); else onError(e); } finally { setBusy(false); }
  };
  const rotate = async () => {
    if (!hook) return;
    setBusy(true);
    try { setSecret((await api.post<WebhookSecretDto>(`/int/webhooks/${hook.id}/rotate-secret`)).secret); toast.success(t('int.hooks.rotated')); }
    catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" closeLabel={t('hdr.close')} title={secret ? t('int.hooks.secretT') : hook ? t('int.hooks.edit') : t('int.hooks.add')}
      footer={secret ? <Button variant="primary" onClick={onClose} data-testid="int-secret-done">{t('int.done')}</Button> : <>
        {hook && <Button variant="ghost" className="me-auto" loading={busy} onClick={() => void rotate()} data-testid="int-hook-rotate">{t('int.hooks.rotate')}</Button>}
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} disabled={!/^https?:\/\/\S+\.\S+/.test(url.trim()) || events.length === 0} onClick={() => void save()} data-testid="int-hook-save">{hook ? t('common.save') : t('int.hooks.add')}</Button>
      </>}>
      {secret ? <SecretOnce secret={secret} label={t('int.hooks.signingSecret')} /> : (
        <div className="flex flex-col gap-4">
          <Field label={t('int.hooks.url')} required error={errText(errors.url)} help={t('int.hooks.urlHelp')}>
            {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" type="url" value={url} invalid={!!errors.url} onChange={(e) => setUrl(e.target.value)} data-testid="int-hook-url" />}
          </Field>
          {hook && <Switch label={t('int.hooks.active')} checked={active} onChange={(e) => setActive(e.target.checked)} />}
          <fieldset>
            <legend className="label">{t('int.hooks.events')}<span className="req" aria-hidden>*</span></legend>
            <p className="help mb-2">{t('int.hooks.eventsHelp')}</p>
            {errors.events && <p className="err" role="alert">{errText(errors.events)}</p>}
            <div className="grid sm:grid-cols-2 gap-2" data-testid="int-hook-events">
              {tree.map((g) => {
                const st = groupState(events, g);
                return (
                  <div key={g.prefix} className="rounded-xl border border-[var(--border)] p-3">
                    <Checkbox label={<span className="font-semibold" dir="ltr">{`${g.prefix}.*`}</span>} checked={st === 'all'}
                      onChange={() => setEvents((ev) => toggleGroup(ev, g.prefix))} data-testid={`int-ev-${g.prefix}.*`} />
                    <div className="flex flex-col gap-1 mt-1.5 ps-6">
                      {g.events.map((e) => <Checkbox key={e} label={<span className="text-[12.5px]" dir="ltr">{e}</span>} checked={eventSelected(events, e)}
                        onChange={() => setEvents((ev) => toggleEvent(ev, e, g))} data-testid={`int-ev-${e}`} />)}
                    </div>
                  </div>
                );
              })}
            </div>
          </fieldset>
        </div>
      )}
    </Modal>
  );
}

const STATUSES: readonly DeliveryStatus[] = ['delivered', 'failed', 'dead', 'pending'];

function DeliveriesDrawer({ hook, onClose }: { hook: WebhookDto; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const [status, setStatus] = useState('');
  const key = [...INT_KEY, 'deliveries', hook.id, status];
  const list = useApiList<DeliveryDto>(key, `/int/webhooks/${hook.id}/deliveries${queryString({ status })}`, 50);
  const [busy, setBusy] = useState<string | null>(null);
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];

  const replayOne = async (d: DeliveryDto) => {
    setBusy(d.id);
    try { await api.post(`/int/webhooks/deliveries/${d.id}/replay`); toast.success(t('int.hooks.replayedOne')); await qc.invalidateQueries({ queryKey: [...INT_KEY, 'deliveries', hook.id] }); }
    catch (e) { onError(e); } finally { setBusy(null); }
  };
  const test = async () => {
    setBusy('test');
    try { await api.post(`/int/webhooks/${hook.id}/test`); toast.success(t('int.hooks.testSent')); await qc.invalidateQueries({ queryKey: [...INT_KEY, 'deliveries', hook.id] }); }
    catch (e) { onError(e); } finally { setBusy(null); }
  };

  return (
    <Drawer open onOpenChange={(o) => !o && onClose()} title={t('int.hooks.deliveries')} closeLabel={t('hdr.close')}>
      <div className="flex flex-col gap-3" data-testid="int-deliveries">
        <div className="mono text-[12px] break-all muted" dir="ltr">{hook.url}</div>
        <div className="flex items-end gap-2">
          <div className="flex-1"><Field label={t('int.status')}>{(id) => <Select id={id} value={status} onChange={(e) => setStatus(e.target.value)} data-testid="int-dl-status"
            options={[{ value: '', label: t('int.all') }, ...STATUSES.map((s) => ({ value: s, label: t(`int.dl.${s}`) }))]} />}</Field></div>
          <Button variant="secondary" icon={<Send />} loading={busy === 'test'} onClick={() => void test()} data-testid="int-hook-test">{t('int.hooks.test')}</Button>
        </div>
        {list.isPending ? <TableSkeleton rows={4} cols={3} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
          <ScreenState kind="empty" title={t('int.hooks.noDeliveries')} />
        ) : (
          <ul className="flex flex-col divide-y divide-[var(--border)]">
            {rows.map((d) => (
              <li key={d.id} className="py-2.5 flex items-start gap-2" data-testid="int-dl-row" data-status={d.status}>
                <div className="flex-1 min-w-0">
                  <div className="flex items-center gap-2 flex-wrap">
                    <span className="mono text-[12px] font-semibold" dir="ltr">{d.eventType}</span>
                    <Chip tone={DELIVERY_TONE[d.status]}>{t(`int.dl.${d.status}`)}</Chip>
                  </div>
                  <div className="text-[12px] muted mt-0.5 flex flex-wrap gap-x-3">
                    <span className="num">{fmt.dateTime(d.createdAt)}</span>
                    <span>{t('int.dl.attempt', { n: d.attempt })}</span>
                    <span>{t('int.dl.http')} <span className="num" dir="ltr">{d.httpStatus ?? '—'}</span></span>
                    <span className="num">{d.latencyMs != null ? t('int.dl.ms', { n: fmt.num(d.latencyMs) }) : '—'}</span>
                  </div>
                  {d.lastError && <div className="text-[12px] c-danger mt-0.5 break-words">{d.lastError}</div>}
                </div>
                {(d.status === 'failed' || d.status === 'dead') && (
                  <IconButton label={t('int.hooks.replayOne')} disabled={busy === d.id} onClick={() => void replayOne(d)} data-testid="int-dl-replay"><RotateCcw /></IconButton>
                )}
              </li>
            ))}
          </ul>
        )}
        {list.hasNextPage && <Button variant="ghost" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('int.more')}</Button>}
      </div>
    </Drawer>
  );
}
