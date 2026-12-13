import { useEffect, useMemo, useState } from 'react';
import { BellRing, CalendarClock, Flag, Search, UserCheck } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import {
  Button, Card, CardHeader, Chart, Checkbox, Chip, Field, IconButton, Input, KpiSkeleton, KpiTile, Modal, OverdueFlag, ProgressBar, Ring, ScreenState, Skeleton,
  TableSkeleton, Textarea, toast, type ChartTheme,
} from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useNum } from '../../pub/lib';
import { ATT_KEY, pctColor, pctTone } from '../lib';
import type { TeamMember, TeamView } from '../types';

const PAGE_SIZE = 25;

function useDebounced<T>(value: T, ms: number) {
  const [v, setV] = useState(value);
  useEffect(() => { const h = setTimeout(() => setV(value), ms); return () => clearTimeout(h); }, [value, ms]);
  return v;
}

/** My team (M10 §7.5): average ring, KPIs, members of the reporting line with select and remind, completion by document. */
export function TeamPage() {
  const { t } = useTranslation();
  const num = useNum();
  const [needle, setNeedle] = useState('');
  const q2 = useDebounced(needle.trim(), 250);
  const [page, setPage] = useState(1);
  useEffect(() => setPage(1), [q2]);
  const q = useApiQuery<TeamView>([...ATT_KEY, 'team', q2, page], `/att/team?q=${encodeURIComponent(q2)}&page=${page}&size=${PAGE_SIZE}`, { placeholderData: (p) => p });
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [remind, setRemind] = useState<{ ids: string[]; allOpen: boolean; n: number } | null>(null);
  const k = q.data?.kpis;
  const members = q.data?.members ?? [];
  const pages = Math.max(1, Math.ceil((q.data?.total ?? 0) / PAGE_SIZE));
  const openRemind = () => {
    const ids = [...selected];
    setRemind(ids.length ? { ids, allOpen: false, n: ids.length } : { ids: [], allOpen: true, n: members.filter((m) => m.open > 0).length });
  };
  const allChecked = members.length > 0 && members.every((m) => selected.has(m.id));
  const toggleAll = () => setSelected(allChecked ? new Set() : new Set(members.map((m) => m.id)));
  const toggle = (id: string) => setSelected((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });

  if (q.error) return <div className="page"><Card><ScreenState kind={q.error.status === 403 ? 'forbidden' : 'error'} traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card></div>;
  return (
    <div className="page">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.team')}</h2><p className="page-sub">{t('att.team.sub')}</p></div>
        <Button variant="primary" icon={<BellRing />} onClick={openRemind} disabled={!q.data} data-testid="team-remind">{t('att.team.remindSelected')}{selected.size > 0 ? ` (${num(selected.size)})` : ''}</Button>
      </div>
      <div className="grid md:grid-cols-2 xl:grid-cols-4 gap-4" data-testid="team-kpis">
        {!k ? [0, 1, 2, 3].map((i) => <KpiSkeleton key={i} />) : (
          <>
            <Card className="p-4 flex items-center gap-4" data-testid="team-ring">
              <Ring value={k.averagePct} size={110} stroke={11} color={pctColor(k.averagePct)} label={t('att.team.ringLabel', { pct: k.averagePct })}><span className="font-bold num text-[20px]">{k.averagePct}%</span></Ring>
              <p className="text-[12.5px] muted">{t('att.team.ringCaption', { n: num(k.people) })}</p>
            </Card>
            <Card className="kpi" data-testid="team-compliant">
              <div className="kpi-top"><span className="kpi-l">{t('att.team.k.compliant')}</span><span className="tile sm t-green" aria-hidden><UserCheck className="ic" /></span></div>
              <div className="kpi-v num">{num(k.fullyCompliant)} <span className="text-[14px] muted font-normal">/ {num(k.people)}</span></div>
              <ProgressBar value={k.people ? (k.fullyCompliant / k.people) * 100 : 0} tone="success" label={t('att.team.k.compliant')} />
            </Card>
            <KpiTile label={t('att.team.k.overdue')} value={num(k.overdue)} icon={<Flag />} tone="red"
              trend={{ dir: k.overdueTrend > 0 ? 'up' : k.overdueTrend < 0 ? 'down' : 'flat', text: `${k.overdueTrend > 0 ? '+' : k.overdueTrend < 0 ? '−' : ''}${num(Math.abs(k.overdueTrend))}`,
                tone: k.overdueTrend > 0 ? 'bad' : k.overdueTrend < 0 ? 'good' : undefined }} />
            <KpiTile label={t('att.team.k.week')} value={num(k.dueThisWeek)} icon={<CalendarClock />} tone="amber" />
          </>
        )}
      </div>
      <div className="grid xl:grid-cols-3 gap-4 mt-4">
        <Card className="xl:col-span-2 min-w-0">
          <CardHeader title={t('att.team.members')} subtitle={t('att.team.membersSub')} count={q.data ? num(q.data.total) : undefined} />
          <div className="toolbar px-4 py-3 border-b border-[var(--border)]">
            <div className="relative max-w-sm w-full">
              <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
              <Input type="search" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('att.team.search')} aria-label={t('att.team.search')} className="ps-9" data-testid="team-search" />
            </div>
          </div>
          {!q.data ? <TableSkeleton rows={6} cols={5} /> : members.length === 0 ? (
            <ScreenState kind="empty" title={needle ? t('att.team.noMatch') : t('att.team.empty')} />
          ) : (
            <>
              <div className="tbl-wrap">
                <table className="tbl" data-testid="team-table">
                  <thead><tr>
                    <th className="w-10"><Checkbox label={<span className="sr-only">{t('att.team.selectAll')}</span>} checked={allChecked} onChange={toggleAll} data-testid="team-all" /></th>
                    <th>{t('att.col.name')}</th><th className="hidden md:table-cell">{t('att.col.progress')}</th><th>{t('att.col.open')}</th>
                    <th className="hidden lg:table-cell">{t('att.col.lastActive')}</th><th><span className="sr-only">{t('common.actions')}</span></th>
                  </tr></thead>
                  <tbody>
                    {members.map((m) => <MemberRow key={m.id} m={m} checked={selected.has(m.id)} onToggle={() => toggle(m.id)}
                      onRemind={() => setRemind({ ids: [m.id], allOpen: false, n: 1 })} />)}
                  </tbody>
                </table>
              </div>
              {pages > 1 && (
                <div className="flex items-center justify-between px-4 py-3 border-t border-[var(--border)] text-[12.5px]">
                  <span className="muted">{t('att.cd.page', { page, pages })}</span>
                  <div className="flex gap-2">
                    <Button size="sm" variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>{t('common.previous')}</Button>
                    <Button size="sm" variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>{t('common.next')}</Button>
                  </div>
                </div>
              )}
            </>
          )}
        </Card>
        <Card data-testid="team-docs">
          <CardHeader title={t('att.team.byDocument')} />
          <div className="card-b">{!q.data ? <Skeleton className="h-64 w-full" /> : q.data.byDocument.length === 0 ? <ScreenState kind="empty" title={t('att.team.noDocs')} /> : <ByDocument v={q.data} />}</div>
        </Card>
      </div>
      {remind && <RemindModal target={remind} onClose={() => setRemind(null)} onSent={() => { setRemind(null); setSelected(new Set()); }} />}
    </div>
  );
}

function MemberRow({ m, checked, onToggle, onRemind }: { m: TeamMember; checked: boolean; onToggle: () => void; onRemind: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const name = L(m.nameEn, m.nameAr);
  const days = m.lastActive ? Math.max(0, Math.floor((Date.now() - new Date(m.lastActive).getTime()) / 86_400_000)) : null;
  return (
    <tr data-testid="team-row" data-id={m.id} data-overdue={m.overdue > 0}>
      <td><Checkbox label={<span className="sr-only">{t('att.team.select', { name })}</span>} checked={checked} onChange={onToggle} /></td>
      <td>
        <div className="flex items-center gap-2 min-w-0">
          <span className="avatar sm" style={{ background: m.avatarColor }} aria-hidden>{m.initials}</span>
          <div className="min-w-0"><div className="strong truncate">{name}</div><div className="text-[11.5px] muted truncate">{L(m.jobTitleEn, m.jobTitleAr)}</div></div>
        </div>
      </td>
      <td className="hidden md:table-cell min-w-[140px]"><div className="flex items-center gap-2"><div className="flex-1"><ProgressBar value={m.progressPct} tone={pctTone(m.progressPct)} label={name} /></div><span className="num text-[12.5px] font-semibold">{m.progressPct}%</span></div></td>
      <td data-testid="team-open">
        {m.overdue > 0 ? <span className="inline-flex items-center gap-1"><OverdueFlag /><span className="text-[12.5px] c-danger font-semibold">{t('att.team.overdueN', { count: m.overdue })}</span></span>
          : m.open > 0 ? <Chip tone="amber">{t('att.team.openN', { count: m.open })}</Chip>
          : <Chip tone="green">{t('att.team.allDone')}</Chip>}
      </td>
      <td className="hidden lg:table-cell text-[12.5px] muted">{days == null ? '—' : days === 0 ? t('att.team.today') : t('att.team.daysAgo', { count: days })}</td>
      <td className="text-end"><IconButton label={t('att.team.remindOne', { name })} disabled={m.open === 0} onClick={onRemind} data-testid="team-remind-one"><BellRing /></IconButton></td>
    </tr>
  );
}

function ByDocument({ v }: { v: TeamView }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const rows = useMemo(() => [...v.byDocument].sort((a, b) => a.pct - b.pct), [v.byDocument]);
  const option = (th: ChartTheme) => ({
    grid: { left: 8, right: 36, top: 4, bottom: 4, containLabel: true },
    tooltip: { trigger: 'item', formatter: (p: { dataIndex: number }) => { const r = rows[p.dataIndex]; return r ? `${r.code} · ${L(r.titleEn, r.titleAr)}<br/>${r.pct}% (${r.completed}/${r.total})` : ''; } },
    xAxis: { type: 'value', max: 100, inverse: th.rtl, show: false },
    yAxis: { type: 'category', data: rows.map((r) => r.code), position: th.rtl ? 'right' : 'left', axisTick: { show: false }, axisLine: { show: false }, axisLabel: { color: th.text, fontFamily: 'ui-monospace, monospace', fontSize: 11 } },
    series: [{
      type: 'bar', barMaxWidth: 14, data: rows.map((r) => ({ value: r.pct, itemStyle: { color: r.pct >= 85 ? '#00A35C' : r.pct >= 70 ? '#FFC010' : '#DB3030', borderRadius: 4 } })),
      label: { show: true, position: th.rtl ? 'left' : 'right', color: th.muted, fontSize: 11, formatter: '{c}%' },
    }],
  });
  return <Chart option={option} height={Math.max(160, rows.length * 34)} label={t('att.team.byDocument')} />;
}

function RemindModal({ target, onClose, onSent }: { target: { ids: string[]; allOpen: boolean; n: number }; onClose: () => void; onSent: () => void }) {
  const { t } = useTranslation();
  const num = useNum();
  const onError = useApiErrorToast();
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const send = async () => {
    setBusy(true);
    try {
      const r = await api.post<{ sent: number }>('/att/team/remind', { userIds: target.allOpen ? null : target.ids, allOpen: target.allOpen, note: note.trim() || null });
      toast.success(t('att.team.sent', { count: r.sent }));
      onSent();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('att.team.remindSelected')} description={t('att.team.remindSub', { count: target.n, n: num(target.n) })} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" icon={<BellRing />} disabled={busy} onClick={() => void send()} data-testid="team-send">{t('att.team.send')}</Button>
      </>}>
      <Field label={t('att.team.note')} optionalLabel={t('common.optional')} help={t('att.team.noteHelp')}>
        {(id, d) => <Textarea id={id} aria-describedby={d} rows={3} maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} data-testid="team-note" />}
      </Field>
    </Modal>
  );
}
