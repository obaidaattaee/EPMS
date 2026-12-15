import { useCallback, useState } from 'react';
import { Database, Files, KeyRound, Pause, Play, Power, Sparkles, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import {
  Button, Callout, Card, CardHeader, Chart, Field, Input, KpiTile, Modal, Select, Switch, Tag, Textarea, Tracker, toast, type ChartTheme, type TrackerState,
} from '@epms/ui';
import { api } from '../lib/api';
import { planName, tenantName, useFormat } from '../lib/format';
import { setSearchParam, useLocation } from '../lib/router';
import { invalidate, useMutation, useQuery } from '../lib/query';
import { P, useOperator } from '../lib/session';
import { DETAIL_FLAGS, type Plan, type TenantDetail, type Termination } from '../lib/types';
import { AccessRequestModal } from './AccessPage';
import { Loaded, StatusChip, useErrorToast } from './common';

/** Exact match, case included (M19-US-04): the API answers 422 confirm_name_mismatch otherwise. */
export const confirmNameMatches = (typed: string, name: string) => typed === name && name.length > 0;

const MIN_REASON = 3;

/** Tenant detail (§7.1 b): KPIs, 30-day DAU, feature flags with overrides, lifecycle actions and the termination tracker. */
export function TenantPage({ tenantId }: { tenantId: string }) {
  const path = `/tenants/${tenantId}`;
  const q = useQuery<TenantDetail>(path, { refetchMs: 15_000 });
  return <div className="page" data-testid="op-tenant"><Loaded q={q}>{(d) => <Detail d={d} path={path} />}</Loaded></div>;
}

function Detail({ d, path }: { d: TenantDetail; path: string }) {
  const { t } = useTranslation();
  const f = useFormat();
  const { can } = useOperator();
  const { search } = useLocation();
  const manage = can(P.tenantsManage);
  const tn = d.tenant;
  const name = tenantName(tn, f.ar);
  const [access, setAccess] = useState(false);
  const [lifecycle, setLifecycle] = useState<'suspend' | 'reactivate' | null>(null);
  const [flag, setFlag] = useState<{ key: string; enabled: boolean } | null>(null);
  const termOpen = search.get('modal') === 'term';
  const suspended = tn.status === 'suspended';
  const ended = tn.status === 'terminating' || tn.status === 'purged';

  const dauOption = useCallback((th: ChartTheme) => ({
    grid: { left: 8, right: 8, top: 16, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, boundaryGap: false, data: d.dau.map((x) => f.date(x.day)), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
    series: [{ type: 'line', smooth: true, showSymbol: false, data: d.dau.map((x) => x.users), lineStyle: { width: 2.5, color: '#00684A' }, itemStyle: { color: '#00684A' },
      areaStyle: { color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: 'rgba(0,104,74,.25)' }, { offset: 1, color: 'rgba(0,104,74,0)' }] } } }],
  }), [d.dau, f]);

  const features = DETAIL_FLAGS.map((k) => d.features.find((x) => x.key === k) ?? { key: k, enabled: false, planEnabled: false, overridden: false, reason: null });

  return (
    <>
      <Card className="p-5 flex flex-col md:flex-row gap-4 md:items-center">
        <span className="tile lg t-navy font-bold text-[18px]" aria-hidden>{name.slice(0, 1)}</span>
        <div className="flex-1 min-w-0">
          <div className="flex items-center gap-2 flex-wrap"><h2 className="text-[22px] font-bold" data-testid="op-tenant-name">{name}</h2><StatusChip status={tn.status} /></div>
          <div className="text-[13px] muted flex flex-wrap gap-x-4">
            <span className="ltr">{tn.host}</span><span>{t(`op.region.${tn.region}`, { defaultValue: tn.region.toUpperCase() })}</span>
            <span>{t(`op.ed.${tn.edition}`)}</span><span>{planName({ nameEn: tn.planNameEn, nameAr: tn.planNameAr }, f.ar)}</span>
            <span>{t('op.tenant.since', { date: f.date(tn.createdAt) })}</span>
          </div>
        </div>
        {!ended && (
          <div className="flex gap-2 flex-wrap">
            {can(P.accessRequest) && <Button variant="secondary" size="sm" icon={<KeyRound />} onClick={() => setAccess(true)} data-testid="op-request-access">{t('op.tenant.reqAccess')}</Button>}
            {manage && (suspended
              ? <Button variant="success" size="sm" icon={<Play />} onClick={() => setLifecycle('reactivate')} data-testid="op-reactivate">{t('op.tenant.reactivate')}</Button>
              : <Button variant="secondary" size="sm" icon={<Pause />} onClick={() => setLifecycle('suspend')} data-testid="op-suspend">{t('op.tenant.suspend')}</Button>)}
            {manage && <Button variant="danger" size="sm" icon={<Power />} onClick={() => setSearchParam('modal', 'term')} data-testid="op-terminate">{t('op.tenant.terminate')}</Button>}
          </div>
        )}
        {ended && <Button variant="secondary" size="sm" icon={<Power />} onClick={() => setSearchParam('modal', 'term')} data-testid="op-termination-status">{t('op.term.view')}</Button>}
      </Card>

      <div className="grid grid-cols-2 xl:grid-cols-4 gap-4 mt-4" data-testid="op-kpis">
        <KpiTile label={t('op.kpi.users')} value={f.num(d.kpis.activeUsers)} icon={<Users />} spark={d.kpis.activeUsersTrend} />
        <KpiTile label={t('op.kpi.docs')} value={f.num(d.kpis.documents)} icon={<Files />} tone="amber" />
        <KpiTile label={t('op.kpi.storage')} value={t('op.gb', { n: f.gb(d.kpis.storageBytes) })} icon={<Database />} tone="green" />
        <KpiTile label={t('op.kpi.ai')} value={f.compact(d.kpis.aiTokensMonth)} icon={<Sparkles />} tone="violet" />
      </div>

      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4 mt-4">
        <Card className="xl:col-span-2">
          <CardHeader title={t('op.tenant.dau')} />
          <div className="p-4"><Chart option={dauOption} height={260} label={t('op.tenant.dau')} /></div>
        </Card>
        <div className="flex flex-col gap-4">
          <Card>
            <CardHeader title={t('op.tenant.flags')} />
            <div className="card-b flex flex-col gap-3" data-testid="op-flags">
              {features.map((x) => (
                <div key={x.key} className="flex items-center gap-2" data-flag={x.key}>
                  <Switch label={t(`op.feat.${x.key}`)} checked={x.enabled} disabled={!manage || ended} className="flex-1"
                    onChange={(e) => setFlag({ key: x.key, enabled: e.target.checked })} data-testid={`op-flag-${x.key}`} />
                  {x.overridden && <Tag title={x.reason ?? undefined} data-testid="op-override">{t('op.tenant.override')}</Tag>}
                </div>
              ))}
            </div>
          </Card>
          {manage && !ended && <PlanCard d={d} path={path} />}
        </div>
      </div>

      <AccessRequestModal open={access} onOpenChange={setAccess} tenantId={tn.id} />
      <LifecycleModal action={lifecycle} onClose={() => setLifecycle(null)} tenantId={tn.id} path={path} />
      <FlagModal flag={flag} onClose={() => setFlag(null)} tenantId={tn.id} path={path} />
      <TerminateModal open={termOpen} d={d} path={path} />
    </>
  );
}

function PlanCard({ d, path }: { d: TenantDetail; path: string }) {
  const { t } = useTranslation();
  const f = useFormat();
  const plans = useQuery<Plan[]>('/plans');
  const [planId, setPlanId] = useState(d.tenant.planId);
  const onError = useErrorToast();
  const { run, busy } = useMutation(() => api.patch<TenantDetail>(`${path}/plan`, { planId }));
  const save = async () => {
    try { await run(); toast.success(t('op.tenant.planChanged')); invalidate(path, '/tenants', '/stats', '/plans'); } catch (e) { onError(e); }
  };
  const options = (plans.data ?? []).filter((p) => p.isActive || p.id === d.tenant.planId)
    .map((p) => ({ value: p.id, label: `${planName(p, f.ar)} · ${t('op.plan.version', { n: p.version })}` }));
  return (
    <Card>
      <CardHeader title={t('op.tenant.plan')} />
      <div className="card-b flex flex-col gap-3">
        <Field label={t('op.col.plan')}>{(id) => <Select id={id} value={planId} onChange={(e) => setPlanId(e.target.value)} options={options} data-testid="op-plan-select" />}</Field>
        <Button size="sm" variant="secondary" disabled={busy || planId === d.tenant.planId} onClick={() => void save()} data-testid="op-plan-save">{t('op.tenant.changePlan')}</Button>
      </div>
    </Card>
  );
}

function LifecycleModal({ action, onClose, tenantId, path }: { action: 'suspend' | 'reactivate' | null; onClose: () => void; tenantId: string; path: string }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState('');
  const onError = useErrorToast();
  const { run, busy } = useMutation((a: string) => api.post<TenantDetail>(`/tenants/${tenantId}/${a}`, { reason: reason.trim() }));
  const ok = reason.trim().length >= MIN_REASON;
  const submit = async () => {
    if (!action || !ok) return;
    try { await run(action); toast.success(t(action === 'suspend' ? 'op.tenant.suspended' : 'op.tenant.reactivated')); setReason(''); onClose(); invalidate(path, '/tenants', '/stats'); }
    catch (e) { onError(e); }
  };
  return (
    <Modal open={action !== null} onOpenChange={(o) => { if (!o) onClose(); }} title={t(action === 'reactivate' ? 'op.tenant.reactivateT' : 'op.tenant.suspendT')}
      description={t(action === 'reactivate' ? 'op.tenant.reactivateD' : 'op.tenant.suspendD')} closeLabel={t('op.close')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('op.cancel')}</Button>
        <Button variant={action === 'reactivate' ? 'success' : 'danger'} disabled={!ok || busy} onClick={() => void submit()} data-testid="op-lifecycle-confirm">{t(action === 'reactivate' ? 'op.tenant.reactivate' : 'op.tenant.suspend')}</Button></>}>
      <Field label={t('op.reason')} required help={t('op.reasonHelp', { n: MIN_REASON })}>
        {(id, desc) => <Textarea id={id} aria-describedby={desc} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="op-lifecycle-reason" />}
      </Field>
    </Modal>
  );
}

function FlagModal({ flag, onClose, tenantId, path }: { flag: { key: string; enabled: boolean } | null; onClose: () => void; tenantId: string; path: string }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState('');
  const onError = useErrorToast();
  const { run, busy } = useMutation(() => api.put<TenantDetail>(`/tenants/${tenantId}/features/${encodeURIComponent(flag!.key)}`, { enabled: flag!.enabled, reason: reason.trim() }));
  const ok = reason.trim().length >= MIN_REASON;
  const submit = async () => {
    if (!flag || !ok) return;
    try { await run(); toast.success(t('op.tenant.flagSaved')); setReason(''); onClose(); invalidate(path); } catch (e) { onError(e); }
  };
  return (
    <Modal open={flag !== null} onOpenChange={(o) => { if (!o) onClose(); }} closeLabel={t('op.close')}
      title={flag ? t(flag.enabled ? 'op.tenant.flagOn' : 'op.tenant.flagOff', { name: t(`op.feat.${flag.key}`) }) : ''} description={t('op.tenant.flagD')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('op.cancel')}</Button><Button disabled={!ok || busy} onClick={() => void submit()} data-testid="op-flag-confirm">{t('op.save')}</Button></>}>
      <Field label={t('op.reason')} required help={t('op.reasonHelp', { n: MIN_REASON })}>
        {(id, desc) => <Textarea id={id} aria-describedby={desc} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="op-flag-reason" />}
      </Field>
    </Modal>
  );
}

const STEP_STATE: Record<string, TrackerState> = { pending: 'todo', active: 'cur', done: 'done', blocked: 'rej' };

export function terminationSteps(term: Termination | null, retentionDays: number) {
  const keys = ['export', 'retention', 'purge', 'certificate'] as const;
  return keys.map((key, i) => {
    const s = term?.steps.find((x) => x.key === key);
    return { key, state: s ? STEP_STATE[s.status] ?? 'todo' : (i === 0 && !term ? 'cur' : 'todo') as TrackerState, retentionDays };
  });
}

function TerminateModal({ open, d, path }: { open: boolean; d: TenantDetail; path: string }) {
  const { t } = useTranslation();
  const f = useFormat();
  const [typed, setTyped] = useState('');
  const onError = useErrorToast();
  const { run, busy } = useMutation(() => api.post<TenantDetail>(`${path}/terminate`, { confirmName: typed }));
  const term = d.termination;
  const name = d.tenant.nameEn;
  const matches = confirmNameMatches(typed, name);
  const close = () => { setTyped(''); setSearchParam('modal', null); };
  const start = async () => {
    if (!matches) return;
    try { await run(); toast.success(t('op.term.started')); invalidate(path, '/tenants', '/stats'); } catch (e) { onError(e); }
  };
  const retention = term?.retentionDays ?? 30;
  const steps = terminationSteps(term, retention).map((s) => ({
    title: t(`op.term.s.${s.key}`, { days: retention }),
    meta: s.key === 'export' && term?.exportReady ? <a className="link" href={`/api/v1/operator${path}/termination/export`} data-testid="op-term-export">{t('op.term.download')}</a>
      : s.key === 'certificate' && term?.certificateReady ? <a className="link" href={`/api/v1/operator${path}/termination/certificate`} data-testid="op-term-cert">{t('op.term.downloadCert')}</a>
      : s.key === 'retention' && term?.purgeAfter ? t('op.term.purgeAfter', { date: f.date(term.purgeAfter) })
      : s.key === 'purge' && term?.purgedAt ? f.dateTime(term.purgedAt) : undefined,
    state: s.state,
  }));
  return (
    <Modal open={open} onOpenChange={(o) => { if (!o) close(); }} title={t('op.term.title')} description={t('op.term.sub')} closeLabel={t('op.close')}
      footer={term ? <Button variant="ghost" onClick={close}>{t('op.close')}</Button> : <>
        <Button variant="ghost" onClick={close}>{t('op.cancel')}</Button>
        <Button variant="danger" disabled={!matches || busy} onClick={() => void start()} data-testid="op-term-start">{t('op.term.start')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="op-term-modal">
        <Tracker steps={steps} />
        {term?.legalHold && <Callout className="text-[13px]" icon={<Power className="c-danger" />}><span data-testid="op-term-hold">{t('op.term.legalHold')}</span></Callout>}
        {!term && (
          <Field label={t('op.term.confirm')} required help={t('op.term.confirmHelp')}>
            {(id, desc) => <Input id={id} aria-describedby={desc} value={typed} onChange={(e) => setTyped(e.target.value)} placeholder={name} autoComplete="off" data-testid="op-term-name" />}
          </Field>
        )}
      </div>
    </Modal>
  );
}
