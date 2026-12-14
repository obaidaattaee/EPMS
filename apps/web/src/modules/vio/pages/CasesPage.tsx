import { useCallback, useMemo, useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { FolderOpen, Gavel, Inbox, Lock, PieChart, Search, Siren, Timer, User, VenetianMask } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Card, CardHeader, Chart, Chip, Input, KpiSkeleton, KpiTile, ScreenState, Select, TableSkeleton, type ChartTheme } from '@epms/ui';
import { useNum } from '../../pub/lib';
import { CaseStatusChip, SeverityChip, STATUS_COLOR, STATUSES, VIO_KEY } from '../lib';
import type { CaseKpis, CaseRow, Category } from '../types';

const DAY = 86_400_000;

/**
 * Violation cases (M16 §7.4). Only the caller's cases exist here: the database returns the case team's rows and nothing else, and the
 * KPIs are computed over those rows. Rows open the case workspace; the named reporter's identity is never shown in the list.
 */
export function CasesPage() {
  const { t } = useTranslation();
  const num = useNum();
  const navigate = useNavigate();
  const [q, setQ] = useState('');
  const [status, setStatus] = useState('');
  const [category, setCategory] = useState('');
  const [reporter, setReporter] = useState('');
  const params = new URLSearchParams();
  if (status) params.set('status', status);
  if (category) params.set('category', category);
  if (reporter) params.set('anonymous', reporter === 'anon' ? 'true' : 'false');
  if (q.trim()) params.set('q', q.trim());
  const list = useApiQuery<{ items: CaseRow[] }>([...VIO_KEY, 'cases', params.toString()], `/violations/cases?${params}`);
  const kpis = useApiQuery<CaseKpis>([...VIO_KEY, 'kpis'], '/violations/cases/kpis');
  const cats = useApiQuery<{ items: Category[] }>([...VIO_KEY, 'categories'], '/violations/categories');
  const k = kpis.data;
  const now = Date.now();
  const daysAgo = (n: number) => (n === 0 ? t('vio.today') : t('vio.daysAgo', { count: n }));

  const statusLabels = useMemo(() => STATUSES.map((s) => t(`vio.status.${s}`)), [t]);
  const donut = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' },
    legend: { orient: 'vertical', [th.rtl ? 'left' : 'right']: 0, top: 'middle', textStyle: { color: th.text } },
    series: [{ type: 'pie', radius: ['48%', '72%'], center: [th.rtl ? '78%' : '22%', '50%'], label: { show: false }, itemStyle: { borderColor: th.surface, borderWidth: 2 },
      data: STATUSES.map((s, i) => ({ name: statusLabels[i], value: k?.byStatus[s] ?? 0, itemStyle: { color: STATUS_COLOR[s] } })) }],
  }), [k, statusLabels]);

  if (list.isError && list.error.status === 403) return <ScreenState kind="forbidden" />;
  return (
    <div className="page" data-testid="vio-cases">
      <div className="page-h"><div>
        <h2 className="page-title">{t('nav.cases')}</h2>
        <p className="page-sub flex items-center gap-1.5"><Lock className="ic c-danger" aria-hidden />{t('vio.cases.sub')}</p>
      </div></div>
      <div className="grid grid-cols-1 xl:grid-cols-[1fr_340px] gap-4">
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4 content-start" data-testid="vio-kpis">
          {!k ? Array.from({ length: 4 }, (_, n) => <KpiSkeleton key={n} />) : <>
            <KpiTile label={t('vio.k.open')} value={num(k.open)} icon={<FolderOpen />} tone="red" />
            <KpiTile label={t('vio.k.new')} value={num(k.new)} icon={<Inbox />} tone="sky" />
            <KpiTile label={t('vio.k.days')} value={k.avgDaysToClose === null ? '—' : num(k.avgDaysToClose)} icon={<Timer />} tone="violet" />
            <KpiTile label={t('vio.k.sub')} value={k.substantiatedPct === null ? '—' : `${num(k.substantiatedPct)}%`} icon={<Gavel />} tone="amber" />
          </>}
        </div>
        <Card>
          <CardHeader icon={<PieChart />} title={t('vio.cases.byStatus')} />
          <div className="px-4 pb-4" data-testid="vio-donut">{k ? <Chart option={donut} height={170} label={t('vio.cases.byStatus')} /> : <KpiSkeleton />}</div>
        </Card>
      </div>

      <Card className="mt-4">
        <CardHeader icon={<Siren />} tone="t-red" title={t('vio.cases.all')} count={list.data ? num(list.data.items.length) : undefined} />
        <div className="flex flex-wrap items-center gap-2 px-5 pb-3">
          <div className="relative flex-1 min-w-[200px]">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted" aria-hidden />
            <Input className="ps-9" inputSize="sm" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('vio.cases.search')} aria-label={t('vio.cases.search')} data-testid="vio-search" />
          </div>
          <Select aria-label={t('vio.col.status')} className="!w-auto" value={status} onChange={(e) => setStatus(e.target.value)} data-testid="vio-filter-status"
            options={[{ value: '', label: t('vio.filter.anyStatus') }, { value: 'open', label: t('vio.filter.open') }, ...STATUSES.map((s) => ({ value: s, label: t(`vio.status.${s}`) }))]} />
          <Select aria-label={t('vio.col.category')} className="!w-auto" value={category} onChange={(e) => setCategory(e.target.value)} data-testid="vio-filter-category"
            options={[{ value: '', label: t('vio.filter.anyCategory') }, ...(cats.data?.items ?? []).map((c) => ({ value: c.id, label: c.name }))]} />
          <Select aria-label={t('vio.col.reporter')} className="!w-auto" value={reporter} onChange={(e) => setReporter(e.target.value)} data-testid="vio-filter-reporter"
            options={[{ value: '', label: t('vio.filter.anyReporter') }, { value: 'anon', label: t('vio.reporter.anon') }, { value: 'named', label: t('vio.reporter.named') }]} />
        </div>
        {list.isPending ? <div className="px-5 pb-5"><TableSkeleton rows={6} cols={7} /></div>
          : list.isError ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} />
          : list.data.items.length === 0 ? <ScreenState kind="empty" title={t('vio.cases.empty')} description={t('vio.cases.emptyD')} />
          : (
            <div className="tbl-wrap"><table className="tbl">
              <thead><tr>
                <th>{t('vio.col.key')}</th><th>{t('vio.col.category')}</th><th className="hidden md:table-cell">{t('vio.col.document')}</th><th>{t('vio.col.reporter')}</th>
                <th className="hidden md:table-cell">{t('vio.col.severity')}</th><th className="hidden lg:table-cell">{t('vio.col.opened')}</th><th>{t('vio.col.status')}</th>
              </tr></thead>
              <tbody>{list.data.items.map((c) => {
                const open = () => void navigate({ to: '/cases/$ref', params: { ref: c.ref } });
                return (
                  <tr key={c.id} className="cursor-pointer" tabIndex={0} data-testid="vio-case-row" data-ref={c.ref}
                    onClick={open} onKeyDown={(e) => { if (e.key === 'Enter') open(); }}>
                    <td><span className="id" dir="ltr">{c.key}</span><div className="text-[11.5px] muted" dir="ltr">{c.ref}</div></td>
                    <td className="strong">{c.category}</td>
                    <td className="hidden md:table-cell">{c.documentCode ? <span className="id" dir="ltr">{c.documentCode}</span> : <span className="muted">—</span>}</td>
                    <td>{c.anonymous
                      ? <Chip tone="violet" dot={false} icon={<VenetianMask className="ic" aria-hidden />}>{t('vio.reporter.anon')}</Chip>
                      : <Chip tone="slate" dot={false} icon={<User className="ic" aria-hidden />}>{t('vio.reporter.named')}</Chip>}</td>
                    <td className="hidden md:table-cell"><SeverityChip severity={c.severity} /></td>
                    <td className="hidden lg:table-cell">{daysAgo(Math.max(0, Math.floor((now - Date.parse(c.openedAt)) / DAY)))}</td>
                    <td><CaseStatusChip status={c.status} /></td>
                  </tr>
                );
              })}</tbody>
            </table></div>
          )}
      </Card>
    </div>
  );
}
