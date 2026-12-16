import { useCallback, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { CircleCheck, CircleX, List, Plug, RefreshCw, Settings2, TriangleAlert, Wrench } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiList, useApiQuery, type Page as ApiPage } from '@epms/api-client';
import {
  Button, Callout, Card, CardHeader, Chart, Chip, Drawer, Field, IconButton, Input, Modal, RadioCards, ScreenState, Select, Skeleton, Switch, TableSkeleton, cn, toast, type ChartTheme,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { fieldErrorsOf } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import {
  HR_EVENT_TONE, HR_ITEM_TONE, HR_MAPPING_FIELDS, HR_SOURCE_FIELDS, INT_KEY, OVERRIDE_FIELDS, cronToSchedule, effectText, filledSecrets, manageRule, queryString, scheduleLabel, scheduleToCron,
} from '../lib';
import { ConfigFields, TestResultLine, useIntFmt } from '../components';
import type { HrEvent, HrItemDto, HrItemStatus, HrRunDto, HrSourceDto, HrSourceKind, HrSourceTestDto, HrWeeklyDto } from '../types';

const RUNS_KEY = [...INT_KEY, 'hr-runs'];
const SOURCE_KEY = [...INT_KEY, 'hr-source'];
const ITEMS_KEY = [...INT_KEY, 'hr-items'];

/** HR sync (M20 §7.2): joiners, movers and leavers from the HR system, with the sync log and manual overrides. */
export function HrSyncPage() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const runs = useApiQuery<ApiPage<HrRunDto>>(RUNS_KEY, '/int/hr-sync/runs', {
    refetchInterval: (q) => (q.state.data?.items.some((r) => r.status === 'running') ? 4000 : false),
  });
  const source = useApiQuery<{ source: HrSourceDto | null }>(SOURCE_KEY, '/int/hr-source');
  const [busy, setBusy] = useState<'run' | 'confirm' | null>(null);
  const [configuring, setConfiguring] = useState(false);
  const running = runs.data?.items.some((r) => r.status === 'running') ?? false;
  const waiting = runs.data?.items.find((r) => r.status === 'awaiting_confirmation') ?? null;

  const refresh = () => Promise.all([qc.invalidateQueries({ queryKey: RUNS_KEY }), qc.invalidateQueries({ queryKey: ITEMS_KEY }), qc.invalidateQueries({ queryKey: [...INT_KEY, 'hr-weekly'] })]);
  const run = async () => {
    setBusy('run');
    try { await api.post<HrRunDto>('/int/hr-sync/run', {}); toast.info(t('int.hr.started')); await refresh(); }
    catch (e) { if (e instanceof ApiError && e.code === 'sync_running') toast.info(t('int.hr.alreadyRunning')); else onError(e); } finally { setBusy(null); }
  };
  const confirm = async () => {
    if (!waiting) return;
    setBusy('confirm');
    try { await api.post<HrRunDto>(`/int/hr-sync/runs/${waiting.id}/confirm`); toast.success(t('int.hr.confirmed')); await refresh(); }
    catch (e) { onError(e); } finally { setBusy(null); }
  };

  return (
    <Page title={t('nav.hr-sync')} subtitle={t('int.hr.sub')}
      actions={<Button variant="primary" icon={<RefreshCw className={cn(running && 'animate-spin')} />} loading={busy === 'run'} disabled={running || !!busy || !source.data?.source}
        onClick={() => void run()} data-testid="hr-run">{running ? t('int.hr.running') : t('int.hr.run')}</Button>}>
      {waiting && (
        <Callout icon={<TriangleAlert />} className="callout-warning mb-4">
          <div className="flex flex-wrap items-center gap-3" data-testid="hr-awaiting">
            <span className="flex-1 min-w-[200px]" role="alert">{t('int.hr.awaiting', { pct: source.data?.source?.safetyThresholdPct ?? 10 })}</span>
            <Button size="sm" variant="primary" loading={busy === 'confirm'} onClick={() => void confirm()} data-testid="hr-confirm">{t('int.hr.confirm')}</Button>
          </div>
        </Callout>
      )}
      <div className="grid grid-cols-1 xl:grid-cols-[360px_1fr] gap-4">
        <LastRunCard runs={runs} source={source.data?.source ?? null} sourcePending={source.isPending} onConfigure={() => setConfiguring(true)} />
        <WeeklyCard />
      </div>
      <SyncLog runs={runs.data?.items ?? []} />
      {configuring && source.data && <SourceDrawer source={source.data.source} onClose={() => setConfiguring(false)} />}
    </Page>
  );
}

function useSourceText() {
  const { t } = useTranslation();
  return useCallback((s: HrSourceDto) => {
    const sch = cronToSchedule(s.scheduleCron);
    const schedule = sch.mode === 'custom' ? sch.at : (() => { const l = scheduleLabel(sch); return t(l.key, l.params); })();
    const kind = t(`int.hr.kind.${s.kind}`);
    return s.vendor ? t('int.hr.source', { kind, vendor: s.vendor, schedule }) : t('int.hr.sourceNoVendor', { kind, schedule });
  }, [t]);
}

function LastRunCard({ runs, source, sourcePending, onConfigure }: { runs: ReturnType<typeof useApiQuery<ApiPage<HrRunDto>>>; source: HrSourceDto | null; sourcePending: boolean; onConfigure: () => void }) {
  const { t } = useTranslation();
  const fmt = useIntFmt();
  const sourceText = useSourceText();
  const last = runs.data?.items[0];
  const tile = !last ? null : last.status === 'success' ? { Icon: CircleCheck, tone: 't-green' } : last.status === 'failed' ? { Icon: CircleX, tone: 't-red' } : last.status === 'running' ? { Icon: RefreshCw, tone: 't-sky' } : { Icon: TriangleAlert, tone: 't-amber' };
  return (
    <Card className="p-5" data-testid="hr-last">
      {runs.isPending ? <Skeleton className="h-[150px]" /> : runs.error ? <ScreenState kind="error" traceId={runs.error.traceId} onRetry={() => void runs.refetch()} /> : !last || !tile ? (
        <ScreenState kind="empty" className="!py-4" title={t('int.hr.none')} description={source ? t('int.hr.noneD') : t('int.hr.noSource')} />
      ) : (
        <>
          <div className="flex items-center gap-3" data-status={last.status}>
            <span className={cn('tile lg', tile.tone)} aria-hidden><tile.Icon className={cn('ic', last.status === 'running' && 'animate-spin')} /></span>
            <div className="min-w-0">
              <h3 className="font-bold text-[16px]" data-testid="hr-last-title">{t(`int.hr.last.${last.status}`)}</h3>
              <div className="text-[12.5px] muted">
                {[fmt.dateTime(last.finishedAt ?? last.startedAt), t('int.hr.records', { count: last.records, n: fmt.num(last.records) }),
                  ...(last.warnings ? [t('int.hr.warnings', { count: last.warnings, n: fmt.num(last.warnings) })] : []),
                  ...(last.errors ? [t('int.hr.errorsN', { count: last.errors, n: fmt.num(last.errors) })] : [])].join(' · ')}
              </div>
            </div>
          </div>
          <div className="grid grid-cols-3 gap-2 mt-4 text-center">
            <div className="p-2.5 rounded-xl bg-[var(--success-soft)]"><div className="font-bold text-[20px] c-success num" data-testid="hr-joiners">{fmt.num(last.joiners)}</div><div className="text-[11px]">{t('int.hr.joiners')}</div></div>
            <div className="p-2.5 rounded-xl bg-[var(--info-soft)]"><div className="font-bold text-[20px] c-info num" data-testid="hr-movers">{fmt.num(last.movers)}</div><div className="text-[11px]">{t('int.hr.movers')}</div></div>
            <div className="p-2.5 rounded-xl bg-[var(--danger-soft)]"><div className="font-bold text-[20px] c-danger num" data-testid="hr-leavers">{fmt.num(last.leavers)}</div><div className="text-[11px]">{t('int.hr.leavers')}</div></div>
          </div>
        </>
      )}
      <div className="text-[12px] muted mt-4 flex items-start gap-2">
        <Plug className="ic shrink-0 mt-0.5" aria-hidden />
        <span className="flex-1 min-w-0" data-testid="hr-source-line">{sourcePending ? '…' : source ? sourceText(source) : t('int.hr.noSourceShort')}</span>
      </div>
      <Button size="sm" variant="ghost" className="mt-2 -ms-2" icon={<Settings2 />} onClick={onConfigure} disabled={sourcePending} data-testid="hr-configure">{t('int.hr.configure')}</Button>
    </Card>
  );
}

function WeeklyCard() {
  const { t } = useTranslation();
  const fmt = useIntFmt();
  const weekly = useApiQuery<HrWeeklyDto>([...INT_KEY, 'hr-weekly'], '/int/hr-sync/weekly?weeks=10');
  const weeks = weekly.data?.weeks;
  const option = useCallback((th: ChartTheme) => {
    const bar = (name: string, key: 'joiners' | 'movers' | 'leavers', color: string, top = false) =>
      ({ name, type: 'bar', stack: 'w', barMaxWidth: 22, data: (weeks ?? []).map((w) => w[key]), itemStyle: { color, ...(top ? { borderRadius: [4, 4, 0, 0] } : {}) } });
    return {
      grid: { left: 8, right: 8, top: 28, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' } }, legend: { top: 0, [th.rtl ? 'left' : 'right']: 0 },
      xAxis: { type: 'category', inverse: th.rtl, data: (weeks ?? []).map((w) => fmt.day(w.weekStart)), axisLabel: { color: th.muted }, axisTick: { show: false } },
      yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
      series: [bar(t('int.hr.joiners'), 'joiners', '#00A35C'), bar(t('int.hr.movers'), 'movers', '#016BF8'), bar(t('int.hr.leavers'), 'leavers', '#DB3030', true)],
    };
  }, [weeks, fmt, t]);
  const sum = (k: 'joiners' | 'movers' | 'leavers') => fmt.num((weeks ?? []).reduce((a, w) => a + w[k], 0));
  return (
    <Card data-testid="hr-weekly">
      <div className="card-h no-b"><h3 className="card-title">{t('int.hr.trend')}</h3></div>
      <div className="card-b">
        {weekly.isPending ? <Skeleton className="h-[200px]" /> : weekly.error ? <ScreenState kind="error" traceId={weekly.error.traceId} onRetry={() => void weekly.refetch()} />
          : !weeks?.length ? <ScreenState kind="empty" className="!py-4" title={t('int.hr.none')} />
          : <Chart option={option} height={200} label={t('int.hr.trendLabel', { joiners: sum('joiners'), movers: sum('movers'), leavers: sum('leavers') })} />}
      </div>
    </Card>
  );
}

const EVENTS: readonly HrEvent[] = ['join', 'move', 'leave', 'update', 'noop'];
const ITEM_STATUSES: readonly HrItemStatus[] = ['success', 'failed', 'overridden', 'skipped'];

function SyncLog({ runs }: { runs: readonly HrRunDto[] }) {
  const { t, i18n } = useTranslation();
  const fmt = useIntFmt();
  const { can } = useSession();
  const canOverride = can(manageRule);
  const [f, setF] = useState({ runId: '', event: '', status: '', from: '', to: '' });
  const [overriding, setOverriding] = useState<HrItemDto | null>(null);
  const list = useApiList<HrItemDto>([...ITEMS_KEY, f], `/int/hr-sync/items${queryString(f)}`, 50);
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const has = useCallback((k: string) => i18n.exists(k) || i18n.exists(`${k}_other`), [i18n]);
  const filtered = Object.values(f).some(Boolean);
  return (
    <Card className="mt-4" data-testid="hr-log">
      <CardHeader icon={<List />} tone="t-navy" title={t('int.hr.log')} subtitle={t('int.hr.logD')} />
      <div className="card-b grid grid-cols-2 md:grid-cols-5 gap-3 border-b border-[var(--border)]">
        <Field label={t('int.hr.f.run')}>{(id) => <Select id={id} value={f.runId} onChange={(e) => setF({ ...f, runId: e.target.value })} data-testid="hr-f-run"
          options={[{ value: '', label: t('int.all') }, ...runs.map((r) => ({ value: r.id, label: fmt.dateTime(r.startedAt) }))]} />}</Field>
        <Field label={t('int.hr.event')}>{(id) => <Select id={id} value={f.event} onChange={(e) => setF({ ...f, event: e.target.value })} data-testid="hr-f-event"
          options={[{ value: '', label: t('int.all') }, ...EVENTS.map((e) => ({ value: e, label: t(`int.hr.e.${e}`) }))]} />}</Field>
        <Field label={t('int.status')}>{(id) => <Select id={id} value={f.status} onChange={(e) => setF({ ...f, status: e.target.value })} data-testid="hr-f-status"
          options={[{ value: '', label: t('int.all') }, ...ITEM_STATUSES.map((s) => ({ value: s, label: t(`int.hr.st.${s}`) }))]} />}</Field>
        <Field label={t('int.hr.f.from')}>{(id) => <Input id={id} type="date" dir="ltr" value={f.from} max={f.to || undefined} onChange={(e) => setF({ ...f, from: e.target.value })} />}</Field>
        <Field label={t('int.hr.f.to')}>{(id) => <Input id={id} type="date" dir="ltr" value={f.to} min={f.from || undefined} onChange={(e) => setF({ ...f, to: e.target.value })} />}</Field>
      </div>
      {list.isPending ? <TableSkeleton rows={5} cols={5} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
        <ScreenState kind="empty" title={filtered ? t('int.hr.noMatch') : t('int.hr.none')} />
      ) : (
        <div className="tbl-wrap">
          <table className="tbl" data-testid="hr-table">
            <caption className="sr-only">{t('int.hr.log')}</caption>
            <thead><tr>
              <th scope="col">{t('int.hr.date')}</th><th scope="col">{t('int.hr.event')}</th><th scope="col">{t('int.hr.user')}</th>
              <th scope="col" className="hidden md:table-cell">{t('int.hr.effect')}</th><th scope="col">{t('int.status')}</th><th scope="col"><span className="sr-only">{t('int.actions')}</span></th>
            </tr></thead>
            <tbody>
              {rows.map((r) => {
                const eff = effectText(r.effectKey, r.effectParams, r.errorCode, has);
                return (
                  <tr key={r.id} data-testid="hr-row" data-status={r.status} data-event={r.event}>
                    <td className="num whitespace-nowrap">{fmt.dateTime(r.at)}</td>
                    <td><Chip tone={HR_EVENT_TONE[r.event]} dot={false}>{t(`int.hr.e.${r.event}`)}</Chip></td>
                    <td><div className="strong">{r.user?.name ?? r.name}</div><div className="text-[11.5px] muted mono" dir="ltr">{r.employeeNo}</div></td>
                    <td className="hidden md:table-cell text-[12.5px]" data-testid="hr-effect">{t(eff.key, eff.params)}</td>
                    <td><Chip tone={HR_ITEM_TONE[r.status]}>{t(`int.hr.st.${r.status}`)}</Chip></td>
                    <td>
                      <div className="actions">
                        {r.status === 'failed' && canOverride && (
                          <IconButton label={t('int.hr.overrideX', { name: r.user?.name ?? r.name })} onClick={() => setOverriding(r)} data-testid="hr-override"><Wrench /></IconButton>
                        )}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      {list.hasNextPage && <div className="p-3 border-t border-[var(--border)] text-center"><Button variant="ghost" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('int.more')}</Button></div>}
      {overriding && <OverrideModal item={overriding} onClose={() => setOverriding(null)} />}
    </Card>
  );
}

function OverrideModal({ item, onClose }: { item: HrItemDto; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [values, setValues] = useState<Record<string, string>>(() => Object.fromEntries(OVERRIDE_FIELDS.map((k) => [k, item.diff[k]?.to ?? ''])));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const eff = effectText(item.effectKey, item.effectParams, item.errorCode, (k) => i18n.exists(k) || i18n.exists(`${k}_other`));
  const diff = Object.entries(item.diff);
  const apply = async () => {
    setBusy(true); setErrors({});
    try {
      const body = Object.fromEntries(Object.entries(values).map(([k, v]) => [k, v.trim()]).filter(([, v]) => v !== ''));
      await api.post<HrItemDto>(`/int/hr-sync/items/${item.id}/override`, body);
      toast.success(t('int.hr.overridden'));
      await qc.invalidateQueries({ queryKey: ITEMS_KEY });
      onClose();
    } catch (e) { const fe = fieldErrorsOf(e); if (fe) setErrors(fe); else onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" closeLabel={t('hdr.close')} title={t('int.hr.override')} description={`${item.name} · ${item.employeeNo}`}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void apply()} data-testid="hr-apply">{t('int.hr.apply')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="hr-override-modal">
        <Callout icon={<TriangleAlert />} className="callout-warning">{t(eff.key, eff.params)}</Callout>
        {diff.length > 0 && (
          <div className="tbl-wrap rounded-xl border border-[var(--border)]">
            <table className="tbl" data-testid="hr-diff">
              <caption className="sr-only">{t('int.hr.diff')}</caption>
              <thead><tr><th scope="col">{t('int.hr.field')}</th><th scope="col">{t('int.hr.old')}</th><th scope="col">{t('int.hr.new')}</th></tr></thead>
              <tbody>
                {diff.map(([k, v]) => (
                  <tr key={k}>
                    <td>{t(`int.map.${k}`, { defaultValue: k })}</td>
                    <td><span className="text-[12.5px] line-through muted" dir="auto">{v.from ?? '—'}</span></td>
                    <td><span className="text-[12.5px] font-semibold" dir="auto">{v.to ?? '—'}</span></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <div className="grid sm:grid-cols-2 gap-4">
          {OVERRIDE_FIELDS.map((k) => (
            <Field key={k} label={t(`int.map.${k}`)} error={errors[k] ? t('adm.err.invalid') : undefined}>
              {(id, d) => <Input id={id} aria-describedby={d} dir={k === 'managerEmail' || k === 'orgUnitCode' ? 'ltr' : 'auto'} type={k === 'managerEmail' ? 'email' : 'text'}
                value={values[k] ?? ''} invalid={!!errors[k]} onChange={(e) => setValues({ ...values, [k]: e.target.value })} data-testid={`hr-ov-${k}`} />}
            </Field>
          ))}
        </div>
      </div>
    </Modal>
  );
}

type Mode = 'manual' | 'hourly' | 'daily' | 'custom';

function SourceDrawer({ source, onClose }: { source: HrSourceDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const initial = cronToSchedule(source?.scheduleCron ?? '0 6 * * *');
  const [kind, setKind] = useState<HrSourceKind>(source?.kind ?? 'sftp_csv');
  const [vendor, setVendor] = useState(source?.vendor ?? '');
  const [mode, setMode] = useState<Mode>(initial.mode);
  const [at, setAt] = useState(initial.mode === 'daily' ? initial.at ?? '06:00' : '06:00');
  const [cron, setCron] = useState(initial.mode === 'custom' ? initial.at : '');
  const [config, setConfig] = useState<Record<string, unknown>>({ port: 22, ...source?.config });
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [secretsSet, setSecretsSet] = useState(source?.secretsSet ?? []);
  const [mapping, setMapping] = useState<Record<string, string>>(source?.mapping ?? {});
  const [enabled, setEnabled] = useState(source?.enabled ?? true);
  const [threshold, setThreshold] = useState(source?.safetyThresholdPct ?? 10);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState<'save' | 'test' | null>(null);
  const [test, setTest] = useState<HrSourceTestDto | null>(null);
  const columns = test?.preview?.columns ?? [];

  const persist = async () => {
    setErrors({});
    const s = filledSecrets(secrets);
    const scheduleCron = mode === 'custom' ? cron.trim() || null : scheduleToCron({ mode, at: mode === 'daily' ? at : null });
    try {
      const res = await api.put<{ source: HrSourceDto } | HrSourceDto>('/int/hr-source', {
        kind, vendor: vendor.trim(), scheduleCron, mapping, config: kind === 'scim' ? {} : config, enabled, safetyThresholdPct: threshold, ...(Object.keys(s).length ? { secrets: s } : {}),
      });
      const dto = 'source' in res.data ? res.data.source : res.data;
      setSecrets({}); setSecretsSet(dto.secretsSet);
      qc.setQueryData(SOURCE_KEY, { source: dto });
      return true;
    } catch (e) {
      const fe = fieldErrorsOf(e);
      if (fe) setErrors(Object.fromEntries(Object.entries(fe).map(([k, v]) => [k.replace(/^(config|secrets)\./, ''), v]))); else onError(e);
      return false;
    }
  };
  const save = async () => { setBusy('save'); try { if (await persist()) { toast.success(t('int.saved')); onClose(); } } finally { setBusy(null); } };
  const runTest = async () => {
    setBusy('test'); setTest(null);
    try { if (await persist()) setTest(await api.post<HrSourceTestDto>('/int/hr-source/test')); } catch (e) { onError(e); } finally { setBusy(null); }
  };

  return (
    <Drawer open onOpenChange={(o) => !o && onClose()} title={t('int.hr.sourceT')} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="secondary" icon={<Plug />} loading={busy === 'test'} disabled={!!busy} onClick={() => void runTest()} data-testid="hr-src-test">{t('int.test')}</Button>
        <Button variant="primary" loading={busy === 'save'} disabled={!!busy} onClick={() => void save()} data-testid="hr-src-save">{t('common.save')}</Button>
      </>}>
      <div className="flex flex-col gap-4" data-testid="hr-source">
        <RadioCards name="hr-kind" label={t('int.hr.kindL')} columns={1} value={kind} onChange={(v) => setKind(v as HrSourceKind)}
          options={(['sftp_csv', 'api', 'scim'] as const).map((k) => ({ value: k, title: t(`int.hr.kind.${k}`), description: t(`int.hr.kind.${k}D`) }))} />
        <Field label={t('int.hr.vendor')} help={t('int.hr.vendorHelp')}>{(id, d) => <Input id={id} aria-describedby={d} value={vendor} placeholder="Workday" onChange={(e) => setVendor(e.target.value)} data-testid="hr-src-vendor" />}</Field>
        {kind === 'scim' ? <Callout className="callout-info">{t('int.hr.scimHint')}</Callout> : (
          <ConfigFields fields={HR_SOURCE_FIELDS[kind]} values={config} onChange={(k, v) => setConfig({ ...config, [k]: v })} secrets={secrets} onSecret={(k, v) => setSecrets({ ...secrets, [k]: v })}
            secretsSet={secretsSet} errors={errors} testIdPrefix="hr-src-f" />
        )}
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('int.hr.schedule')}>{(id) => <Select id={id} value={mode} onChange={(e) => setMode(e.target.value as Mode)} data-testid="hr-src-mode"
            options={(['manual', 'hourly', 'daily', 'custom'] as const).map((m) => ({ value: m, label: t(`int.sched.mode.${m}`) }))} />}</Field>
          {mode === 'daily' && <Field label={t('int.sched.at')} help={t('int.sched.tenantTime')}>{(id, d) => <Input id={id} aria-describedby={d} type="time" dir="ltr" value={at} onChange={(e) => setAt(e.target.value)} data-testid="hr-src-at" />}</Field>}
          {mode === 'custom' && <Field label={t('int.hr.cron')} error={errors.scheduleCron ? t('adm.err.invalid') : undefined}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" className="mono" value={cron} onChange={(e) => setCron(e.target.value)} />}</Field>}
        </div>
        <div className="grid sm:grid-cols-2 gap-4 items-end">
          <Field label={t('int.hr.threshold')} help={t('int.hr.thresholdHelp')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={100} dir="ltr" value={threshold}
            onChange={(e) => setThreshold(Number(e.target.value) || 0)} data-testid="hr-src-threshold" />}</Field>
          <div className="pb-2"><Switch label={t('int.hr.enabled')} checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /></div>
        </div>
        {kind !== 'scim' && (
          <fieldset className="flex flex-col gap-2">
            <legend className="label">{t('int.hr.mapping')}</legend>
            <p className="help">{t('int.hr.mappingHelp')}</p>
            {columns.length > 0 && <datalist id="hr-columns">{columns.map((c) => <option key={c} value={c} />)}</datalist>}
            {HR_MAPPING_FIELDS.map((k) => (
              <div key={k} className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)] gap-2 items-center">
                <label htmlFor={`hr-map-${k}`} className="text-[13px] font-medium">{t(`int.map.${k}`)}</label>
                <Input id={`hr-map-${k}`} dir="ltr" className="mono text-[12px]" list={columns.length ? 'hr-columns' : undefined} value={mapping[k] ?? ''}
                  onChange={(e) => setMapping({ ...mapping, [k]: e.target.value })} data-testid={`hr-map-${k}`} />
              </div>
            ))}
          </fieldset>
        )}
        <TestResultLine result={test} />
        {test?.preview && test.preview.rows.length > 0 && (
          <div>
            <div className="font-semibold text-[13px] mb-1.5">{t('int.hr.preview')}</div>
            <div className="tbl-wrap rounded-xl border border-[var(--border)]">
              <table className="tbl" data-testid="hr-preview">
                <caption className="sr-only">{t('int.hr.preview')}</caption>
                <thead><tr>{test.preview.columns.map((c) => <th key={c} scope="col"><span dir="ltr" className="mono text-[11.5px]">{c}</span></th>)}</tr></thead>
                <tbody>{test.preview.rows.slice(0, 5).map((r, i) => <tr key={i}>{r.map((c, j) => <td key={j} className="text-[12px] whitespace-nowrap" dir="auto">{c}</td>)}</tr>)}</tbody>
              </table>
            </div>
          </div>
        )}
      </div>
    </Drawer>
  );
}
