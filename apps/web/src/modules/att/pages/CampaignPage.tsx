import { useState } from 'react';
import { Link, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowUpCircle, BellRing, Download, Lightbulb } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chart, Modal, ScreenState, Skeleton, StackedBar, TableSkeleton, toast, type ChartTheme } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { download } from '../../adm/lib';
import { useNum } from '../../pub/lib';
import { ATT_KEY, AttStatusChip } from '../lib';
import type { CampaignDetail } from '../types';

const PAGE_SIZE = 10;

/** Campaign detail (M10 §7.4): hero, funnel with the biggest drop, daily acknowledgments, departments, non-completers with escalate. */
export function CampaignPage() {
  const { id } = useParams({ from: '/campaigns/$id' });
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [page, setPage] = useState(1);
  const [confirmEscalate, setConfirmEscalate] = useState(false);
  const [busy, setBusy] = useState(false);
  const q = useApiQuery<CampaignDetail>([...ATT_KEY, 'campaign', id, page], `/att/campaigns/${id}?page=${page}&size=${PAGE_SIZE}`, { placeholderData: (p) => p });

  if (q.isPending) return <Page><Skeleton className="h-44 w-full rounded-2xl" /><div className="grid lg:grid-cols-3 gap-4 mt-4"><Skeleton className="h-64" /><Skeleton className="h-64 lg:col-span-2" /></div></Page>;
  if (q.error) return <Page><Card><ScreenState kind={q.error.status === 404 ? 'notFound' : q.error.status === 403 ? 'forbidden' : 'error'} traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card></Page>;
  const d = q.data;
  const c = d.campaign;
  const name = L(c.nameEn, c.nameAr);

  const remind = async () => {
    setBusy(true);
    try {
      const r = await api.post<{ sent: number }>(`/att/campaigns/${id}/remind`, {});
      toast.success(t('att.cp.reminded', { count: r.sent }));
      void qc.invalidateQueries({ queryKey: [...ATT_KEY, 'campaign', id] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const escalate = async () => {
    setBusy(true);
    try {
      await api.post<{ sent: number }>(`/att/campaigns/${id}/escalate`, {});
      toast.success(t('att.cd.escalated'));
      setConfirmEscalate(false);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const exportAll = async () => {
    try { await download(`/att/export?scope=campaign&id=${id}&format=csv`, `campaign-evidence.csv`); } catch (e) { onError(e); }
  };
  const pages = Math.max(1, Math.ceil(d.nonCompletersTotal / PAGE_SIZE));

  return (
    <Page>
      <section className="rounded-2xl p-6 text-white flex flex-wrap gap-6 items-center" style={{ background: 'var(--teal-deep, #023430)' }} data-testid="cd-hero">
        <HeroRing pct={c.pct} label={t('att.cd.acknowledged')} />
        <div className="min-w-0 flex-1">
          <div className="text-[12px] font-bold uppercase tracking-wide" style={{ color: '#00ED64' }}>{t('att.cd.eyebrow')}</div>
          <h2 className="text-[26px] font-bold leading-tight mt-1" data-testid="cd-name">{name}</h2>
          <div className="text-[13px] opacity-80 mt-1">
            {t('att.cp.meta', { docs: num(c.documents), n: num(c.people), count: c.people })} · {t('att.cp.range', { from: fmt.day(c.startsOn), to: c.kind === 'rolling' ? t('att.cp.rolling') : c.dueOn ? fmt.day(c.dueOn) : '—' })}
          </div>
          <div className="flex flex-wrap gap-1.5 mt-3">
            {d.documents.map((x) => (
              <Link key={x.id} to="/documents/$code" params={{ code: x.code }} dir="ltr" title={L(x.titleEn, x.titleAr)}
                className="tag font-mono !bg-white/10 !text-white !border-white/20 hover:!bg-white/20">{x.code}</Link>
            ))}
          </div>
        </div>
        <div className="flex flex-wrap gap-2">
          {d.canManage && c.status === 'active' && <Button variant="success" icon={<BellRing />} disabled={busy} onClick={() => void remind()} data-testid="cd-remind">{t('att.cd.remind')}</Button>}
          <Button variant="on-dark" icon={<Download />} onClick={() => void exportAll()} data-testid="cd-export">{t('att.cd.export')}</Button>
        </div>
      </section>

      <div className="grid lg:grid-cols-3 gap-4 mt-4">
        <Card data-testid="cd-funnel">
          <CardHeader title={t('att.cd.funnel')} subtitle={t('att.cd.funnelSub')} />
          <div className="card-b"><Funnel d={d} /></div>
        </Card>
        <Card className="lg:col-span-2" data-testid="cd-daily">
          <CardHeader title={t('att.cd.daily')} />
          <div className="card-b">{d.daily.length === 0 ? <ScreenState kind="empty" title={t('att.cd.noActivity')} /> : <Daily d={d} />}</div>
        </Card>
      </div>

      <div className="grid lg:grid-cols-2 gap-4 mt-4">
        <Card data-testid="cd-departments">
          <CardHeader title={t('att.cd.departments')} />
          <div className="card-b flex flex-col gap-3">
            {d.byDepartment.length === 0 ? <ScreenState kind="empty" title={t('att.cd.noActivity')} /> : d.byDepartment.map((u) => {
              const tot = Math.max(1, u.completed + u.inProgress + u.overdue);
              const unit = L(u.nameEn, u.nameAr);
              return (
                <div key={u.unitCode ?? unit} data-testid="cd-dept">
                  <div className="flex justify-between text-[12.5px] mb-1"><span className="truncate">{unit}</span><span className="font-semibold num">{u.pct}%</span></div>
                  <StackedBar label={t('att.cd.deptBar', { unit })} segments={[
                    { value: (u.completed / tot) * 100, tone: 'success', label: t('att.status.completed') },
                    { value: (u.inProgress / tot) * 100, tone: 'info', label: t('att.status.in_progress') },
                    { value: (u.overdue / tot) * 100, tone: 'danger', label: t('att.status.overdue') },
                  ]} />
                </div>
              );
            })}
            <div className="flex flex-wrap gap-3 text-[11.5px] muted mt-1" aria-hidden>
              <span className="inline-flex items-center gap-1"><i className="w-2.5 h-2.5 rounded-sm bg-[var(--success)]" />{t('att.status.completed')}</span>
              <span className="inline-flex items-center gap-1"><i className="w-2.5 h-2.5 rounded-sm bg-[var(--info)]" />{t('att.status.in_progress')}</span>
              <span className="inline-flex items-center gap-1"><i className="w-2.5 h-2.5 rounded-sm bg-[var(--danger)]" />{t('att.status.overdue')}</span>
            </div>
          </div>
        </Card>
        <Card data-testid="cd-noncompleters">
          <CardHeader title={t('att.cd.notDone')} count={num(d.nonCompletersTotal)}
            actions={d.canManage && d.nonCompletersTotal > 0 ? <Button size="sm" variant="secondary" icon={<ArrowUpCircle />} onClick={() => setConfirmEscalate(true)} data-testid="cd-escalate">{t('att.cd.escalate')}</Button> : undefined} />
          {q.isFetching && q.isPlaceholderData ? <TableSkeleton rows={5} cols={4} /> : d.nonCompleters.length === 0 ? <ScreenState kind="success" title={t('att.cd.allDone')} /> : (
            <>
              <div className="tbl-wrap">
                <table className="tbl">
                  <thead><tr><th>{t('att.col.name')}</th><th className="hidden md:table-cell">{t('att.col.department')}</th><th>{t('att.col.pending')}</th><th>{t('att.col.status')}</th></tr></thead>
                  <tbody>
                    {d.nonCompleters.map((p) => (
                      <tr key={p.userId} data-testid="cd-person">
                        <td><div className="flex items-center gap-2 min-w-0"><span className="avatar sm" style={{ background: p.avatarColor }} aria-hidden>{p.initials}</span><span className="truncate">{L(p.nameEn, p.nameAr)}</span></div></td>
                        <td className="hidden md:table-cell text-[13px]">{L(p.unitEn, p.unitAr) || '—'}</td>
                        <td className="num" dir="ltr">{p.done}/{p.total}</td>
                        <td><AttStatusChip status={p.status} /></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              {pages > 1 && (
                <div className="flex items-center justify-between px-4 py-3 border-t border-[var(--border)] text-[12.5px]">
                  <span className="muted">{t('att.cd.page', { page, pages })}</span>
                  <div className="flex gap-2">
                    <Button size="sm" variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>{t('common.previous')}</Button>
                    <Button size="sm" variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)} data-testid="cd-next">{t('common.next')}</Button>
                  </div>
                </div>
              )}
            </>
          )}
        </Card>
      </div>

      <Modal open={confirmEscalate} onOpenChange={setConfirmEscalate} title={t('att.cd.escalateT')} description={t('att.cd.escalateD', { n: num(d.nonCompletersTotal) })} closeLabel={t('hdr.close')}
        footer={<>
          <Button variant="secondary" onClick={() => setConfirmEscalate(false)}>{t('common.cancel')}</Button>
          <Button variant="primary" icon={<ArrowUpCircle />} disabled={busy} onClick={() => void escalate()} data-testid="cd-escalate-confirm">{t('att.cd.escalate')}</Button>
        </>} />
    </Page>
  );
}

function HeroRing({ pct, label }: { pct: number; label: string }) {
  const size = 150, stroke = 14, r = (size - stroke) / 2, circ = 2 * Math.PI * r;
  return (
    <div className="relative shrink-0" style={{ width: size, height: size }} role="img" aria-label={`${pct}% ${label}`} data-testid="cd-ring">
      <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`} className="-rotate-90 rtl:scale-y-[-1]" aria-hidden>
        <circle cx={size / 2} cy={size / 2} r={r} fill="none" stroke="rgba(255,255,255,.14)" strokeWidth={stroke} />
        <circle cx={size / 2} cy={size / 2} r={r} fill="none" stroke="#00ED64" strokeWidth={stroke} strokeLinecap="round" strokeDasharray={circ} strokeDashoffset={circ * (1 - pct / 100)} />
      </svg>
      <div className="absolute inset-0 flex flex-col items-center justify-center">
        <span className="text-[32px] font-bold num leading-none">{pct}%</span>
        <span className="text-[11.5px] opacity-80 mt-1">{label}</span>
      </div>
    </div>
  );
}

function Funnel({ d }: { d: CampaignDetail }) {
  const { t } = useTranslation();
  const num = useNum();
  const f = d.funnel;
  const steps = [
    { key: 'assigned', n: f.assigned, color: 'var(--navy, #001E2B)' },
    { key: 'opened', n: f.opened, color: 'var(--warning)' },
    { key: 'read', n: f.readFully, color: 'var(--info)' },
    { key: 'ack', n: f.acknowledged, color: 'var(--success)' },
  ];
  if (f.assigned === 0) return <ScreenState kind="empty" title={t('att.cd.noActivity')} />;
  return (
    <div className="flex flex-col gap-3">
      {steps.map((s, i) => {
        const pct = Math.round((s.n / f.assigned) * 100);
        return (
          <div key={s.key} data-testid="funnel-step" data-step={s.key} style={{ paddingInlineStart: `${i * 6}%` }}>
            <div className="flex justify-between text-[12.5px] mb-1"><span>{t(`att.funnel.${s.key}`)}</span><span className="font-semibold num">{num(s.n)} · {pct}%</span></div>
            <div className="h-3 rounded-full bg-[var(--surface-2)] overflow-hidden"><div className="h-full rounded-full" style={{ width: `${pct}%`, background: s.color }} /></div>
          </div>
        );
      })}
      {d.biggestDrop && (
        <p className="flex gap-2 items-start text-[12.5px] p-2.5 rounded-xl bg-[var(--surface-2)] mt-1" data-testid="funnel-insight">
          <Lightbulb className="ic c-warning shrink-0" aria-hidden />{t(`att.cd.drop.${d.biggestDrop}`)}
        </p>
      )}
    </div>
  );
}

function Daily({ d }: { d: CampaignDetail }) {
  const { t, i18n } = useTranslation();
  const fmt = new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' });
  const labels = d.daily.map((p) => fmt.format(new Date(`${p.day}T00:00:00Z`)));
  const option = (th: ChartTheme) => {
    const rev = <T,>(a: T[]) => (th.rtl ? [...a].reverse() : a);
    return {
      grid: { left: 36, right: 36, top: 24, bottom: 24 },
      legend: { top: 0, textStyle: { color: th.muted, fontSize: 11 } },
      tooltip: { trigger: 'axis' },
      xAxis: { type: 'category', data: rev(labels), axisTick: { show: false }, axisLabel: { color: th.muted, fontSize: 10 }, axisLine: { lineStyle: { color: th.grid } } },
      yAxis: [
        { type: 'value', position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted, fontSize: 10 } },
        { type: 'value', position: th.rtl ? 'left' : 'right', max: 100, splitLine: { show: false }, axisLabel: { color: th.muted, fontSize: 10, formatter: '{value}%' } },
      ],
      series: [
        { name: t('att.cd.perDay'), type: 'bar', data: rev(d.daily.map((p) => p.count)), itemStyle: { color: '#00A35C', borderRadius: [3, 3, 0, 0] }, barMaxWidth: 16 },
        { name: t('att.cd.cumulative'), type: 'line', yAxisIndex: 1, smooth: true, symbol: 'none', data: rev(d.daily.map((p) => p.cumulativePct)), lineStyle: { color: '#016BF8', width: 2 } },
      ],
    };
  };
  return <Chart option={option} height={240} label={t('att.cd.daily')} />;
}
