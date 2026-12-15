import { useCallback } from 'react';
import { Activity, AlertTriangle, Wrench, XCircle } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Card, CardHeader, Chart, Chip, Timeline, type ChartTheme } from '@epms/ui';
import { useFormat } from '../lib/format';
import { useQuery } from '../lib/query';
import type { Health } from '../lib/types';
import { Loaded, PageWrap } from './common';

const BANNER = {
  operational: { tone: 'green', bg: 'var(--feature)', dot: 'var(--success)' },
  degraded: { tone: 'amber', bg: 'var(--warning-soft)', dot: 'var(--warning)' },
  outage: { tone: 'red', bg: 'var(--danger-soft)', dot: 'var(--danger)' },
} as const;

/** Platform health (§7.1 f): banner, 90 daily bars per service, API/Search p95 against the 500 ms SLO, recent incidents. */
export function HealthPage() {
  const q = useQuery<Health>('/health', { refetchMs: 30_000 });
  return <PageWrap testId="op-health"><Loaded q={q}>{(h) => <HealthView h={h} />}</Loaded></PageWrap>;
}

function HealthView({ h }: { h: Health }) {
  const { t } = useTranslation();
  const f = useFormat();
  const b = BANNER[h.status];
  const latency = useCallback((th: ChartTheme) => ({
    grid: { left: 8, right: 8, top: 24, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis', valueFormatter: (v: number) => `${v} ms` },
    legend: { top: 0, [th.rtl ? 'left' : 'right']: 0 },
    xAxis: { type: 'category', inverse: th.rtl, boundaryGap: false, data: h.latency.map((x) => new Date(x.hour).getUTCHours().toString().padStart(2, '0')), axisLabel: { color: th.muted } },
    yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
    series: [
      { name: t('op.health.api'), type: 'line', smooth: true, showSymbol: false, data: h.latency.map((x) => x.api), lineStyle: { width: 2.5, color: '#00684A' }, itemStyle: { color: '#00684A' },
        markLine: { silent: true, symbol: 'none', lineStyle: { type: 'dashed', color: '#DB3030' }, label: { formatter: t('op.health.slo', { n: h.sloMs }), color: th.muted }, data: [{ yAxis: h.sloMs }] } },
      { name: t('op.health.search'), type: 'line', smooth: true, showSymbol: false, data: h.latency.map((x) => x.search), lineStyle: { width: 2.5, color: '#016BF8' }, itemStyle: { color: '#016BF8' } },
    ],
  }), [h, t]);
  return (
    <>
      <section className="card p-5 flex items-center gap-4 flex-wrap" style={{ background: b.bg }} data-testid="op-health-banner" data-status={h.status} role="status">
        <span className="w-4 h-4 rounded-full pulse" style={{ background: b.dot }} aria-hidden />
        <div className="flex-1 min-w-0">
          <div className="font-bold text-[18px]">{t(`op.health.status.${h.status}`)}</div>
          <div className="text-[13px] muted">{t('op.health.regions', { regions: h.regions.map((r) => t(`op.region.${r}`, { defaultValue: r.toUpperCase() })).join(' · '), time: f.dateTime(h.checkedAt) })}</div>
        </div>
        <Chip tone={b.tone}>{t('op.health.uptime90', { pct: f.pct(h.uptime90d) })}</Chip>
      </section>
      <Card className="mt-4">
        <CardHeader icon={<Activity />} tone="t-green" title={t('op.health.services')} subtitle={t('op.health.servicesD')}
          actions={<div className="legend"><span><i className="dot-s" style={{ background: 'var(--success)' }} />{t('op.health.up')}</span><span><i className="dot-s" style={{ background: 'var(--warning)' }} />{t('op.health.degraded')}</span><span><i className="dot-s" style={{ background: 'var(--danger)' }} />{t('op.health.down')}</span></div>} />
        <div className="card-b flex flex-col gap-4">
          {h.services.map((s) => (
            <div key={s.key} data-testid="op-service" data-service={s.key} data-status={s.status}>
              <div className="flex justify-between text-[13px] mb-1.5 gap-2">
                <span className="font-semibold">{t(`op.svc.${s.key}`, { defaultValue: s.key })}</span>
                <span><span className="muted">{t('op.health.p95', { n: f.num(s.p95Ms) })} · </span><b className={s.uptimePct >= 99.9 ? 'c-success' : 'c-warning'}>{f.pct(s.uptimePct)}</b></span>
              </div>
              <div className="uptime" role="img" aria-label={t('op.health.barsLabel', { name: t(`op.svc.${s.key}`, { defaultValue: s.key }), pct: f.pct(s.uptimePct) })}>
                {s.days.map((d) => <i key={d.day} className={d.status === 'degraded' ? 'w' : d.status === 'down' ? 'd' : undefined} title={`${f.date(d.day)} · ${t(`op.health.${d.status === 'up' ? 'up' : d.status}`)}`} />)}
              </div>
            </div>
          ))}
        </div>
      </Card>
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4 mt-4">
        <Card className="xl:col-span-2"><CardHeader title={t('op.health.latency')} /><div className="p-4"><Chart option={latency} height={240} label={t('op.health.latency')} /></div></Card>
        <Card>
          <CardHeader title={t('op.health.incidents')} />
          <div className="card-b" data-testid="op-incidents">
            {h.incidents.length === 0 ? <p className="muted text-[13px]">{t('op.health.noIncidents')}</p> : (
              <Timeline items={h.incidents.map((i) => ({
                icon: i.severity === 'outage' ? <XCircle className="ic" /> : i.service === 'search' ? <Wrench className="ic" /> : <AlertTriangle className="ic" />,
                tone: i.severity === 'outage' ? 't-red' : 't-amber',
                title: f.ar && i.titleAr ? i.titleAr : i.titleEn,
                meta: t('op.health.incidentMeta', { date: f.date(i.startedAt), minutes: f.num(i.durationMinutes) }),
              }))} />
            )}
          </div>
        </Card>
      </div>
    </>
  );
}
