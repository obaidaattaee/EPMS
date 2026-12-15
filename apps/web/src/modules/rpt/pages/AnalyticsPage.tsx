import { useCallback, useMemo, useState, type ReactNode } from 'react';
import { Link, useNavigate } from '@tanstack/react-router';
import {
  Activity, BadgeCheck, CalendarClock, ChartColumn, ClipboardCheck, FileWarning, Grid3x3, Info, Languages, Library, Radar, ShieldAlert, Siren, Stamp, Timer,
  TrendingUp, UsersRound,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { perm } from '@epms/permissions';
import { useApiQuery } from '@epms/api-client';
import { Avatar, Button, Callout, Chart, Gauge, KpiSkeleton, ScreenState, StackedBar, type ChartTheme } from '@epms/ui';
import { useSession } from '../../../lib/session';
import { C, CLASS_COLOR, DataAlt, DrillDrawer, ExportMenu, RISK_COLOR, RPT_KEY, WidgetCard, WidgetState, pctColor, pctInk, qs, useExport, useFmt, useReportParams,
  type DrillTarget } from '../lib';
import { ScheduleModal } from '../ScheduleModal';
import type { Cell, SectionDto, WidgetDto } from '../types';
import { KpiLink } from './DashboardPage';

export const SECTIONS: readonly { id: string; icon: ReactNode; tone: string }[] = [
  { id: 'attestation', icon: <BadgeCheck />, tone: 't-green' }, { id: 'reviews', icon: <CalendarClock />, tone: 't-violet' },
  { id: 'approvals', icon: <Stamp />, tone: 't-navy' }, { id: 'exceptions', icon: <FileWarning />, tone: 't-amber' },
  { id: 'coverage', icon: <Radar />, tone: 't-teal' }, { id: 'inventory', icon: <Library />, tone: 't-sky' },
  { id: 'violations', icon: <Siren />, tone: 't-red' }, { id: 'activity', icon: <Activity />, tone: 't-gold' },
];

const col = (w: WidgetDto, name: string) => w.columns.indexOf(name);
const n = (x: Cell | undefined) => (typeof x === 'number' ? x : 0);
const w = (d: SectionDto, key: string) => d.widgets.find((x) => x.key === key);

/** Analytics (M17 §7.2): the BRD dashboards RP-02…RP-10 with drill-down, export and scheduled e-mail. */
export function AnalyticsPage() {
  const { t } = useTranslation();
  const { can } = useSession();
  const { period, section: raw, set } = useReportParams('analytics');
  const section = SECTIONS.some((s) => s.id === raw) ? raw! : 'attestation';
  const q = useApiQuery<SectionDto>([...RPT_KEY, 'analytics', section, period], `/reports/analytics/${section}${qs({ period })}`);
  const [drill, setDrill] = useState<DrillTarget | null>(null);
  const [schedule, setSchedule] = useState(false);
  const exp = useExport();

  return (
    <div className="page" data-testid="rpt-analytics" data-section={section}>
      <div className="page-h">
        <div><h2 className="page-title">{t('rpt.ana.title')}</h2><p className="page-sub">{t('rpt.ana.sub')}</p></div>
        <div className="flex flex-wrap gap-2 no-print">
          {can(perm('rpt.schedule')) && <Button size="sm" onClick={() => setSchedule(true)} data-testid="rpt-schedule-open"><CalendarClock className="ic" aria-hidden />{t('rpt.sched.button')}</Button>}
          <ExportMenu busy={exp.busy} onPick={(fmt) => void exp.run(`analytics:${section}`, fmt, { period })} />
        </div>
      </div>
      <div className="grid grid-cols-1 lg:grid-cols-[250px_1fr] gap-4">
        <nav className="secmenu" aria-label={t('rpt.ana.sections')}>
          {SECTIONS.map((s) => (
            <a key={s.id} href={`?section=${s.id}`} className={section === s.id ? 'on' : ''} aria-current={section === s.id ? 'page' : undefined} data-testid={`rpt-sec-${s.id}`}
              onClick={(e) => { e.preventDefault(); set({ section: s.id }); }}>
              <span className={`tile sm ${s.tone}`} aria-hidden><span className="ic">{s.icon}</span></span>
              <span className="min-w-0"><span className="t block">{t(`rpt.sec.${s.id}`)}</span><span className="d block">{t(`rpt.sec.${s.id}D`)}</span></span>
            </a>
          ))}
        </nav>
        <div className="min-w-0 flex flex-col gap-4">
          {q.isPending ? <div className="grid grid-cols-2 xl:grid-cols-4 gap-4">{Array.from({ length: 4 }, (_, i) => <KpiSkeleton key={i} />)}</div>
            : q.error ? <ScreenState kind={q.error.status === 403 ? 'forbidden' : 'error'} traceId={q.error.traceId} onRetry={() => void q.refetch()} />
            : <SectionBody d={q.data} period={period} onDrill={setDrill} />}
        </div>
      </div>
      <DrillDrawer target={drill} onClose={() => setDrill(null)} period={period} />
      <ScheduleModal open={schedule} onClose={() => setSchedule(false)} section={section} />
    </div>
  );
}

function SectionBody({ d, period, onDrill }: { d: SectionDto; period: string; onDrill: (t: DrillTarget) => void }) {
  const { t } = useTranslation();
  if (d.hidden) return <ScreenState kind="forbidden" title={t('rpt.ana.hidden')} />;
  return <>
    {d.sodDisabled && <Callout icon={<ShieldAlert />} className="!bg-[var(--warning-soft)]"><span data-testid="rpt-sod-banner">{t('rpt.sodOff', { n: d.selfApproved })}</span></Callout>}
    {d.kpis.length > 0 && <div className="grid grid-cols-2 xl:grid-cols-4 gap-4" data-testid="rpt-section-kpis">
      {d.kpis.map((k) => <KpiLink key={k.key} k={k} period={period} prefix={`rpt.k.${d.section}`} />)}</div>}
    {d.section === 'attestation' && <AttestationWidgets d={d} onDrill={onDrill} />}
    {d.section === 'reviews' && <ReviewWidgets d={d} onDrill={onDrill} />}
    {d.section === 'approvals' && <ApprovalWidgets d={d} onDrill={onDrill} />}
    {d.section === 'exceptions' && <ExceptionWidgets d={d} onDrill={onDrill} />}
    {d.section === 'coverage' && <CoverageWidgets d={d} />}
    {d.section === 'inventory' && <InventoryWidgets d={d} onDrill={onDrill} />}
    {d.section === 'violations' && <ViolationWidgets d={d} />}
    {d.section === 'activity' && <ActivityWidgets d={d} />}
  </>;
}

const empty = (x?: WidgetDto) => !x || x.rows.length === 0;
function Empty() {
  const { t } = useTranslation();
  return <ScreenState kind="empty" title={t('rpt.empty')} description={t('rpt.emptyD')} />;
}

function AttestationWidgets({ d, onDrill }: { d: SectionDto; onDrill: (t: DrillTarget) => void }) {
  const { t } = useTranslation();
  const f = useFmt();
  const navigate = useNavigate();
  const heat = w(d, 'heatmap'), low = w(d, 'lowest');
  const months = heat ? heat.columns.slice(2) : [];
  const lowOption = useCallback((th: ChartTheme) => ({
    grid: { left: th.rtl ? 16 : 150, right: th.rtl ? 150 : 16, top: 8, bottom: 24 }, tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' }, valueFormatter: (x: number) => `${x}%` },
    xAxis: { type: 'value', max: 100, inverse: th.rtl, axisLabel: { color: th.muted, formatter: '{value}%' }, splitLine: { lineStyle: { color: th.grid } } },
    yAxis: { type: 'category', inverse: true, position: th.rtl ? 'right' : 'left', data: low!.rows.map((r) => String(r[col(low!, 'code')] ?? r[col(low!, 'title')])), axisLabel: { color: th.text } },
    series: [{ type: 'bar', barWidth: 14, data: low!.rows.map((r) => ({ value: n(r[col(low!, 'rate')]), itemStyle: { color: pctColor(n(r[col(low!, 'rate')])), borderRadius: 4 } })) }],
  }), [low]);
  return <>
    <WidgetCard title={t('rpt.w.heatmap')} sub={t('rpt.w.heatmapS')} icon={<Grid3x3 />} tone="t-green" testId="rpt-w-heatmap">
      {empty(heat) ? <Empty /> : <>
        <div className="overflow-x-auto" role="table" aria-label={t('rpt.w.heatmap')}>
          <div className="grid gap-1 min-w-[720px]" style={{ gridTemplateColumns: `minmax(110px,1.4fr) repeat(${months.length}, minmax(38px,1fr))` }}>
            <span role="columnheader" />
            {months.map((m) => <span key={m} role="columnheader" className="text-[11px] muted text-center">{f.month(m)}</span>)}
            {heat!.rows.map((r) => {
              const dept = String(r[0]), label = String(r[1]);
              return [<span key={`${dept}-h`} role="rowheader" className="text-[12.5px] font-medium truncate">{label}</span>,
                ...months.map((m, i) => {
                  const x = r[i + 2];
                  return typeof x === 'number'
                    ? <button key={`${dept}-${m}`} type="button" role="cell" className="rounded-md text-[11.5px] font-semibold num h-8" data-testid={`rpt-heat-${dept}-${m}`}
                        style={{ background: pctColor(x), color: pctInk(x) }} title={`${label} · ${f.monthYear(m)}: ${x}%`}
                        onClick={() => onDrill({ section: 'attestation', widget: 'heatmap', key: `${dept}:${m}`, title: t('rpt.drill.cell', { name: label, month: f.monthYear(m) }) })}>{x}</button>
                    : <span key={`${dept}-${m}`} role="cell" className="rounded-md h-8 bg-[var(--surface-3)]" aria-label="—" />;
                })];
            })}
          </div>
        </div>
        <DataAlt label={t('rpt.w.heatmap')} columns={[t('rpt.col.department'), ...months.map(f.monthYear)]} rows={heat!.rows.map((r) => [r[1], ...r.slice(2)])} />
      </>}
    </WidgetCard>
    <WidgetCard title={t('rpt.w.lowest')} sub={t('rpt.w.lowestS')} icon={<ChartColumn />} tone="t-red" testId="rpt-w-lowest">
      {empty(low) ? <Empty /> : <>
        <Chart option={lowOption} height={Math.max(160, low!.rows.length * 28 + 40)} label={t('rpt.w.lowest')}
          onItemClick={(p) => { const code = low!.rows[p.dataIndex]?.[col(low!, 'code')]; if (code) void navigate({ to: `/documents/${String(code)}` }); }} />
        <DataAlt label={t('rpt.w.lowest')} columns={[t('rpt.col.document'), t('rpt.col.title'), t('rpt.col.rate')]} rows={low!.rows.map((r) => [r[1], r[2], r[3]])} />
      </>}
    </WidgetCard>
  </>;
}

function ReviewWidgets({ d, onDrill }: { d: SectionDto; onDrill: (t: DrillTarget) => void }) {
  const { t } = useTranslation();
  const f = useFmt();
  const due = w(d, 'due_per_month'), health = w(d, 'health_by_owner');
  const dueOption = useCallback((th: ChartTheme) => ({
    grid: { left: 36, right: 16, top: 12, bottom: 28 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, data: due!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'bar', barWidth: 18, data: due!.rows.map((r) => ({ value: n(r[1]), itemStyle: { color: r[2] ? C.amber : C.violet, borderRadius: [4, 4, 0, 0] } })) }],
  }), [due, f]);
  return <div className="grid grid-cols-1 2xl:grid-cols-2 gap-4">
    <WidgetCard title={t('rpt.w.duePerMonth')} sub={t('rpt.w.duePerMonthS')} icon={<CalendarClock />} tone="t-violet" testId="rpt-w-due">
      {empty(due) ? <Empty /> : <>
        <Chart option={dueOption} height={260} label={t('rpt.w.duePerMonth')}
          onItemClick={(p) => { const m = String(due!.rows[p.dataIndex]?.[0] ?? ''); onDrill({ section: 'reviews', widget: 'due_per_month', key: m, title: f.monthYear(m) }); }} />
        <DataAlt label={t('rpt.w.duePerMonth')} columns={[t('rpt.col.month'), t('rpt.col.count')]} rows={due!.rows.map((r) => [f.monthYear(String(r[0])), r[1]])} />
      </>}
    </WidgetCard>
    <WidgetCard title={t('rpt.w.health')} sub={t('rpt.w.healthS')} icon={<UsersRound />} tone="t-teal" testId="rpt-w-health">
      {empty(health) ? <Empty /> : <ul className="flex flex-col gap-3">
        {health!.rows.map((r) => (
          <li key={String(r[0])}>
            <button type="button" className="w-full flex items-center gap-3 text-start" onClick={() => onDrill({ section: 'reviews', widget: 'health_by_owner', key: String(r[0]), title: String(r[1]) })}>
              <Avatar name={String(r[1])} seed={String(r[0])} size="sm" />
              <span className="w-40 truncate text-[13px] font-medium">{String(r[1])}</span>
              <span className="flex-1"><StackedBar label={String(r[1])} segments={[{ value: n(r[4]), tone: 'success', label: t('rpt.rev.ok') }, { value: n(r[5]), tone: 'warning', label: t('rpt.rev.soon') },
                { value: n(r[6]), tone: 'danger', label: t('rpt.rev.overdue') }]} /></span>
              <span className="num text-[12px] muted w-10 text-end">{n(r[4]) + n(r[5]) + n(r[6])}</span>
            </button>
          </li>
        ))}
      </ul>}
    </WidgetCard>
  </div>;
}

function ApprovalWidgets({ d, onDrill }: { d: SectionDto; onDrill: (t: DrillTarget) => void }) {
  const { t } = useTranslation();
  const f = useFmt();
  const cyc = w(d, 'cycle_by_month'), sla = w(d, 'sla'), turn = w(d, 'turnaround');
  const target = Number(cyc?.meta?.target ?? 5);
  const cycOption = useCallback((th: ChartTheme) => ({
    grid: { left: 36, right: 16, top: 16, bottom: 28 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, data: cyc!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'line', smooth: true, showSymbol: false, data: cyc!.rows.map((r) => r[1]), lineStyle: { width: 3, color: C.violet }, itemStyle: { color: C.violet },
      areaStyle: { color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: 'rgba(123,63,242,.22)' }, { offset: 1, color: 'rgba(123,63,242,0)' }] } },
      markLine: { silent: true, symbol: 'none', lineStyle: { type: 'dashed', color: C.green }, label: { formatter: t('rpt.w.targetDays', { n: target }), color: th.muted }, data: [{ yAxis: target }] } }],
  }), [cyc, f, t, target]);
  const s = sla?.rows[0];
  return <>
    <div className="grid grid-cols-1 2xl:grid-cols-3 gap-4">
      <WidgetCard className="2xl:col-span-2" title={t('rpt.w.cycle')} sub={t('rpt.w.cycleS')} icon={<Timer />} tone="t-violet" testId="rpt-w-cycle">
        {empty(cyc) ? <Empty /> : <><Chart option={cycOption} height={260} label={t('rpt.w.cycle')} />
          <DataAlt label={t('rpt.w.cycle')} columns={[t('rpt.col.month'), t('rpt.col.days')]} rows={cyc!.rows.map((r) => [f.monthYear(String(r[0])), r[1]])} /></>}
      </WidgetCard>
      <WidgetCard title={t('rpt.w.sla')} sub={t('rpt.w.slaS')} icon={<ClipboardCheck />} tone="t-green" testId="rpt-w-sla">
        {s ? <div className="flex flex-col items-center py-2">
          <Gauge value={n(s[2])} width={220} color={C.green} track="var(--surface-3)" label={t('rpt.w.sla')} caption={`${n(s[2])}%`} textColor="var(--text)" />
          <p className="muted text-[12.5px] mt-2">{t('rpt.w.slaSteps', { n: f.num(n(s[1])) })}</p></div> : <Empty />}
      </WidgetCard>
    </div>
    <WidgetCard title={t('rpt.w.turnaround')} sub={t('rpt.w.turnaroundS')} icon={<UsersRound />} tone="t-navy" testId="rpt-w-turnaround">
      {empty(turn) ? <Empty /> : <ul className="grid grid-cols-1 md:grid-cols-2 gap-x-6 gap-y-3">
        {turn!.rows.map((r) => {
          const days = n(r[4]);
          return <li key={String(r[0])}><button type="button" className="w-full flex items-center gap-3 text-start"
            onClick={() => onDrill({ section: 'approvals', widget: 'turnaround', key: String(r[0]), title: String(r[1]) })}>
            <Avatar name={String(r[1])} seed={String(r[0])} size="sm" />
            <span className="flex-1 min-w-0"><span className="block truncate text-[13px] font-medium">{String(r[1])}</span>
              <span className="block h-1.5 rounded-full mt-1" style={{ background: days > 3 ? C.red : C.green, width: `${Math.min(100, days * 12)}%` }} aria-hidden /></span>
            <span className={`num text-[13px] font-semibold ${days > 3 ? 'c-danger' : ''}`}>{t('rpt.w.days', { n: f.num(days) })}</span>
          </button></li>;
        })}
      </ul>}
    </WidgetCard>
  </>;
}

function ExceptionWidgets({ d, onDrill }: { d: SectionDto; onDrill: (t: DrillTarget) => void }) {
  const { t } = useTranslation();
  const f = useFmt();
  const risk = w(d, 'by_risk'), bub = w(d, 'bubbles'), tr = w(d, 'trend');
  const riskOption = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' }, legend: { bottom: 0, left: th.rtl ? 'right' : 'left', textStyle: { color: th.muted } },
    series: [{ type: 'pie', radius: ['55%', '80%'], center: ['50%', '45%'], label: { show: false },
      data: risk!.rows.map((r) => ({ name: t(`rpt.risk.${String(r[0])}`), value: n(r[1]), itemStyle: { color: RISK_COLOR[String(r[0])] } })) }],
  }), [risk, t]);
  const bubOption = useCallback((th: ChartTheme) => ({
    grid: { left: 40, right: 20, top: 16, bottom: 36 }, tooltip: { formatter: (p: { data: Cell[] }) => `${String(p.data[3])} · ${t('rpt.w.daysLeft', { n: p.data[2] })}` },
    xAxis: { name: t('rpt.risk.i'), nameLocation: 'middle', nameGap: 24, min: 0, max: 6, interval: 1, inverse: th.rtl, axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    yAxis: { name: t('rpt.risk.l'), min: 0, max: 6, interval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'scatter', symbolSize: (x: Cell[]) => Math.max(10, Math.min(48, 8 + Math.sqrt(n(x[2])) * 3)),
      data: bub!.rows.map((r) => ({ value: [n(r[2]), n(r[1]), n(r[3]), String(r[0])], itemStyle: { color: RISK_COLOR[String(r[4])], opacity: 0.75 } })) }],
  }), [bub, t]);
  const trOption = useCallback((th: ChartTheme) => ({
    grid: { left: 36, right: 16, top: 16, bottom: 28 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, data: tr!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'line', smooth: true, data: tr!.rows.map((r) => r[1]), lineStyle: { width: 3, color: C.amber }, itemStyle: { color: C.amber } }],
  }), [tr, f]);
  return <>
    <div className="grid grid-cols-1 2xl:grid-cols-2 gap-4">
      <WidgetCard title={t('rpt.w.byRisk')} icon={<ShieldAlert />} tone="t-red" testId="rpt-w-byrisk">
        {empty(risk) ? <Empty /> : <><Chart option={riskOption} height={260} label={t('rpt.w.byRisk')}
          onItemClick={(p) => { const l = String(risk!.rows[p.dataIndex]?.[0] ?? ''); onDrill({ section: 'exceptions', widget: 'by_risk', key: l, title: t(`rpt.risk.${l}`) }); }} />
          <DataAlt label={t('rpt.w.byRisk')} columns={[t('rpt.col.risk'), t('rpt.col.count')]} rows={risk!.rows.map((r) => [t(`rpt.risk.${String(r[0])}`), r[1]])} /></>}
      </WidgetCard>
      <WidgetCard title={t('rpt.w.bubbles')} sub={t('rpt.w.bubblesS')} icon={<Grid3x3 />} tone="t-amber" testId="rpt-w-bubbles">
        {empty(bub) ? <Empty /> : <><Chart option={bubOption} height={260} label={t('rpt.w.bubbles')}
          onItemClick={(p) => { const code = String((p.data as { value: Cell[] }).value[3]); onDrill({ section: 'exceptions', widget: 'bubbles', key: code, title: code }); }} />
          <DataAlt label={t('rpt.w.bubbles')} columns={[t('rpt.col.code'), t('rpt.risk.l'), t('rpt.risk.i'), t('rpt.col.daysLeft')]} rows={bub!.rows.map((r) => [r[0], r[1], r[2], r[3]])} /></>}
      </WidgetCard>
    </div>
    <WidgetCard title={t('rpt.w.excTrend')} icon={<TrendingUp />} tone="t-amber" testId="rpt-w-exctrend">
      {empty(tr) ? <Empty /> : <><Chart option={trOption} height={240} label={t('rpt.w.excTrend')} />
        <DataAlt label={t('rpt.w.excTrend')} columns={[t('rpt.col.month'), t('rpt.col.count')]} rows={tr!.rows.map((r) => [f.monthYear(String(r[0])), r[1]])} /></>}
    </WidgetCard>
  </>;
}

function CoverageWidgets({ d }: { d: SectionDto }) {
  const { t } = useTranslation();
  const f = useFmt();
  const radar = w(d, 'radar'), tr = w(d, 'trend');
  const target = Number(tr?.meta?.target ?? 85);
  const shape = useMemo(() => {
    if (!radar) return { domains: [] as string[], fws: [] as { short: string; color: string; values: number[] }[] };
    const domains = [...new Set(radar.rows.map((r) => String(r[2])))];
    const fws = [...new Set(radar.rows.map((r) => String(r[0])))].map((short) => ({
      short, color: String(radar.rows.find((r) => r[0] === short)?.[1] ?? C.greenDark),
      values: domains.map((dm) => n(radar.rows.find((r) => r[0] === short && r[2] === dm)?.[3] ?? 0)),
    }));
    return { domains, fws };
  }, [radar]);
  const radarOption = useCallback((th: ChartTheme) => ({
    tooltip: {}, legend: { bottom: 0, textStyle: { color: th.muted } },
    radar: { indicator: shape.domains.map((name) => ({ name, max: 100 })), axisName: { color: th.muted, fontSize: 11 }, splitLine: { lineStyle: { color: th.grid } }, splitArea: { show: false } },
    series: [{ type: 'radar', data: shape.fws.map((x) => ({ name: x.short, value: x.values, lineStyle: { color: x.color }, itemStyle: { color: x.color }, areaStyle: { color: x.color, opacity: 0.12 } })) }],
  }), [shape]);
  const trOption = useCallback((th: ChartTheme) => ({
    grid: { left: 40, right: 16, top: 16, bottom: 28 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, data: tr!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', min: 0, max: 100, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted, formatter: '{value}%' }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'line', smooth: true, data: tr!.rows.map((r) => r[1]), lineStyle: { width: 3, color: C.teal }, itemStyle: { color: C.teal },
      markLine: { silent: true, symbol: 'none', lineStyle: { type: 'dashed', color: C.green }, label: { formatter: t('rpt.trend.target', { n: target }), color: th.muted }, data: [{ yAxis: target }] } }],
  }), [tr, f, t, target]);
  return <>
    <div className="flex justify-end"><Link to={'/coverage' as '/'} className="btn btn-secondary btn-sm" data-testid="rpt-open-coverage"><Grid3x3 className="ic" aria-hidden />{t('rpt.w.openCoverage')}</Link></div>
    <div className="grid grid-cols-1 2xl:grid-cols-2 gap-4">
      <WidgetCard title={t('rpt.w.radar')} sub={t('rpt.w.radarS')} icon={<Radar />} tone="t-teal" testId="rpt-w-radar">
        {shape.domains.length === 0 ? <Empty /> : <><Chart option={radarOption} height={320} label={t('rpt.w.radar')} />
          <DataAlt label={t('rpt.w.radar')} columns={[t('rpt.col.framework'), t('rpt.col.domain'), t('rpt.col.pct')]} rows={radar!.rows.map((r) => [r[0], r[2], r[3]])} /></>}
      </WidgetCard>
      <WidgetCard title={t('rpt.w.covTrend')} icon={<TrendingUp />} tone="t-teal" testId="rpt-w-covtrend">
        {empty(tr) ? <Empty /> : <><Chart option={trOption} height={320} label={t('rpt.w.covTrend')} />
          <DataAlt label={t('rpt.w.covTrend')} columns={[t('rpt.col.month'), t('rpt.col.pct')]} rows={tr!.rows.map((r) => [f.monthYear(String(r[0])), r[1]])} /></>}
      </WidgetCard>
    </div>
  </>;
}

function InventoryWidgets({ d, onDrill }: { d: SectionDto; onDrill: (t: DrillTarget) => void }) {
  const { t } = useTranslation();
  const f = useFmt();
  const byType = w(d, 'by_type'), byCls = w(d, 'by_classification'), langs = w(d, 'languages'), pr = w(d, 'published_retired');
  const typeOption = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' }, legend: { bottom: 0, type: 'scroll', textStyle: { color: th.muted } },
    series: [{ type: 'pie', radius: ['50%', '78%'], center: ['50%', '45%'], label: { show: false }, data: byType!.rows.map((r) => ({ name: String(r[1]), value: n(r[2]) })) }],
  }), [byType]);
  const clsOption = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' }, legend: { bottom: 0, textStyle: { color: th.muted } },
    series: [{ type: 'pie', radius: '72%', center: ['50%', '45%'], label: { show: false },
      data: byCls!.rows.map((r) => ({ name: t(`rpt.cls.${String(r[0])}`), value: n(r[1]), itemStyle: { color: CLASS_COLOR[String(r[0])] } })) }],
  }), [byCls, t]);
  const langOption = useCallback((th: ChartTheme) => ({
    grid: { left: th.rtl ? 16 : 140, right: th.rtl ? 140 : 16, top: 8, bottom: 24 }, tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' } },
    xAxis: { type: 'value', minInterval: 1, inverse: th.rtl, axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    yAxis: { type: 'category', inverse: true, position: th.rtl ? 'right' : 'left', data: langs!.rows.map((r) => t(`rpt.lang.${String(r[0])}`)), axisLabel: { color: th.text } },
    series: [{ type: 'bar', barWidth: 16, data: langs!.rows.map((r, i) => ({ value: n(r[1]), itemStyle: { color: [C.green, C.violet, C.grey][i], borderRadius: 4 } })) }],
  }), [langs, t]);
  const prOption = useCallback((th: ChartTheme) => ({
    grid: { left: 36, right: 16, top: 16, bottom: 44 }, tooltip: { trigger: 'axis' }, legend: { bottom: 0, textStyle: { color: th.muted } },
    xAxis: { type: 'category', inverse: th.rtl, data: pr!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ name: t('rpt.w.published'), type: 'bar', stack: 's', data: pr!.rows.map((r) => r[1]), itemStyle: { color: C.green } },
      { name: t('rpt.w.retired'), type: 'bar', stack: 's', data: pr!.rows.map((r) => -n(r[2])), itemStyle: { color: C.slate } }],
  }), [pr, f, t]);
  return <div className="grid grid-cols-1 xl:grid-cols-2 gap-4">
    <WidgetCard title={t('rpt.w.byType')} icon={<Library />} tone="t-sky" testId="rpt-w-bytype">
      {empty(byType) ? <Empty /> : <><Chart option={typeOption} height={260} label={t('rpt.w.byType')}
        onItemClick={(p) => { const r = byType!.rows[p.dataIndex]; if (r) onDrill({ section: 'inventory', widget: 'by_type', key: String(r[0]), title: String(r[1]) }); }} />
        <DataAlt label={t('rpt.w.byType')} columns={[t('rpt.col.type'), t('rpt.col.count')]} rows={byType!.rows.map((r) => [r[1], r[2]])} /></>}
    </WidgetCard>
    <WidgetCard title={t('rpt.w.byCls')} icon={<ShieldAlert />} tone="t-amber" testId="rpt-w-bycls">
      {empty(byCls) ? <Empty /> : <><Chart option={clsOption} height={260} label={t('rpt.w.byCls')}
        onItemClick={(p) => { const c = String(byCls!.rows[p.dataIndex]?.[0] ?? ''); onDrill({ section: 'inventory', widget: 'by_classification', key: c, title: t(`rpt.cls.${c}`) }); }} />
        <DataAlt label={t('rpt.w.byCls')} columns={[t('rpt.col.classification'), t('rpt.col.count')]} rows={byCls!.rows.map((r) => [t(`rpt.cls.${String(r[0])}`), r[1]])} /></>}
    </WidgetCard>
    <WidgetCard title={t('rpt.w.languages')} icon={<Languages />} tone="t-violet" testId="rpt-w-languages">
      {empty(langs) ? <Empty /> : <><Chart option={langOption} height={170} label={t('rpt.w.languages')} />
        <DataAlt label={t('rpt.w.languages')} columns={[t('rpt.col.bucket'), t('rpt.col.count')]} rows={langs!.rows.map((r) => [t(`rpt.lang.${String(r[0])}`), r[1]])} /></>}
    </WidgetCard>
    <WidgetCard title={t('rpt.w.pubRet')} icon={<ChartColumn />} tone="t-green" testId="rpt-w-pubret">
      {empty(pr) ? <Empty /> : <><Chart option={prOption} height={260} label={t('rpt.w.pubRet')} />
        <DataAlt label={t('rpt.w.pubRet')} columns={[t('rpt.col.month'), t('rpt.w.published'), t('rpt.w.retired')]} rows={pr!.rows.map((r) => [f.monthYear(String(r[0])), r[1], r[2]])} /></>}
    </WidgetCard>
  </div>;
}

function ViolationWidgets({ d }: { d: SectionDto }) {
  const { t } = useTranslation();
  const f = useFmt();
  const cat = w(d, 'by_category'), mon = w(d, 'by_month');
  const catOption = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' }, legend: { bottom: 0, type: 'scroll', textStyle: { color: th.muted } },
    series: [{ type: 'pie', roseType: 'area', radius: ['12%', '75%'], center: ['50%', '45%'], label: { show: false }, data: cat!.rows.map((r) => ({ name: String(r[1]), value: n(r[2]) })) }],
  }), [cat]);
  const monOption = useCallback((th: ChartTheme) => ({
    grid: { left: 36, right: 16, top: 16, bottom: 28 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, data: mon!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'bar', barWidth: 18, data: mon!.rows.map((r) => r[1]), itemStyle: { color: C.pink, borderRadius: [4, 4, 0, 0] } }],
  }), [mon, f]);
  return <>
    <Callout icon={<Info />}><span data-testid="rpt-vio-callout">{t('rpt.w.vioNote')}</span></Callout>
    <div className="grid grid-cols-1 2xl:grid-cols-2 gap-4">
      <WidgetCard title={t('rpt.w.vioCat')} icon={<Siren />} tone="t-red" testId="rpt-w-viocat">
        {empty(cat) ? <Empty /> : <><Chart option={catOption} height={280} label={t('rpt.w.vioCat')} />
          <DataAlt label={t('rpt.w.vioCat')} columns={[t('rpt.col.category'), t('rpt.col.count')]} rows={cat!.rows.map((r) => [r[1], r[2]])} /></>}
      </WidgetCard>
      <WidgetCard title={t('rpt.w.vioMonth')} icon={<ChartColumn />} tone="t-red" testId="rpt-w-viomonth">
        {empty(mon) ? <Empty /> : <><Chart option={monOption} height={280} label={t('rpt.w.vioMonth')} />
          <DataAlt label={t('rpt.w.vioMonth')} columns={[t('rpt.col.month'), t('rpt.col.count')]} rows={mon!.rows.map((r) => [f.monthYear(String(r[0])), r[1]])} /></>}
      </WidgetCard>
    </div>
  </>;
}

function ActivityWidgets({ d }: { d: SectionDto }) {
  const { t, i18n } = useTranslation();
  const f = useFmt();
  const heat = w(d, 'heatmap'), ai = w(d, 'ai_per_month');
  const wd = new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar' : 'en', { weekday: 'short' });
  const dayName = (i: number) => wd.format(new Date(2026, 0, 4 + i)); // 4 Jan 2026 is a Sunday
  const max = heat ? Math.max(1, ...heat.rows.flatMap((r) => r.slice(1).map(n))) : 1;
  const aiOption = useCallback((th: ChartTheme) => ({
    grid: { left: 40, right: 16, top: 16, bottom: 28 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', inverse: th.rtl, data: ai!.rows.map((r) => f.month(String(r[0]))), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
    series: [{ type: 'line', smooth: true, data: ai!.rows.map((r) => r[1]), lineStyle: { width: 3, color: C.blue }, itemStyle: { color: C.blue } }],
  }), [ai, f]);
  return <>
    <WidgetCard title={t('rpt.w.portal')} sub={t('rpt.w.portalS', { tz: String(heat?.meta?.timeZone ?? '') })} icon={<Activity />} tone="t-gold" testId="rpt-w-portal">
      {empty(heat) ? <Empty /> : <>
        <div className="overflow-x-auto" role="table" aria-label={t('rpt.w.portal')}>
          <div className="grid gap-[3px] min-w-[760px]" style={{ gridTemplateColumns: '48px repeat(24, minmax(24px,1fr))' }}>
            <span role="columnheader" />
            {Array.from({ length: 24 }, (_, h) => <span key={h} role="columnheader" className="text-[10px] muted text-center num">{h}</span>)}
            {heat!.rows.map((r) => [
              <span key={`d${String(r[0])}`} role="rowheader" className="text-[11.5px] font-medium">{dayName(n(r[0]))}</span>,
              ...r.slice(1).map((x, h) => <span key={`${String(r[0])}-${h}`} role="cell" className="h-6 rounded-[4px]" title={`${dayName(n(r[0]))} ${h}:00 · ${n(x)}`}
                style={{ background: C.greenDark, opacity: 0.08 + (0.92 * n(x)) / max }} />),
            ])}
          </div>
        </div>
        <DataAlt label={t('rpt.w.portal')} columns={[t('rpt.col.weekday'), ...Array.from({ length: 24 }, (_, h) => String(h))]} rows={heat!.rows.map((r) => [dayName(n(r[0])), ...r.slice(1)])} />
      </>}
    </WidgetCard>
    {ai && <WidgetCard title={t('rpt.w.aiMonth')} icon={<TrendingUp />} tone="t-sky" testId="rpt-w-ai">
      {empty(ai) ? <Empty /> : <Chart option={aiOption} height={240} label={t('rpt.w.aiMonth')} />}
    </WidgetCard>}
  </>;
}

export { WidgetState };
