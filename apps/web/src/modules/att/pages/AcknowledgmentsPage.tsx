import { useMemo, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { CircleCheck, ExternalLink, FileBadge, FileDown, Flag, Hourglass, Search } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Button, Card, Chart, Chip, IconButton, Input, Ring, ScreenState, Skeleton, TableSkeleton, Tabs, Tag, type ChartTheme } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { download } from '../../adm/lib';
import { ATT_KEY, AttStatusChip, DueLabel } from '../lib';
import type { MyItem, MySummary } from '../types';
import { DownloadMyEvidence } from '../../aud/DownloadMyEvidence';

/** My Acknowledgments (M10 §7.2): completion ring, tiles, per-month chart; Pending / History tabs; my evidence PDF. */
export function AcknowledgmentsPage() {
  const { t, i18n } = useTranslation();
  const onError = useApiErrorToast();
  const search = useSearch({ from: '/$page' });
  const navigate = useNavigate();
  const tab = search.section === 'history' ? 'history' : 'pending';
  const summary = useApiQuery<MySummary>([...ATT_KEY, 'mine', 'summary'], '/att/mine/summary');
  const pending = useApiQuery<{ items: MyItem[] }>([...ATT_KEY, 'mine', 'open'], '/att/mine?status=open');
  const history = useApiQuery<{ items: MyItem[] }>([...ATT_KEY, 'mine', 'history'], '/att/mine?status=history');
  const [busy, setBusy] = useState(false);
  const lang = i18n.language === 'ar' ? 'ar' : 'en';

  const exportMine = async () => {
    setBusy(true);
    try { await download(`/att/mine/evidence.pdf?lang=${lang}`, 'my-acknowledgments.pdf'); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const current = tab === 'pending' ? pending : history;

  return (
    <div className="page">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.acknowledgments')}</h2><p className="page-sub">{t('att.my.sub')}</p></div>
        <div className="flex gap-2 flex-wrap">
          <DownloadMyEvidence />
          <Button variant="primary" icon={<FileBadge />} disabled={busy} onClick={() => void exportMine()} data-testid="my-evidence">{t('att.my.evidence')}</Button>
        </div>
      </div>
      <div className="grid lg:grid-cols-[320px_1fr] gap-4">
        <SummaryCard q={summary} />
        <Card className="min-w-0">
          <Tabs label={t('nav.acknowledgments')} value={tab} onChange={(v) => void navigate({ to: '/$page', params: { page: 'acknowledgments' }, search: { section: v } })}
            items={[
              { id: 'pending', label: t('att.my.pending'), count: pending.data?.items.length },
              { id: 'history', label: t('att.my.history'), count: history.data?.items.length },
            ]} />
          {current.isPending ? <TableSkeleton rows={6} cols={5} />
            : current.error ? <ScreenState kind="error" traceId={current.error.traceId} onRetry={() => void current.refetch()} />
            : <ItemsTable tab={tab} items={current.data.items} />}
        </Card>
      </div>
    </div>
  );
}

function SummaryCard({ q }: { q: ReturnType<typeof useApiQuery<MySummary>> }) {
  const { t, i18n } = useTranslation();
  const s = q.data;
  const months = useMemo(() => (s?.perMonth ?? []).map((m) => new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en-GB', { month: 'short', timeZone: 'UTC' })
    .format(new Date(`${m.month}-01T00:00:00Z`))), [s, i18n.language]);
  if (q.isPending) return <Card><div className="card-b flex flex-col gap-4"><Skeleton className="h-44 w-44 rounded-full mx-auto" /><Skeleton className="h-20 w-full" /><Skeleton className="h-32 w-full" /></div></Card>;
  if (q.error || !s) return <Card><ScreenState kind="error" traceId={q.error?.traceId} onRetry={() => void q.refetch()} /></Card>;
  const option = (th: ChartTheme) => ({
    grid: { left: 4, right: 4, top: 8, bottom: 20, containLabel: false },
    xAxis: { type: 'category', data: th.rtl ? [...months].reverse() : months, axisTick: { show: false }, axisLine: { show: false }, axisLabel: { color: th.muted, fontSize: 10, interval: 1 } },
    yAxis: { type: 'value', show: false },
    tooltip: { trigger: 'axis' },
    series: [{ type: 'bar', data: th.rtl ? s.perMonth.map((m) => m.count).reverse() : s.perMonth.map((m) => m.count), itemStyle: { color: '#00A35C', borderRadius: [4, 4, 0, 0] }, barMaxWidth: 14 }],
  });
  return (
    <Card data-testid="my-summary">
      <div className="card-b flex flex-col gap-4">
        <div className="flex justify-center">
          <Ring value={s.completionPct} size={170} stroke={14} color="var(--success)" label={t('att.my.ringLabel', { pct: s.completionPct })}>
            <div className="text-center"><div className="text-[34px] font-bold num" data-testid="my-pct">{s.completionPct}%</div><div className="text-[12px] muted">{t('att.my.completed')}</div></div>
          </Ring>
        </div>
        <div className="grid grid-cols-3 gap-2">
          <Tile icon={<CircleCheck className="ic c-success" />} label={t('att.my.tile.completed')} value={s.completed} testId="tile-completed" />
          <Tile icon={<Hourglass className="ic c-warning" />} label={t('att.my.tile.pending')} value={s.pending} testId="tile-pending" />
          <Tile icon={<Flag className="ic c-danger" />} label={t('att.my.tile.overdue')} value={s.overdue} testId="tile-overdue" />
        </div>
        <div>
          <h3 className="text-[13px] font-semibold mb-1">{t('att.my.perMonth')}</h3>
          <Chart option={option} height={140} label={t('att.my.perMonth')} />
        </div>
      </div>
    </Card>
  );
}

function Tile({ icon, label, value, testId }: { icon: React.ReactNode; label: string; value: number; testId: string }) {
  return (
    <div className="p-2.5 rounded-xl bg-[var(--surface-2)] text-center" data-testid={testId}>
      <div className="flex justify-center" aria-hidden>{icon}</div>
      <div className="font-bold num text-[18px] mt-1">{value}</div>
      <div className="text-[11px] muted">{label}</div>
    </div>
  );
}

function ItemsTable({ tab, items }: { tab: 'pending' | 'history'; items: MyItem[] }) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const onError = useApiErrorToast();
  const [needle, setNeedle] = useState('');
  const rows = useMemo(() => {
    const n = needle.trim().toLowerCase();
    return items.filter((r) => !n || [r.titleEn, r.titleAr, r.documentCode].some((x) => x?.toLowerCase().includes(n)));
  }, [items, needle]);
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  const one = async (r: MyItem) => {
    try { await download(`/att/${r.id}/evidence.pdf?lang=${lang}`, `acknowledgment-${r.documentCode}.pdf`); } catch (e) { onError(e); }
  };

  return (
    <>
      <div className="toolbar px-4 py-3 border-b border-[var(--border)]">
        <div className="relative max-w-sm w-full">
          <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
          <Input type="search" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('att.my.search')} aria-label={t('att.my.search')} className="ps-9" data-testid="my-search" />
        </div>
      </div>
      {rows.length === 0 ? (
        needle ? <ScreenState kind="empty" title={t('att.my.noMatch')} />
          : tab === 'pending' ? <ScreenState kind="success" title={t('att.my.emptyPending')} description={t('att.my.emptyPendingD')} />
          : <ScreenState kind="empty" title={t('att.my.emptyHistory')} />
      ) : (
        <div className="tbl-wrap">
          <table className="tbl" data-testid={`my-${tab}`}>
            <thead><tr>
              <th>{t('att.col.document')}</th><th className="hidden md:table-cell">{t('att.col.version')}</th>
              {tab === 'pending' ? <><th>{t('att.col.due')}</th><th>{t('att.col.status')}</th></>
                : <><th className="hidden md:table-cell">{t('att.col.language')}</th><th>{t('att.col.acknowledged')}</th><th className="hidden md:table-cell">{t('att.col.quiz')}</th></>}
              <th><span className="sr-only">{t('common.actions')}</span></th>
            </tr></thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id} data-testid="my-row" data-code={r.documentCode} data-status={r.status}>
                  <td className="max-w-[320px]">
                    <div className="strong truncate">{L(r.titleEn, r.titleAr)}</div>
                    <div className="text-[11.5px] muted font-mono" dir="ltr">{r.documentCode}</div>
                  </td>
                  <td className="hidden md:table-cell"><span className="num" dir="ltr">{r.versionLabel}</span></td>
                  {tab === 'pending' ? (
                    <>
                      <td><DueLabel dueAt={r.dueAt} daysLeft={r.daysLeft} /></td>
                      <td><AttStatusChip status={r.status} /></td>
                      <td className="text-end">
                        <Link to="/documents/$code" params={{ code: r.documentCode }} className="btn btn-primary btn-sm whitespace-nowrap" data-testid="read-ack">{t('att.my.readAck')}</Link>
                      </td>
                    </>
                  ) : (
                    <>
                      <td className="hidden md:table-cell">{r.language ? <Tag lang={r.language}>{t(`att.lang.${r.language}`)}</Tag> : '—'}</td>
                      <td>
                        <div className="text-[13px] num">{r.completedAt ? fmt.dateTime(r.completedAt) : '—'}</div>
                        <div className="flex gap-1 mt-0.5">
                          {r.offline && <Chip tone="slate" dot={false} data-testid="offline-tag">{t('att.offline.tag')}</Chip>}
                          {r.late && <Chip tone="amber" dot={false}>{t('att.my.late')}</Chip>}
                        </div>
                      </td>
                      <td className="hidden md:table-cell">{r.quizScore != null ? <Chip tone="green" dot={false}>{r.quizScore}%</Chip> : <span className="muted">—</span>}</td>
                      <td className="text-end whitespace-nowrap">
                        <IconButton label={t('att.my.downloadOne', { code: r.documentCode })} onClick={() => void one(r)} data-testid="one-evidence"><FileDown /></IconButton>
                        <Link to="/documents/$code" params={{ code: r.documentCode }} className="icon-btn" aria-label={t('att.my.open', { code: r.documentCode })}><ExternalLink className="ic" aria-hidden /></Link>
                      </td>
                    </>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
