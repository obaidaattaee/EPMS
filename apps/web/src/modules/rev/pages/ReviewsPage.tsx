import { useMemo, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { BellRing, CalendarClock, CalendarRange, CircleCheck, Flag, ListTodo, Search, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Card, CardHeader, Checkbox, Input, KpiSkeleton, KpiTile, ScreenState, Skeleton, TableSkeleton, toast } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { ConfirmModal, useFmt } from '../../adm/components';
import { useNum } from '../../pub/lib';
import { HeatLegend, Heatmap, heatCells } from '../Heatmap';
import { DueText, OutcomeModal, REMIND_CONFIRM_ABOVE, REV_KEY, StageChip, isRemindable, remindPlan, type OutcomeTarget } from '../lib';
import type { CalendarDay, RemindResult, ReviewKpis, ReviewList, ReviewRow } from '../types';

type RevSearch = { modal?: string; cycle?: string; date?: string };

/**
 * Reviews (M13 §7.1): KPIs, the 12-month calendar heatmap, reviews by due date (overdue first, then the next 120 days), Remind owners, and the
 * Record outcome modal at `?modal=outcome&cycle=` (the link in review notifications and My Tasks). Rows are scoped on the server (SDC-05).
 */
export function ReviewsPage() {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const num = useNum();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const navigate = useNavigate();
  const search = useSearch({ from: '/$page' }) as RevSearch;
  const [needle, setNeedle] = useState('');
  const [reminding, setReminding] = useState(false);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [confirming, setConfirming] = useState(false);
  const set = (patch: Partial<RevSearch>) => void navigate({ to: '/$page', params: { page: 'reviews' }, search: (s: RevSearch) => ({ ...s, ...patch }), replace: true });

  const params = new URLSearchParams();
  if (search.date) params.set('date', search.date);
  if (needle.trim()) params.set('q', needle.trim());
  params.set('limit', '200');
  const list = useApiQuery<ReviewList>([...REV_KEY, 'list', search.date ?? '', needle.trim()], `/reviews?${params}`);
  const kpis = useApiQuery<ReviewKpis>([...REV_KEY, 'kpis'], '/reviews/kpis');
  const today = list.data?.today;
  const span = useMemo(() => { const c = today ? heatCells(today) : []; return c.length ? `from=${c[0]}&to=${c[c.length - 1]}` : ''; }, [today]);
  const cal = useApiQuery<{ items: CalendarDay[] }>([...REV_KEY, 'calendar', span], `/reviews/calendar?${span}`, { enabled: !!today });

  // The outcome modal opened by link: the row may sit outside the 120-day window (a notification), so look it up in the full list.
  const wide = useApiQuery<ReviewList>([...REV_KEY, 'list', 'all'], '/reviews?due_within=100000&limit=1000',
    { enabled: search.modal === 'outcome' && !!search.cycle && !!list.data && !list.data.items.some((r) => r.cycleId === search.cycle) });
  const target: OutcomeTarget | undefined = useMemo(() => {
    if (search.modal !== 'outcome' || !search.cycle) return undefined;
    const row = [...(list.data?.items ?? []), ...(wide.data?.items ?? [])].find((r) => r.cycleId === search.cycle);
    return row && row.canRecord && !row.pendingOutcome ? { cycleId: row.cycleId!, code: row.code, titleEn: row.titleEn, titleAr: row.titleAr } : undefined;
  }, [search.modal, search.cycle, list.data, wide.data]);

  const k = kpis.data;
  const rows = list.data?.items ?? [];
  const remindable = rows.filter(isRemindable);
  // Selection survives refetches only for rows still on screen.
  const shownSelected = useMemo(() => new Set([...selected].filter((id) => remindable.some((r) => r.cycleId === id))), [selected, remindable]);
  const plan = remindPlan(rows, shownSelected);
  const allChecked = remindable.length > 0 && remindable.every((r) => shownSelected.has(r.cycleId!));
  const toggle = (id: string) => setSelected((s) => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n; });
  const toggleAll = () => setSelected(allChecked ? new Set() : new Set(remindable.map((r) => r.cycleId!)));
  const remind = async () => {
    setConfirming(false);
    setReminding(true);
    try {
      let sent = 0, already = 0;
      for (const cycleIds of plan.batches) {
        const r = await api.post<RemindResult>('/reviews/remind', { cycleIds });
        sent += r.sent; already += r.alreadyReminded;
      }
      if (sent === 0) toast.info(t('rev.remindedNone'));
      else toast.success(t('rev.reminded', { count: sent, already: num(already) }));
      setSelected(new Set());
      await qc.invalidateQueries({ queryKey: REV_KEY });
    } catch (e) { onError(e); } finally { setReminding(false); }
  };
  const onRemind = () => (plan.owners > REMIND_CONFIRM_ABOVE ? setConfirming(true) : void remind());
  const trend = (v: number) => ({ dir: v > 0 ? 'up' as const : v < 0 ? 'down' as const : 'flat' as const, text: `${v > 0 ? '+' : v < 0 ? '−' : ''}${num(Math.abs(v))}`, tone: v === 0 ? undefined : v > 0 ? 'bad' as const : 'good' as const });
  const offsets = k?.offsets ?? [];

  return (
    <div className="page">
      <div className="page-h">
        <div>
          <h2 className="page-title">{t('nav.reviews')}</h2>
          <p className="page-sub">{offsets.length ? t('rev.sub', { days: new Intl.ListFormat(i18n.language, { type: 'conjunction', style: 'long' }).format(offsets.map((o) => num(o))) }) : t('rev.subPlain')}</p>
        </div>
      </div>

      <div className="grid grid-cols-2 lg:grid-cols-4 gap-4" data-testid="rev-kpis">
        {kpis.isPending || !k ? [0, 1, 2, 3].map((i) => <KpiSkeleton key={i} />) : (
          <>
            <KpiTile label={t('rev.k.d30')} value={num(k.due30)} icon={<CalendarClock />} tone="amber" />
            <KpiTile label={t('rev.k.d90')} value={num(k.due90)} icon={<CalendarRange />} tone="sky" />
            <KpiTile label={t('rev.k.overdue')} value={num(k.overdue)} icon={<Flag />} tone="red" trend={trend(k.overdueDelta)} />
            <KpiTile label={t('rev.k.onTime')} value={k.onTimeRate === null ? '—' : `${num(k.onTimeRate)}%`} icon={<CircleCheck />} tone="green"
              spark={k.onTimeTrend.length > 1 ? k.onTimeTrend : undefined} />
          </>
        )}
      </div>

      <Card className="mt-4">
        <CardHeader icon={<CalendarRange />} title={t('rev.cal.title')} subtitle={t('rev.cal.sub')} actions={<HeatLegend />} />
        <div className="card-b">
          {!today || cal.isPending ? <Skeleton className="h-[120px] w-full" /> : <Heatmap today={today} days={cal.data?.items ?? []} selected={search.date} onSelect={(d) => set({ date: d })} />}
        </div>
      </Card>

      <Card className="mt-4">
        <CardHeader icon={<ListTodo />} title={t('rev.list.title')} count={`· ${num(list.data?.total ?? 0)}`}
          subtitle={search.date ? t('rev.list.onDay', { date: fmt.day(search.date) }) : t('rev.list.sub')} />
        <div className="toolbar px-4 py-3 border-b border-[var(--border)] flex flex-wrap gap-2 items-center">
          <div className="relative max-w-sm w-full">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
            <Input type="search" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('rev.list.search')} aria-label={t('rev.list.search')} className="ps-9" data-testid="rev-search" />
          </div>
          {search.date && <Button size="sm" variant="ghost" icon={<X />} onClick={() => set({ date: undefined })} data-testid="rev-clear-date">{t('rev.list.clearDay')}</Button>}
          <div className="flex-1" />
          {list.data?.canRemind && plan.cycles > 0 && (
            <Button size="sm" variant="secondary" icon={<BellRing />} loading={reminding} onClick={onRemind} data-testid="rev-remind"
              title={shownSelected.size ? undefined : t('rev.remindOverdueHint')}>
              {shownSelected.size ? t('rev.remindSelected', { count: shownSelected.size }) : t('rev.remind')}
            </Button>
          )}
        </div>
        {list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} />
          : list.isPending ? <TableSkeleton rows={6} cols={6} />
            : rows.length === 0 ? <ScreenState kind="empty" title={needle || search.date ? t('rev.list.noMatch') : t('rev.list.empty')} description={needle || search.date ? undefined : t('rev.list.emptyD')} />
              : (
                <div className="tbl-wrap">
                  <table className="tbl" data-testid="rev-table">
                    <thead><tr>
                      {list.data?.canRemind && (
                        <th className="w-10"><Checkbox label={<span className="sr-only">{t('rev.selectAll')}</span>} checked={allChecked} onChange={toggleAll} disabled={remindable.length === 0} data-testid="rev-select-all" /></th>
                      )}
                      <th>{t('rev.col.document')}</th><th className="hidden md:table-cell">{t('rev.col.owner')}</th><th className="hidden lg:table-cell">{t('rev.col.department')}</th>
                      <th className="hidden sm:table-cell">{t('rev.col.next')}</th><th className="hidden md:table-cell">{t('rev.col.stage')}</th><th><span className="sr-only">{t('common.actions')}</span></th>
                    </tr></thead>
                    <tbody>
                      {rows.map((r) => <Row key={r.documentId} r={r} onRecord={() => set({ modal: 'outcome', cycle: r.cycleId! })} />)}
                    </tbody>
                  </table>
                </div>
              )}
      </Card>
      <ConfirmModal open={confirming} title={t('rev.remindConfirmT')} body={t('rev.remindConfirmB', { owners: num(plan.owners), cycles: num(plan.cycles) })}
        confirmLabel={t('rev.remind')} busy={reminding} onConfirm={() => void remind()} onClose={() => setConfirming(false)} />
      {target && <OutcomeModal target={target} onClose={() => set({ modal: undefined, cycle: undefined })} />}
    </div>
  );

  function Row({ r, onRecord }: { r: ReviewRow; onRecord: () => void }) {
    return (
      <tr data-testid="rev-row" data-code={r.code}>
        {list.data?.canRemind && (
          <td>{isRemindable(r) && <Checkbox label={<span className="sr-only">{t('rev.selectRow', { code: r.code })}</span>} checked={shownSelected.has(r.cycleId!)} onChange={() => toggle(r.cycleId!)} data-testid="rev-select" />}</td>
        )}
        <td className="max-w-[150px] sm:max-w-[320px]">
          <Link to="/documents/$code" params={{ code: r.code }} className="strong truncate block hover:underline">{L(r.titleEn, r.titleAr)}</Link>
          <div className="id">{r.code}</div>
          <div className="sm:hidden mt-1"><DueText date={r.nextReviewDate} daysLeft={r.daysLeft} testId="rev-due-compact" /></div>
        </td>
        <td className="hidden md:table-cell">
          {r.owner && <div className="flex items-center gap-2"><Avatar size="sm" name={L(r.owner.nameEn, r.owner.nameAr)} seed={r.owner.id} /><span className="text-[13px]">{L(r.owner.nameEn, r.owner.nameAr)}</span></div>}
        </td>
        <td className="hidden lg:table-cell text-[13px]">{L(r.departmentEn ?? r.departmentCode, r.departmentAr)}</td>
        <td className="hidden sm:table-cell"><DueText date={r.nextReviewDate} daysLeft={r.daysLeft} /></td>
        <td className="hidden md:table-cell"><StageChip stage={r.stage} daysLeft={r.daysLeft} pending={r.pendingOutcome} /></td>
        <td className="text-end whitespace-nowrap">
          {r.canRecord && r.cycleId && !r.pendingOutcome && (
            <Button size="sm" variant="primary" onClick={onRecord} data-testid="rev-record" aria-label={t('rev.recordFor', { code: r.code })}>{t('rev.record')}</Button>
          )}
          {r.pendingOutcome && r.pendingOutcome !== 'retire' && r.canRecord && (
            <Link to="/documents/$code/edit" params={{ code: r.code }} className="btn btn-secondary btn-sm" data-testid="rev-open-draft">{t('rev.o.openDraft')}</Link>
          )}
        </td>
      </tr>
    );
  }
}
