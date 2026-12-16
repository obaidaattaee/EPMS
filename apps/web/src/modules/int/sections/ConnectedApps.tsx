import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Globe, Plug, Unplug } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, CardHeader, CardSkeleton, Drawer, Field, Input, ScreenState, Textarea, cn, toast } from '@epms/ui';
import { ConfirmModal } from '../../adm/components';
import { fieldErrorsOf } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { CONNECTOR_FIELDS, CONNECTOR_ORDER, DEFAULT_PORT, INT_KEY, filledSecrets } from '../lib';
import { CONNECTOR_ICON, ConfigFields, ConnectorChip, LockedNote, TestResultLine, useIntFmt } from '../components';
import type { ConnectorDto, ConnectorKind, ConnectorTestDto, ProxyDto, TestResult } from '../types';

const KEY = [...INT_KEY, 'connectors'];

export function useConnectors() {
  return useApiQuery<{ items: ConnectorDto[] }>(KEY, '/int/connectors');
}
/** Ready-made connectors in grid order; kinds the server doesn't offer are left out. */
export const orderedConnectors = (items: readonly ConnectorDto[]) => CONNECTOR_ORDER.map((k) => items.find((c) => c.kind === k)).filter((c): c is ConnectorDto => !!c);

/** Connected apps (M20 §7.1a): a card per connector, the drawer configures it. */
export function ConnectedApps() {
  const { t } = useTranslation();
  const list = useConnectors();
  const [open, setOpen] = useState<ConnectorKind | null>(null);
  if (list.isPending) return <div className="grid sm:grid-cols-2 2xl:grid-cols-3 gap-3">{Array.from({ length: 6 }, (_, i) => <CardSkeleton key={i} />)}</div>;
  if (list.error) return <Card><ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /></Card>;
  const items = orderedConnectors(list.data.items);
  const current = items.find((c) => c.kind === open) ?? null;
  return (
    <div className="flex flex-col gap-4">
      {items.length === 0 ? <Card><ScreenState kind="empty" title={t('int.apps.none')} /></Card> : (
        <div className="grid sm:grid-cols-2 2xl:grid-cols-3 gap-3" data-testid="int-apps">
          {items.map((c) => <AppCard key={c.kind} c={c} onOpen={() => setOpen(c.kind)} />)}
        </div>
      )}
      <NetworkCard />
      {current && <ConnectorDrawer key={current.kind} c={current} onClose={() => setOpen(null)} />}
    </div>
  );
}

function AppCard({ c, onOpen }: { c: ConnectorDto; onOpen: () => void }) {
  const { t } = useTranslation();
  const { icon: Icon, tone } = CONNECTOR_ICON[c.kind];
  const on = c.status !== 'not_connected';
  return (
    <div className="card p-4 flex flex-col gap-3" data-testid="int-app" data-kind={c.kind} data-status={c.status}>
      <div className="flex items-center gap-3">
        <span className={cn('tile', tone)} aria-hidden><Icon className="ic" /></span>
        <div className="flex-1 min-w-0"><h3 className="font-bold text-[14px]">{t(`int.app.${c.kind}`)}</h3><div className="text-[11.5px] muted">{t(`int.app.${c.kind}D`)}</div></div>
      </div>
      <div className="flex items-center justify-between gap-2 flex-wrap">
        {!c.availableInDeployment ? <LockedNote kind="deployment" /> : !c.inPlan ? <LockedNote kind="plan" /> : <ConnectorChip status={c.status} />}
        <Button size="sm" variant={on ? 'ghost' : 'secondary'} onClick={onOpen} aria-label={`${on ? t('int.configure') : t('int.connect')} · ${t(`int.app.${c.kind}`)}`} data-testid="int-app-open">
          {on ? t('int.configure') : t('int.connect')}
        </Button>
      </div>
    </div>
  );
}

const initialConfig = (c: ConnectorDto): Record<string, unknown> => {
  const port = DEFAULT_PORT[c.kind];
  const base: Record<string, unknown> = c.kind === 'siem_syslog' ? { tls: true } : c.kind === 'bi_feed' ? { target: 'sftp', hour: 2, datasets: ['documents', 'attestations', 'exceptions', 'coverage'] } : {};
  return { ...base, ...(port ? { port } : {}), ...c.config };
};

function ConnectorDrawer({ c, onClose }: { c: ConnectorDto; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const [config, setConfig] = useState(() => initialConfig(c));
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState<'save' | 'test' | 'disconnect' | null>(null);
  const [result, setResult] = useState<TestResult | null>(null);
  const [confirm, setConfirm] = useState(false);
  const name = t(`int.app.${c.kind}`);
  const disabled = !c.inPlan || !c.availableInDeployment;
  const fields = CONNECTOR_FIELDS[c.kind];
  const store = (dto: ConnectorDto) => qc.setQueryData<{ items: ConnectorDto[] }>(KEY, (old) => old && { items: old.items.map((x) => (x.kind === dto.kind ? dto : x)) });

  const save = async (quiet = false) => {
    setErrors({});
    try {
      const secretsIn = filledSecrets(secrets);
      const res = await api.put<ConnectorDto>(`/int/connectors/${c.kind}`, { config, ...(Object.keys(secretsIn).length ? { secrets: secretsIn } : {}) });
      store(res.data); setSecrets({});
      if (!quiet) toast.success(t('int.saved'));
      return true;
    } catch (e) {
      const fe = fieldErrorsOf(e);
      if (fe) setErrors(Object.fromEntries(Object.entries(fe).map(([k, v]) => [k.replace(/^(config|secrets)\./, ''), v])));
      if (!fe || !(e instanceof ApiError && e.status === 422)) onError(e); else toast.error(t('int.fixErrors'));
      return false;
    }
  };
  const run = async (kind: 'save' | 'test') => {
    setBusy(kind); setResult(null);
    try {
      if (!(await save(kind === 'test'))) return;
      if (kind === 'test') {
        const r = await api.post<ConnectorTestDto>(`/int/connectors/${c.kind}/test`);
        store(r.connector); setResult(r);
      }
    } catch (e) { onError(e); } finally { setBusy(null); }
  };
  const disconnect = async () => {
    setBusy('disconnect');
    try {
      await api.delete(`/int/connectors/${c.kind}`);
      toast.success(t('int.disconnected', { name }));
      setConfirm(false); onClose();
      await qc.invalidateQueries({ queryKey: KEY });
    } catch (e) { onError(e); } finally { setBusy(null); }
  };

  const { icon: Icon, tone } = CONNECTOR_ICON[c.kind];
  return (
    <Drawer open onOpenChange={(o) => !o && onClose()} title={name} closeLabel={t('hdr.close')}
      footer={<>
        {c.status !== 'not_connected' && <Button variant="ghost" className="c-danger me-auto" icon={<Unplug />} onClick={() => setConfirm(true)} data-testid="int-disconnect">{t('int.disconnect')}</Button>}
        <Button variant="secondary" icon={<Plug />} loading={busy === 'test'} disabled={disabled || !!busy} onClick={() => void run('test')} data-testid="int-test">{t('int.test')}</Button>
        <Button variant="primary" loading={busy === 'save'} disabled={disabled || !!busy} onClick={() => void run('save')} data-testid="int-save">{t('common.save')}</Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="int-drawer" data-kind={c.kind}>
        <div className="flex items-center gap-3">
          <span className={cn('tile', tone)} aria-hidden><Icon className="ic" /></span>
          <div className="flex-1 min-w-0 text-[12.5px] muted">{t(`int.app.${c.kind}D`)}</div>
          <ConnectorChip status={c.status} unavailable={!c.availableInDeployment} />
        </div>
        {!c.availableInDeployment && <Callout className="callout-warning">{t('int.unavailableD')}</Callout>}
        {c.availableInDeployment && !c.inPlan && <Callout className="callout-warning">{t('int.notInPlanD')}</Callout>}
        {c.kind === 'lms_lti' && <Callout className="callout-info">{t('int.ltiHint')}</Callout>}
        <ConfigFields fields={fields} values={config} onChange={(k, v) => setConfig((x) => ({ ...x, [k]: v }))} secrets={secrets} onSecret={(k, v) => setSecrets((x) => ({ ...x, [k]: v }))}
          secretsSet={c.secretsSet} errors={errors} disabled={disabled} testIdPrefix="int-f" />
        <TestResultLine result={result} />
        <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-[12.5px]">
          <dt className="muted">{t('int.lastOk')}</dt><dd data-testid="int-last-ok">{fmt.dateTime(c.lastOkAt)}</dd>
          <dt className="muted">{t('int.lastError')}</dt><dd className={cn(c.lastError && 'c-danger', 'break-words')} data-testid="int-last-error">{c.lastError ?? '—'}</dd>
        </dl>
      </div>
      <ConfirmModal open={confirm} danger title={t('int.disconnectQ', { name })} body={t('int.disconnectD')} confirmLabel={t('int.disconnect')} busy={busy === 'disconnect'}
        onConfirm={() => void disconnect()} onClose={() => setConfirm(false)} />
    </Drawer>
  );
}

/** Outbound network (COM-03): proxy and allow-list for every connector call; read-only in air-gapped deployments. */
function NetworkCard() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const proxy = useApiQuery<ProxyDto>([...INT_KEY, 'proxy'], '/int/proxy', { retry: false });
  const [form, setForm] = useState<{ proxyUrl: string; allowList: string; noProxy: string } | null>(null);
  const [busy, setBusy] = useState(false);
  if (proxy.isPending || proxy.error) return null; // optional card: hidden when the endpoint isn't there
  const p = proxy.data;
  const f = form ?? { proxyUrl: p.proxyUrl ?? '', allowList: p.allowList.join('\n'), noProxy: p.noProxy.join('\n') };
  const lines = (s: string) => s.split(/[\n,]/).map((x) => x.trim()).filter(Boolean);
  const save = async () => {
    setBusy(true);
    try {
      const res = await api.put<ProxyDto>('/int/proxy', { proxyUrl: f.proxyUrl.trim() || null, allowList: lines(f.allowList), noProxy: lines(f.noProxy) });
      qc.setQueryData([...INT_KEY, 'proxy'], res.data); setForm(null); toast.success(t('int.saved'));
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-testid="int-network">
      <CardHeader icon={<Globe />} tone="t-slate" title={t('int.net.title')} subtitle={p.airGapped ? t('int.net.airGapped') : t('int.net.sub')}
        actions={form && <Button size="sm" variant="primary" loading={busy} onClick={() => void save()} data-testid="int-net-save">{t('common.save')}</Button>} />
      <div className="card-b grid md:grid-cols-3 gap-4">
        <Field label={t('int.net.proxy')}>{(id) => <Input id={id} dir="ltr" placeholder="http://proxy.local:3128" value={f.proxyUrl} onChange={(e) => setForm({ ...f, proxyUrl: e.target.value })} />}</Field>
        <Field label={t('int.net.allow')} help={t('int.net.linesHelp')}>{(id, d) => <Textarea id={id} aria-describedby={d} dir="ltr" rows={3} className="mono text-[12px]" value={f.allowList} onChange={(e) => setForm({ ...f, allowList: e.target.value })} />}</Field>
        <Field label={t('int.net.noProxy')} help={t('int.net.linesHelp')}>{(id, d) => <Textarea id={id} aria-describedby={d} dir="ltr" rows={3} className="mono text-[12px]" value={f.noProxy} onChange={(e) => setForm({ ...f, noProxy: e.target.value })} />}</Field>
      </div>
    </Card>
  );
}
