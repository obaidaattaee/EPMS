import { useCallback, useEffect, useState } from 'react';
import { Building2, Download, Plus, Search } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Card, CardHeader, Chart, ScreenState, type ChartTheme } from '@epms/ui';
import { api } from '../lib/api';
import { useFormat, planName, tenantName } from '../lib/format';
import { Link, navigate } from '../lib/router';
import { useQuery } from '../lib/query';
import { P, useOperator } from '../lib/session';
import type { Paged, Stats, TenantRow } from '../lib/types';
import { Loaded, StatusChip } from './common';

const REGION_COLORS = ['#00684A', '#00A35C', '#00869B', '#7B3FF2'];
const EDITION_COLORS: Record<string, string> = { shared: '#00684A', dedicated: '#7B3FF2', onprem: '#00A35C' };

/** Tenants (§7.1 a): metadata and usage only, never tenant content (SDC-01). */
export function TenantsPage() {
  const { t } = useTranslation();
  const f = useFormat();
  const { can } = useOperator();
  const stats = useQuery<Stats>('/stats');
  const [q, setQ] = useState('');
  const [debounced, setDebounced] = useState('');
  useEffect(() => { const h = setTimeout(() => setDebounced(q.trim()), 250); return () => clearTimeout(h); }, [q]);
  const list = useQuery<Paged<TenantRow>>(`/tenants?limit=50${debounced ? `&q=${encodeURIComponent(debounced)}` : ''}`);
  const [more, setMore] = useState<TenantRow[]>([]);
  const [cursor, setCursor] = useState<string | null>(null);
  useEffect(() => { setMore([]); setCursor(list.data?.nextCursor ?? null); }, [list.data]);
  const loadMore = async () => {
    if (!cursor) return;
    const page = await api.get<Paged<TenantRow>>(`/tenants?limit=50&cursor=${encodeURIComponent(cursor)}${debounced ? `&q=${encodeURIComponent(debounced)}` : ''}`);
    setMore((m) => [...m, ...page.items]);
    setCursor(page.nextCursor);
  };
  const rows = [...(list.data?.items ?? []), ...more];
  const total = list.data?.total ?? rows.length;

  const regionOption = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' },
    legend: { orient: 'vertical', [th.rtl ? 'left' : 'right']: 0, top: 'middle' },
    series: [{ type: 'pie', radius: ['55%', '80%'], center: [th.rtl ? '62%' : '38%', '50%'], label: { show: false },
      data: (stats.data?.usersByRegion ?? []).map((r, i) => ({ name: t(`op.region.${r.region}`, { defaultValue: r.region.toUpperCase() }), value: r.users, itemStyle: { color: REGION_COLORS[i % REGION_COLORS.length] } })) }],
  }), [stats.data, t]);
  const editionOption = useCallback((th: ChartTheme) => {
    const items = stats.data?.tenantsByEdition ?? [];
    return {
      grid: { left: 8, right: 8, top: 16, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' } },
      xAxis: { type: 'category', inverse: th.rtl, data: items.map((e) => t(`op.ed.${e.edition}`)), axisTick: { show: false }, axisLabel: { color: th.muted } },
      yAxis: { type: 'value', minInterval: 1, position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
      series: [{ type: 'bar', barWidth: 36, data: items.map((e) => ({ value: e.tenants, itemStyle: { color: EDITION_COLORS[e.edition] ?? '#00684A', borderRadius: [8, 8, 0, 0] } })) }],
    };
  }, [stats.data, t]);
  const growthOption = useCallback((th: ChartTheme) => {
    const items = stats.data?.platformUsers ?? [];
    return {
      grid: { left: 8, right: 8, top: 16, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis' },
      xAxis: { type: 'category', inverse: th.rtl, boundaryGap: false, data: items.map((m) => f.month(m.month)), axisLabel: { color: th.muted } },
      yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted, formatter: (v: number) => f.compact(v) } },
      series: [{ type: 'line', smooth: true, showSymbol: false, data: items.map((m) => m.users), lineStyle: { width: 3, color: '#00A35C' }, itemStyle: { color: '#00A35C' },
        areaStyle: { color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: 'rgba(0,163,92,.3)' }, { offset: 1, color: 'rgba(0,163,92,0)' }] } } }],
    };
  }, [stats.data, f]);

  const s = stats.data;
  const heroStats = [
    { l: 'op.hero.tenants', v: s ? f.num(s.tenants) : '—' },
    { l: 'op.hero.users', v: s ? f.num(s.users) : '—' },
    { l: 'op.hero.uptime', v: s ? f.pct(s.uptime30d) : '—' },
    { l: 'op.hero.ai', v: s ? f.compact(s.aiTokensMonth) : '—' },
  ];

  return (
    <div className="page" data-testid="op-tenants">
      <section className="hero fade-in">
        <div className="flex flex-col lg:flex-row gap-6 lg:items-center">
          <div className="flex-1">
            <div className="text-[12px] uppercase tracking-wider text-[#00ED64] font-semibold">{t('op.hero.eyebrow')}</div>
            <h2 className="text-[26px] font-bold">{t('op.hero.title')}</h2>
            <p className="text-[#A8B3BC] text-[13px]">{t('op.hero.sub')}</p>
          </div>
          <div className="grid grid-cols-2 md:grid-cols-4 gap-3 flex-1" data-testid="op-hero-stats">
            {heroStats.map((x) => <div key={x.l} className="hero-stat"><div className="v num">{x.v}</div><div className="l">{t(x.l)}</div></div>)}
          </div>
        </div>
      </section>
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4 mt-4">
        {([['op.chart.region', regionOption], ['op.chart.edition', editionOption], ['op.chart.growth', growthOption]] as const).map(([key, option]) => (
          <Card key={key}>
            <CardHeader title={t(key)} />
            <div className="p-4">{stats.data ? <Chart option={option} height={220} label={t(key)} /> : stats.error ? <ScreenState kind="error" onRetry={stats.refetch} traceId={stats.error.traceId} /> : <ScreenState kind="loading" />}</div>
          </Card>
        ))}
      </div>
      <Card className="mt-4">
        <CardHeader icon={<Building2 />} tone="t-gold" title={t('nav.tenants')} count={total} subtitle={t('op.tenants.sub')} />
        <div className="toolbar">
          <label className="search-box"><Search className="ic" aria-hidden /><input value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('op.tenants.search')} aria-label={t('op.tenants.search')} data-testid="op-tenant-search" /></label>
          <div className="flex-1" />
          <a className="btn btn-secondary btn-sm" href="/api/v1/operator/tenants?format=csv" download data-testid="op-usage-csv"><Download className="ic" aria-hidden />{t('op.tenants.csv')}</a>
          {can(P.tenantsManage) && <Link to="/tenants/new" className="btn btn-primary btn-sm" data-testid="op-new-tenant"><Plus className="ic" aria-hidden />{t('op.tenants.new')}</Link>}
        </div>
        <Loaded q={list} card={false}>
          {() => rows.length === 0 ? <ScreenState kind="empty" title={t('op.tenants.empty')} description={debounced ? t('op.tenants.emptySearch') : undefined} /> : (
            <div className="tbl-wrap">
              <table className="tbl">
                <caption className="sr-only">{t('nav.tenants')}</caption>
                <thead><tr>
                  <th scope="col">{t('op.col.tenant')}</th><th scope="col">{t('op.col.region')}</th><th scope="col" className="hidden md:table-cell">{t('op.col.edition')}</th>
                  <th scope="col" className="hidden md:table-cell">{t('op.col.plan')}</th><th scope="col">{t('op.col.users')}</th><th scope="col" className="hidden lg:table-cell">{t('op.col.storage')}</th>
                  <th scope="col" className="hidden lg:table-cell">{t('op.col.health')}</th><th scope="col">{t('op.col.status')}</th>
                </tr></thead>
                <tbody>
                  {rows.map((r) => (
                    <tr key={r.id} className="cursor-pointer" onClick={() => navigate(`/tenants/${r.id}`)} data-testid="op-tenant-row" data-slug={r.slug}>
                      <td>
                        <div className="flex items-center gap-3">
                          <span className="tile sm t-navy font-bold text-[12px]" aria-hidden>{tenantName(r, f.ar).slice(0, 1)}</span>
                          <div className="min-w-0">
                            <Link to={`/tenants/${r.id}`} className="strong truncate block" onClick={(e) => e.stopPropagation()}>{tenantName(r, f.ar)}</Link>
                            <div className="text-[11.5px] muted"><span className="ltr">{r.host}</span></div>
                          </div>
                        </div>
                      </td>
                      <td><span className="tag">{t(`op.region.${r.region}`, { defaultValue: r.region.toUpperCase() })}</span></td>
                      <td className="hidden md:table-cell">{t(`op.ed.${r.edition}`)}</td>
                      <td className="hidden md:table-cell">{planName({ nameEn: r.planNameEn, nameAr: r.planNameAr }, f.ar)}</td>
                      <td className="num">{f.num(r.activeUsers)}</td>
                      <td className="hidden lg:table-cell num">{t('op.gb', { n: f.gb(r.storageBytes) })}</td>
                      <td className="hidden lg:table-cell">{r.health ? <span className="text-[12.5px] font-semibold c-success">{f.pct(r.health, 1)}</span> : <span className="muted">—</span>}</td>
                      <td><StatusChip status={r.status} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
              {cursor && <div className="p-3 text-center"><button type="button" className="btn btn-ghost btn-sm" onClick={() => void loadMore()}>{t('op.loadMore')}</button></div>}
            </div>
          )}
        </Loaded>
      </Card>
    </div>
  );
}
