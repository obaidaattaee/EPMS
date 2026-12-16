import { useCallback, useMemo, useState } from 'react';
import { Link } from '@tanstack/react-router';
import {
  Activity, ArrowDownRight, ArrowUpRight, BadgeCheck, BellRing, Building2, CalendarX, Download, ExternalLink, FileCheck2, FileWarning, Flag, GitPullRequestArrow,
  Landmark, PenLine, PieChart, SearchCheck, Send, ShieldAlert, Sparkles, Stamp, Timer, TrendingUp,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Callout, Card, CardHeader, Chart, Chip, Funnel, Gauge, IconButton, KpiSkeleton, KpiTile, Ring, RiskMatrix, toast, type ChartTheme } from '@epms/ui';
import { useApiErrorToast } from '../../iam/lib';
import { C, DataAlt, DrillDrawer, OTHERS_KEY, PERIODS, RPT_KEY, STATUS_COLOR, WidgetCard, WidgetState, qs, signedDelta, topBars, useExport, useFmt, useReportParams, type DrillTarget } from '../lib';
import type { ActivityItem, AttentionRow, DepartmentBar, FrameworkReadiness, KpiDto, Pipeline, RiskMatrixDto, StatusCount, SummaryDto, TrendSeries } from '../types';

const KPI_ICON: Record<string, { icon: React.ReactNode; tone: 'navy' | 'green' | 'red' | 'amber' | 'violet' | 'sky' }> = {
  published: { icon: <FileCheck2 />, tone: 'navy' }, acks: { icon: <BadgeCheck />, tone: 'green' }, overdue_reviews: { icon: <CalendarX />, tone: 'red' },
  open_exceptions: { icon: <FileWarning />, tone: 'amber' }, approval_days: { icon: <Timer />, tone: 'violet' }, ai_answered: { icon: <Sparkles />, tone: 'sky' },
};
const HERO_COLOR = { attestation: '#71F6BA', reviews: '#C3E7FE', coverage: '#00ED64', sla: '#E4C8FA' } as const;

/** One KPI tile; the whole tile links to its drill target with the period kept. */
export function KpiLink({ k, period, prefix = 'rpt.kpi' }: { k: KpiDto; period: string; prefix?: string }) {
  const { t } = useTranslation();
  const f = useFmt();
  const meta = KPI_ICON[k.key] ?? { icon: <Activity />, tone: 'navy' as const };
  const value = k.value === null ? '—' : k.unit === 'pct' ? f.pct(k.value) : f.num(k.value);
  const sep = k.href.includes('?') ? '&' : '?';
  return (
    <a href={`${k.href}${sep}period=${period}`} className="block rounded-xl focus-visible:outline-2" data-testid={`rpt-kpi-${k.key}`} data-value={k.value ?? ''}>
      <KpiTile label={t(`${prefix}.${k.key}`)} value={value} icon={meta.icon} tone={meta.tone} spark={k.spark.length > 1 ? k.spark : undefined}
        trend={k.trend ? { dir: k.trend.dir, text: signedDelta(k.trend.delta, f.num),
          tone: k.trend.tone === 'neutral' ? undefined : k.trend.tone } : undefined} />
    </a>
  );
}

/**
 * Dashboard (M17 §7.1, RP-01): hero with the compliance index and its four components, six KPIs, trend, status mix, attestation by department,
 * framework readiness, pipeline, risk matrix, live activity and "Needs attention". Every widget loads, fails and retries on its own.
 */
export function DashboardPage() {
  const { t } = useTranslation();
  const f = useFmt();
  const onError = useApiErrorToast();
  const { period, scope, set } = useReportParams('dashboard');
  const [drill, setDrill] = useState<DrillTarget | null>(null);
  const q = qs({ period, scope });
  const key = [...RPT_KEY, 'dash', period, scope ?? ''];
  const summary = useApiQuery<SummaryDto>([...key, 'summary'], `/reports/dashboard/summary${q}`);
  const trend = useApiQuery<TrendSeries>([...key, 'trend'], `/reports/dashboard/trend${q}`);
  const status = useApiQuery<{ items: StatusCount[] }>([...key, 'status'], `/reports/dashboard/status-mix${q}`);
  const depts = useApiQuery<{ byPerson: boolean; items: DepartmentBar[] }>([...key, 'depts'], `/reports/dashboard/departments${q}`);
  const caps = summary.data?.caps;
  const frameworks = useApiQuery<{ items: FrameworkReadiness[] }>([...key, 'fw'], `/reports/dashboard/frameworks${q}`, { enabled: !!caps?.frameworks });
  const pipeline = useApiQuery<Pipeline>([...key, 'pipe'], `/reports/dashboard/pipeline${q}`);
  const risk = useApiQuery<RiskMatrixDto>([...key, 'risk'], `/reports/dashboard/risk-matrix${q}`, { enabled: !!caps?.exceptions });
  const activity = useApiQuery<{ items: ActivityItem[] }>([...key, 'activity'], `/reports/dashboard/activity${q}`, { refetchInterval: 30_000 });
  const attention = useApiQuery<{ items: AttentionRow[] }>([...key, 'attention'], `/reports/dashboard/attention${q}`);
  const exp = useExport();
  const [reminding, setReminding] = useState(false);

  const s = summary.data;
  const scopeTitle = !s ? '' : s.scope.kind === 'team' ? t('rpt.scope.teamTitle', { unit: s.scope.unitName ?? '' })
    : s.scope.kind === 'own' ? t('rpt.scope.ownTitle') : t('rpt.scope.orgTitle', { tenant: s.scope.tenantName });
  const w = s?.weights;

  const remind = async () => {
    setReminding(true);
    try { await api.post(`/reports/dashboard/remind${q}`); toast.success(t('rpt.att.reminded')); } catch (e) { onError(e); } finally { setReminding(false); }
  };

  const trendOption = useCallback((th: ChartTheme) => {
    const d = trend.data!;
    return {
      grid: { left: 40, right: 16, top: 16, bottom: 28 }, tooltip: { trigger: 'axis' },
      xAxis: { type: 'category', data: d.months.map(f.month), inverse: th.rtl, axisLabel: { color: th.muted }, axisLine: { lineStyle: { color: th.grid } } },
      yAxis: { type: 'value', min: (v: { min: number }) => Math.min(50, Math.floor(v.min / 10) * 10), max: 100, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted, formatter: '{value}%' }, splitLine: { lineStyle: { color: th.grid } } },
      series: [
        { name: t('rpt.trend.att'), type: 'line', smooth: true, showSymbol: false, data: d.attestation, lineStyle: { width: 3, color: C.greenDark }, itemStyle: { color: C.greenDark },
          areaStyle: { color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: 'rgba(0,104,74,.25)' }, { offset: 1, color: 'rgba(0,104,74,0)' }] } },
          markLine: { silent: true, symbol: 'none', lineStyle: { type: 'dashed', color: C.green }, label: { formatter: t('rpt.trend.target', { n: d.target }), color: th.muted },
            data: [{ yAxis: d.target }] } },
        { name: t('rpt.trend.cov'), type: 'line', smooth: true, showSymbol: false, data: d.coverage, lineStyle: { width: 2.5, color: C.teal }, itemStyle: { color: C.teal } },
      ],
    };
  }, [trend.data, t, f]);

  const statusOption = useCallback((th: ChartTheme) => {
    const items = status.data!.items.filter((x) => x.count > 0);
    const total = items.reduce((a, x) => a + x.count, 0);
    return {
      tooltip: { trigger: 'item' },
      title: { text: f.num(total), subtext: t('rpt.status.docs'), left: 'center', top: '38%', textStyle: { color: th.text, fontSize: 24, fontWeight: 700 }, subtextStyle: { color: th.muted } },
      series: [{ type: 'pie', radius: ['72%', '92%'], label: { show: false }, data: items.map((x) => ({ name: t(`rpt.st.${x.status}`), value: x.count, itemStyle: { color: STATUS_COLOR[x.status] } })) }],
    };
  }, [status.data, t, f]);

  // FS-M17-9: at most 12 bars; the rest fold into "Others" (a manager's team by person can be hundreds of people).
  // `f` is rebuilt every render; `t` changes with the language, which is all `f.num` depends on.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const deptItems = useMemo(() => (depts.data ? topBars(depts.data.items, 12, (n) => t('rpt.dept.others', { n: f.num(n) })) : []), [depts.data, t]);
  const deptOption = useCallback((th: ChartTheme) => {
    const items = deptItems;
    const bar = (name: string, key: 'completedPct' | 'inProgressPct' | 'overduePct', color: string) =>
      ({ name, type: 'bar', stack: 'a', barWidth: 16, data: items.map((d) => d[key]), itemStyle: { color } });
    return {
      grid: { left: 8, right: 8, top: 8, bottom: 24, containLabel: true }, tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' }, valueFormatter: (v: number) => `${v}%` },
      xAxis: { type: 'value', max: 100, inverse: th.rtl, axisLabel: { color: th.muted, formatter: '{value}%' }, splitLine: { lineStyle: { color: th.grid } } },
      yAxis: { type: 'category', inverse: true, position: th.rtl ? 'right' : 'left', data: items.map((d) => d.label), axisLabel: { color: th.text, width: 140, overflow: 'truncate' }, axisTick: { show: false }, axisLine: { show: false } },
      series: [bar(t('rpt.att.completed'), 'completedPct', C.green), bar(t('rpt.att.inProgress'), 'inProgressPct', C.amber), bar(t('rpt.att.overdue'), 'overduePct', C.red)],
    };
  }, [deptItems, t]);

  const onDept = useCallback((p: { dataIndex: number }) => {
    const d = deptItems[p.dataIndex];
    if (d && d.key !== OTHERS_KEY) setDrill({ section: 'dashboard', widget: 'departments', key: d.key, title: t('rpt.drill.dept', { name: d.label }) });
  }, [deptItems, t]);

  const riskCounts = (r: RiskMatrixDto) => [5, 4, 3, 2, 1].map((l) => [1, 2, 3, 4, 5].map((i) => r.cells.find((c) => c.likelihood === l && c.impact === i)?.count ?? 0));

  return (
    <div className="page" data-testid="rpt-dashboard">
      {/* Hero: compliance index */}
      <section className="hero" data-testid="rpt-hero">
        <div className="flex flex-col 2xl:flex-row gap-6 2xl:items-center">
          <div className="flex items-center gap-6 flex-wrap flex-1">
            {s ? <Gauge value={s.index} label={t('rpt.idx')} caption={t('rpt.idx')} textColor="#fff" /> : <div style={{ width: 230, height: 125 }} />}
            <div className="min-w-0">
              <div className="text-[12.5px] uppercase tracking-wider text-[#00ED64] font-semibold">{t('rpt.idx')}</div>
              <h2 className="text-[22px] font-bold mt-1" data-testid="rpt-scope-title">{scopeTitle}</h2>
              {w && <p className="text-[#A8B3BC] text-[13px] mt-1 max-w-md" data-testid="rpt-formula">{t('rpt.idxNote', { a: w.attestation, r: w.reviews, c: w.coverage, s: w.sla })}</p>}
              {s && s.indexTrend !== null && (
                <div className="flex items-center gap-2 mt-3">
                  <span className="trend up !bg-white/15 !text-[#71F6BA]" data-testid="rpt-index-trend">
                    {s.indexTrend >= 0 ? <ArrowUpRight className="ic" aria-hidden /> : <ArrowDownRight className="ic" aria-hidden />}
                    {`${s.indexTrend > 0 ? '+' : s.indexTrend < 0 ? '−' : ''}${f.num(Math.abs(s.indexTrend))}`}
                  </span>
                  <span className="text-[12.5px] text-[#A8B3BC]">{t('rpt.vsLast')}</span>
                </div>
              )}
            </div>
            <div className="flex sm:flex-col gap-2 no-print ms-auto items-start">
              <div className="seg !bg-white/10 rounded-full p-0.5" role="radiogroup" aria-label={t('rpt.period')} data-testid="rpt-period">
                {PERIODS.map((p) => <button key={p} type="button" role="radio" aria-checked={period === p} className={period === p ? 'on !bg-white !text-[#001E2B]' : '!text-white/80 !border-transparent'}
                  data-period={p} onClick={() => set({ period: p })}>{t(`rpt.p.${p}`)}</button>)}
              </div>
              {s && s.scope.available.length > 1 && (
                <div className="seg !bg-white/10 rounded-full p-0.5" role="radiogroup" aria-label={t('rpt.scope.label')} data-testid="rpt-scope">
                  {s.scope.available.map((k) => <button key={k} type="button" role="radio" aria-checked={s.scope.kind === k}
                    className={s.scope.kind === k ? 'on !bg-white !text-[#001E2B]' : '!text-white/80 !border-transparent'} onClick={() => set({ scope: k })}>{t(`rpt.scope.${k}`)}</button>)}
                </div>
              )}
              <Button variant="on-dark" size="sm" loading={exp.busy} data-testid="rpt-export-pdf" onClick={() => void exp.run('dashboard', 'pdf', { period, scope })}>
                <Download className="ic" aria-hidden />{t('rpt.exportPdf')}</Button>
            </div>
          </div>
          <div className="grid grid-cols-2 md:grid-cols-4 gap-3 2xl:w-[560px]">
            {(s?.hero ?? []).map((h) => (
              <div key={h.key} className="hero-stat" data-testid={`rpt-hero-${h.key}`} data-value={h.value}>
                <div className="flex items-center justify-between"><span className="v num">{f.pct(h.value)}</span>
                  <Ring value={h.value} size={36} stroke={4} color={HERO_COLOR[h.key]} track="rgba(255,255,255,.15)" label={t(`rpt.hs.${h.key}`)}><span /></Ring></div>
                <div className="l">{t(`rpt.hs.${h.key}`)}</div>
              </div>
            ))}
          </div>
        </div>
      </section>

      {/* KPI row */}
      <div className="grid grid-cols-2 xl:grid-cols-3 2xl:grid-cols-6 gap-4 mt-4" data-testid="rpt-kpis">
        {!s ? Array.from({ length: 6 }, (_, i) => <KpiSkeleton key={i} />) : s.kpis.map((k) => <KpiLink key={k.key} k={k} period={period} />)}
      </div>

      {/* Trend + status */}
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4 mt-4">
        <WidgetCard className="xl:col-span-2" title={t('rpt.trend.title')} sub={t('rpt.trend.sub')} icon={<TrendingUp />} testId="rpt-trend"
          actions={<div className="legend hidden sm:flex"><span><i className="dot-s" style={{ background: C.greenDark }} />{t('rpt.trend.att')}</span>
            <span><i className="dot-s" style={{ background: C.teal }} />{t('rpt.trend.cov')}</span><span><i className="dot-s" style={{ background: C.green }} />{t('rpt.trend.target', { n: 90 })}</span></div>}>
          <WidgetState query={trend} empty={(d) => d.attestation.every((x) => x === null) && d.coverage.every((x) => x === null)}>
            {(d) => <><Chart option={trendOption} height={290} label={t('rpt.trend.title')} />
              <DataAlt label={t('rpt.trend.title')} columns={[t('rpt.col.month'), t('rpt.trend.att'), t('rpt.trend.cov')]} rows={d.months.map((m, i) => [f.monthYear(m), d.attestation[i], d.coverage[i]])} /></>}
          </WidgetState>
        </WidgetCard>
        <WidgetCard title={t('rpt.status.title')} sub={t('rpt.status.sub')} icon={<PieChart />} tone="t-sky" testId="rpt-status">
          <WidgetState query={status} empty={(d) => d.items.every((x) => x.count === 0)}>
            {(d) => <>
              <Chart option={statusOption} height={200} label={t('rpt.status.title')} onItemClick={(p) => {
                const st = d.items.filter((x) => x.count > 0)[p.dataIndex];
                if (st) setDrill({ section: 'dashboard', widget: 'status', key: st.status, title: t(`rpt.st.${st.status}`) });
              }} />
              <div className="grid grid-cols-2 gap-x-4 gap-y-2 mt-4">
                {d.items.filter((x) => x.count > 0).map((x) => (
                  <a key={x.status} href={`/documents?status=${x.status}`} className="flex items-center gap-2 text-[12.5px] hover:underline" data-testid={`rpt-status-${x.status}`} data-count={x.count}>
                    <i className="dot-s" style={{ background: STATUS_COLOR[x.status] }} /><span className="muted flex-1 truncate">{t(`rpt.st.${x.status}`)}</span>
                    <span className="font-bold num">{f.num(x.count)}</span></a>
                ))}
              </div>
            </>}
          </WidgetState>
        </WidgetCard>
      </div>

      {/* Departments + frameworks */}
      <div className="grid grid-cols-1 xl:grid-cols-5 gap-4 mt-4">
        <WidgetCard className={caps?.frameworks ? 'xl:col-span-3' : 'xl:col-span-5'} title={depts.data?.byPerson ? t('rpt.dept.titleTeam') : t('rpt.dept.title')} sub={t('rpt.dept.sub')}
          icon={<Building2 />} tone="t-teal" testId="rpt-departments"
          actions={<div className="legend hidden md:flex"><span><i className="dot-s bg-success" />{t('rpt.att.completed')}</span><span><i className="dot-s bg-warning" />{t('rpt.att.inProgress')}</span>
            <span><i className="dot-s bg-danger" />{t('rpt.att.overdue')}</span></div>}>
          <WidgetState query={depts} empty={(d) => d.items.length === 0}>
            {(d) => <>
              <Chart option={deptOption} height={Math.max(160, deptItems.length * 30 + 40)} label={t('rpt.dept.title')} onItemClick={onDept} />
              <div className="flex flex-wrap gap-1 mt-2" aria-label={t('rpt.drill.open')}>
                {deptItems.filter((x) => x.key !== OTHERS_KEY).map((x) => <button key={x.key} type="button" className="chip nodot" data-testid={`rpt-dept-${x.key}`} data-completed={x.completed} data-total={x.total}
                  onClick={() => setDrill({ section: 'dashboard', widget: 'departments', key: x.key, title: t('rpt.drill.dept', { name: x.label }) })}>{x.label}</button>)}
              </div>
              <DataAlt label={t('rpt.dept.title')} columns={[t('rpt.col.department'), t('rpt.att.completed'), t('rpt.att.inProgress'), t('rpt.att.overdue')]}
                rows={d.items.map((x) => [x.label, x.completed, x.inProgress, x.overdue])} />
            </>}
          </WidgetState>
        </WidgetCard>
        {caps?.frameworks && (
          <WidgetCard className="xl:col-span-2" title={t('rpt.fw.title')} sub={t('rpt.fw.sub')} icon={<Landmark />} tone="t-gold" testId="rpt-frameworks"
            actions={<Link to={'/frameworks' as '/'} className="btn btn-ghost btn-sm">{t('rpt.viewAll')}</Link>}>
            <WidgetState query={frameworks} empty={(d) => d.items.length === 0}>
              {(d) => <div className="flex flex-col gap-3">
                {d.items.map((fw) => (
                  <Link key={fw.id} to={`/frameworks/${fw.id}` as '/'} className="flex items-center gap-4 p-3 rounded-2xl border border-[var(--border)] hover:border-[var(--brand)]">
                    <Ring value={fw.pct} size={62} stroke={7} color={fw.color} label={fw.name} />
                    <div className="flex-1 min-w-0">
                      {/* FS-M17-10: data names may be Latin inside the Arabic UI; dir="auto" truncates them at their end, not their start. */}
                      <div className="font-semibold text-[13.5px] truncate" dir="auto" title={fw.name}>{fw.name}</div>
                      <div className="text-[12px] muted">{t('rpt.fw.mapped', { a: f.num(fw.mapped), b: f.num(fw.controls) })}</div>
                      <div className="flex gap-1 mt-2" aria-hidden>{fw.domains.map((dm) => <div key={dm.name} className="flex-1 h-1.5 rounded-full" title={`${dm.name} ${dm.pct}%`}
                        style={{ background: fw.color, opacity: 0.2 + (0.8 * dm.pct) / 100 }} />)}</div>
                    </div>
                    <Chip tone={fw.gaps > 5 ? 'amber' : 'green'} dot={false}>{t('rpt.fw.gaps', { n: f.num(fw.gaps) })}</Chip>
                  </Link>
                ))}
              </div>}
            </WidgetState>
          </WidgetCard>
        )}
      </div>

      {/* Pipeline / risk / activity */}
      <div className="grid grid-cols-1 lg:grid-cols-2 2xl:grid-cols-3 gap-4 mt-4">
        <WidgetCard title={t('rpt.pipe.title')} sub={t('rpt.pipe.sub')} icon={<GitPullRequestArrow />} tone="t-violet" testId="rpt-pipeline">
          <WidgetState query={pipeline}>
            {(p) => <>
              {p.sodDisabled && <Callout className="mb-3" icon={<ShieldAlert />}>{t('rpt.sodOff', { n: f.num(p.selfApproved) })}</Callout>}
              <Funnel label={t('rpt.pipe.title')} stages={[
                { key: 'draft', label: t('rpt.st.draft'), count: p.draft, color: C.slate, icon: <PenLine />, href: '/documents?status=draft' },
                { key: 'in_review', label: t('rpt.st.in_review'), count: p.inReview, color: C.amber, icon: <SearchCheck />, href: '/documents?status=in_review' },
                { key: 'approved', label: t('rpt.st.approved'), count: p.approved, color: C.blue, icon: <Stamp />, href: '/documents?status=approved' },
                { key: 'published', label: t('rpt.st.published'), count: p.published, color: C.green, icon: <Send />, href: '/documents?status=published' },
              ]} />
              <div className="grid grid-cols-3 gap-2 mt-5 text-center">
                <div className="p-2.5 rounded-xl bg-[var(--surface-2)]"><div className="font-bold text-[18px] num">{p.avgDaysToApprove === null ? '—' : f.num(p.avgDaysToApprove)}</div><div className="text-[11px] muted">{t('rpt.pipe.avgDays')}</div></div>
                <div className="p-2.5 rounded-xl bg-[var(--surface-2)]"><div className="font-bold text-[18px] num c-success">{f.pct(p.stepsWithinSlaPct)}</div><div className="text-[11px] muted">{t('rpt.pipe.sla')}</div></div>
                <div className="p-2.5 rounded-xl bg-[var(--surface-2)]"><div className="font-bold text-[18px] num c-warning">{f.num(p.fastTrackInFlight)}</div><div className="text-[11px] muted">{t('rpt.pipe.fast')}</div></div>
              </div>
            </>}
          </WidgetState>
        </WidgetCard>
        {caps?.exceptions && (
          <WidgetCard title={t('rpt.risk.title')} sub={t('rpt.risk.sub')} icon={<ShieldAlert />} tone="t-red" testId="rpt-risk"
            actions={<Link to={'/exceptions' as '/'} className="btn btn-ghost btn-sm">{t('rpt.viewAll')}</Link>}>
            <WidgetState query={risk}>{(r) => <RiskMatrix counts={riskCounts(r)} likelihoodLabel={t('rpt.risk.l')} impactLabel={t('rpt.risk.i')} />}</WidgetState>
          </WidgetCard>
        )}
        <WidgetCard className="lg:col-span-2 2xl:col-span-1" title={<span className="flex items-center gap-2">{t('rpt.live.title')}<span className="dot-s bg-success pulse" aria-hidden /></span>}
          sub={t('rpt.live.sub')} icon={<Activity />} tone="t-green" testId="rpt-activity">
          <WidgetState query={activity} empty={(d) => d.items.length === 0}>
            {(d) => <ul className="flex flex-col" aria-live="polite">
              {d.items.slice(0, 8).map((a) => (
                <li key={a.id} className="flex items-start gap-3 py-2.5 border-b border-[var(--border)] last:border-0">
                  {a.actor ? <Avatar name={a.actor.name} seed={a.actor.id} size="sm" /> : <span className="avatar sm" style={{ background: 'var(--surface-3)', color: 'var(--text-2)' }} aria-hidden>{'·'}</span>}
                  <div className="flex-1 min-w-0 text-[13px] leading-snug">
                    {a.actor && <span className="font-semibold">{a.actor.name} </span>}
                    <span className="text-2">{t(`rpt.verb.${a.verb}`, { defaultValue: a.verb })}</span>{a.label && <span className="font-medium"> {a.label}</span>}
                    <div className="text-[11.5px] muted mt-0.5">{f.rel(a.at)}</div>
                  </div>
                  <span className={`tile sm ${a.tone}`} aria-hidden><span className="ic"><Activity /></span></span>
                </li>
              ))}
            </ul>}
          </WidgetState>
        </WidgetCard>
      </div>

      {/* Needs attention */}
      <Card className="mt-4" data-testid="rpt-attention">
        <CardHeader icon={<Flag />} tone="t-red" title={t('rpt.att.title')} count={attention.data ? `· ${f.num(attention.data.items.length)}` : undefined} subtitle={t('rpt.att.sub')}
          actions={caps?.remind && (attention.data?.items.length ?? 0) > 0 ? <Button size="sm" loading={reminding} onClick={() => void remind()} data-testid="rpt-remind-all">
            <BellRing className="ic" aria-hidden />{t('rpt.att.remindAll')}</Button> : undefined} />
        <WidgetState query={attention} empty={(d) => d.items.length === 0}>
          {(d) => <div className="tbl-wrap"><table className="tbl">
            <thead><tr><th scope="col">{t('rpt.col.document')}</th><th scope="col">{t('rpt.col.issue')}</th><th scope="col" className="hidden md:table-cell">{t('rpt.col.owner')}</th>
              <th scope="col" className="hidden lg:table-cell">{t('rpt.col.department')}</th><th scope="col">{t('rpt.col.due')}</th><th scope="col"><span className="sr-only">{t('rpt.col.actions')}</span></th></tr></thead>
            <tbody>{d.items.map((r) => (
              <tr key={`${r.issue}:${r.documentId}`} data-testid="rpt-attention-row" data-issue={r.issue}>
                <td><div className="strong truncate max-w-[280px]">{r.title}</div><div className="id ltr">{r.code}</div></td>
                <td><Chip tone={r.issue === 'review_overdue' ? 'red' : r.issue === 'attestation_below_70' ? 'amber' : 'violet'}>{t(`rpt.issue.${r.issue}`)}{r.rate !== null && <span className="num"> · {f.pct(r.rate)}</span>}</Chip></td>
                <td className="hidden md:table-cell">{r.owner && <div className="flex items-center gap-2"><Avatar name={r.owner.name} seed={r.owner.id} size="sm" /><span>{r.owner.name}</span></div>}</td>
                <td className="hidden lg:table-cell">{r.department}</td>
                <td>{r.due ? <span className="flag"><Flag className="ic" aria-hidden /><span>{f.date(r.due)}</span></span> : '—'}</td>
                <td><div className="actions">
                  {r.code && <Link className="icon-btn" to={`/documents/${r.code}` as '/'} aria-label={t('rpt.open')}><ExternalLink className="ic" aria-hidden /></Link>}
                  {caps?.remind && <IconButton label={t('rpt.remind')} onClick={() => void remind()}><BellRing /></IconButton>}
                </div></td>
              </tr>
            ))}</tbody>
          </table></div>}
        </WidgetState>
      </Card>

      <DrillDrawer target={drill} onClose={() => setDrill(null)} period={period} scope={scope} />
    </div>
  );
}
