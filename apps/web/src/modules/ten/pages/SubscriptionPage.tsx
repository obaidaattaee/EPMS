import { useCallback } from 'react';
import { CircleCheck, Database, Files, Info, Sparkles, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Callout, Card, CardHeader, Chart, ScreenState, cn, type ChartTheme } from '@epms/ui';
import { Page } from '../../../pages/system';
import { gb, quotaLevel, TEN_KEY } from '../lib';
import type { Quota, QuotaKind, Subscription } from '../types';

const ICONS: Record<QuotaKind, { icon: typeof Users; tone: string }> = {
  users: { icon: Users, tone: 't-navy' }, storage: { icon: Database, tone: 't-teal' }, ai_tokens: { icon: Sparkles, tone: 't-violet' }, documents: { icon: Files, tone: 't-gold' },
};
const ORDER: QuotaKind[] = ['users', 'storage', 'ai_tokens', 'documents'];

function useNum() {
  const { i18n } = useTranslation();
  const locale = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en';
  return {
    num: (n: number) => new Intl.NumberFormat(locale, { maximumFractionDigits: 1 }).format(n),
    compact: (n: number) => new Intl.NumberFormat(locale, { notation: 'compact', maximumFractionDigits: 1 }).format(n),
    date: (iso: string) => new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(new Date(iso)),
    month: (ym: string) => new Intl.DateTimeFormat(locale, { month: 'short' }).format(new Date(`${ym}-01T00:00:00Z`)),
  };
}

/** One quota tile: used / limit, % in warning (≥ 80) or danger (≥ 100) colour, a thick bar with 0/80/100 % ticks. */
export function QuotaCard({ q }: { q: Quota }) {
  const { t } = useTranslation();
  const f = useNum();
  const { icon: Icon, tone } = ICONS[q.kind];
  const level = quotaLevel(q.pct);
  const value = (n: number) => (q.kind === 'storage' ? t('ten.sub.gb', { n: f.num(gb(n)) }) : q.kind === 'ai_tokens' ? f.compact(n) : f.num(n));
  return (
    <Card className="p-5" data-testid="ten-quota" data-kind={q.kind} data-level={level}>
      <div className="flex items-center gap-3">
        <span className={cn('tile', tone)} aria-hidden><Icon className="ic" /></span>
        <div className="flex-1 min-w-0">
          <div className="font-semibold">{t(`ten.q.${q.kind}`)}</div>
          <div className="text-[12px] muted num">{q.limit === null ? t('ten.sub.usedUnlimited', { used: value(q.used) }) : `${value(q.used)} / ${value(q.limit)}`}</div>
        </div>
        <span className={cn('text-[20px] font-bold num', level === 'blocked' ? 'c-danger' : level === 'warn' ? 'c-warning' : '')}>{q.limit === null ? '—' : `${Math.round(q.pct)}%`}</span>
      </div>
      <div className="bar thick mt-4" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.min(100, Math.round(q.pct))} aria-label={t(`ten.q.${q.kind}`)}>
        <span style={{ width: `${Math.min(100, q.pct)}%`, background: level === 'blocked' ? 'var(--danger)' : level === 'warn' ? 'var(--warning)' : 'var(--brand)' }} />
      </div>
      <div className="flex justify-between text-[10.5px] muted mt-1" aria-hidden><span>0</span><span>80%</span><span>100%</span></div>
      <div className={cn('text-[12px] mt-2', level === 'ok' ? 'muted' : level === 'warn' ? 'c-warning font-semibold' : 'c-danger font-semibold')} data-testid="ten-quota-line">
        {t(level === 'blocked' ? 'ten.sub.blocked' : level === 'warn' ? 'ten.sub.warn80' : 'ten.sub.ok')}
      </div>
    </Card>
  );
}

/** Subscription & usage (M19 §7.2 g): plan, included features, quotas with 80/100 % states, 12-month trend. */
export function SubscriptionPage() {
  const { t, i18n } = useTranslation();
  const f = useNum();
  const ar = i18n.language === 'ar';
  const q = useApiQuery<Subscription>([...TEN_KEY, 'subscription'], '/tenant/subscription');
  const trend = useCallback((th: ChartTheme) => {
    const items = q.data?.trend ?? [];
    return {
      grid: { left: 8, right: 8, top: 32, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis' }, legend: { top: 0 },
      xAxis: { type: 'category', inverse: th.rtl, data: items.map((m) => f.month(m.month)), axisLabel: { color: th.muted } },
      yAxis: [
        { type: 'value', name: t('ten.sub.activeUsers'), position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
        { type: 'value', name: t('ten.sub.storageGb'), position: th.rtl ? 'left' : 'right', splitLine: { show: false }, axisLabel: { color: th.muted } },
      ],
      series: [
        { name: t('ten.sub.activeUsers'), type: 'line', smooth: true, showSymbol: false, data: items.map((m) => m.activeUsers), lineStyle: { width: 2.5, color: '#00684A' }, itemStyle: { color: '#00684A' } },
        { name: t('ten.sub.storageGb'), type: 'line', yAxisIndex: 1, smooth: true, showSymbol: false, data: items.map((m) => Math.round(gb(m.storageBytes) * 10) / 10), lineStyle: { width: 2.5, color: '#016BF8' }, itemStyle: { color: '#016BF8' } },
      ],
    };
  }, [q.data, t, f]);

  if (q.isPending) return <Page title={t('nav.subscription')}><Card><ScreenState kind="loading" /></Card></Page>;
  if (q.error || !q.data) return <Page title={t('nav.subscription')}><Card><ScreenState kind="error" traceId={q.error?.traceId} onRetry={() => void q.refetch()} /></Card></Page>;
  const s = q.data;
  const quotas = ORDER.map((k) => s.quotas.find((x) => x.kind === k)).filter((x): x is Quota => !!x);
  const on = s.features.filter((x) => x.enabled);
  return (
    <Page title={t('nav.subscription')} subtitle={t('ten.sub.sub')}>
      <div className="grid grid-cols-1 lg:grid-cols-3 gap-4" data-testid="ten-subscription">
        <section className="hero lg:row-span-2" data-testid="ten-plan">
          <div className="text-[12px] uppercase tracking-wider text-[#00ED64] font-semibold">{t('ten.sub.current')}</div>
          <div className="text-[30px] font-bold mt-1">{ar && s.plan.nameAr ? s.plan.nameAr : s.plan.nameEn}</div>
          <div className="text-[#A8B3BC] text-[13px]">{t('ten.sub.planLine', { edition: t(`ten.ed.${s.edition}`), region: t(`ten.region.${s.region}`, { defaultValue: s.region.toUpperCase() }) })}</div>
          <ul className="flex flex-col gap-2 mt-5">
            {on.length === 0 ? <li className="text-[13px] text-[#A8B3BC]">{t('ten.sub.noExtras')}</li>
              : on.map((x) => <li key={x.key} className="flex items-center gap-2 text-[13px]"><CircleCheck className="ic c-gold" aria-hidden /><span>{t(`op.feat.${x.key}`, { defaultValue: x.key })}</span></li>)}
          </ul>
          <div className="mt-6 pt-4 border-t border-white/10 text-[12.5px] text-[#A8B3BC] flex flex-col gap-1">
            <span data-testid="ten-region">{t('ten.sub.regionFixed', { region: t(`ten.regionLong.${s.region}`, { defaultValue: s.region.toUpperCase() }) })}</span>
            {s.renewsAt && <span>{t('ten.sub.renews', { date: f.date(s.renewsAt) })}</span>}
          </div>
        </section>
        {quotas.map((x) => <QuotaCard key={x.kind} q={x} />)}
      </div>
      <Card className="mt-4">
        <CardHeader title={t('ten.sub.trend')} />
        <div className="p-4">{s.trend.length ? <Chart option={trend} height={240} label={t('ten.sub.trend')} /> : <ScreenState kind="empty" title={t('ten.sub.noTrend')} />}</div>
      </Card>
      <Callout className="mt-4 text-[12.5px]" icon={<Info className="c-info" />}>{t('ten.sub.ten05')}</Callout>
    </Page>
  );
}
