import { useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeftRight, ArrowRight, Check, GitMerge, Grid3x3, Plus, ShieldOff, Sparkles, Trash2, TrendingUp, Unlink, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { AiLabel, Button, Card, CardHeader, Chart, Chip, Field, IconButton, Input, Modal, ProgressBar, ScreenState, TableSkeleton, baseOption, toast } from '@epms/ui';
import { SectionMenu, useFmt, useSection, type SectionDef } from '../../adm/components';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { CMP_KEY, FwDot, heatFill, heatInk } from '../lib';
import { ControlPicker } from '../ControlPicker';
import type { ControlInfo, CoverageGaps, CoverageSummary, EquivalenceList, HeatRow, SuggestionRow, TrendPoint } from '../types';

const SECTIONS = ['heat', 'gaps', 'cross', 'ai'] as const;
type Section = (typeof SECTIONS)[number];

/** Coverage (M15 §7.2, CMP-03/06/07): heatmap and trend, gaps both ways, cross-framework equivalences and the AI suggestion inbox. */
export function CoveragePage() {
  const { t } = useTranslation();
  const [sec, setSec] = useSection<Section>('coverage', SECTIONS);
  const summary = useApiQuery<CoverageSummary>([...CMP_KEY, 'summary'], '/coverage/summary');
  const s = summary.data;
  const sections: SectionDef<Section>[] = [
    { id: 'heat', icon: Grid3x3, tone: 't-teal' },
    { id: 'gaps', icon: ShieldOff, tone: 't-red', count: s?.gaps },
    { id: 'cross', icon: GitMerge, tone: 't-navy', count: s?.equivalences },
    ...(s?.aiEnabled === false ? [] : [{ id: 'ai' as const, icon: Sparkles, tone: 't-violet', count: s?.newSuggestions }]),
  ];
  return (
    <div className="page" data-testid="cmp-coverage-page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.coverage')}</h2><p className="page-sub">{t('cmp.cv.sub')}</p></div></div>
      <div className="grid grid-cols-1 lg:grid-cols-[250px_1fr] gap-4">
        <SectionMenu sections={sections} value={sec} onChange={setSec} label={t('cmp.cv.menu')} prefix="cmp.cv.s" />
        <div className="min-w-0">
          {sec === 'heat' && <HeatSection />}
          {sec === 'gaps' && <GapsSection />}
          {sec === 'cross' && <CrossSection />}
          {sec === 'ai' && <AiSection enabled={s?.aiEnabled ?? true} />}
        </div>
      </div>
    </div>
  );
}

function HeatSection() {
  const { t } = useTranslation();
  const bi = useBilingual();
  const heat = useApiQuery<{ items: HeatRow[] }>([...CMP_KEY, 'heatmap'], '/coverage/heatmap');
  return (
    <>
      <Card data-testid="cmp-heat">
        <CardHeader icon={<Grid3x3 />} tone="t-teal" title={t('cmp.cv.heatT')} subtitle={t('cmp.cv.heatD')}
          actions={<div className="legend hidden md:flex" aria-hidden>{[0, 40, 70, 100].map((v) => <span key={v}><i className="w-3 h-3 rounded-sm inline-block" style={{ background: heatFill(v) }} /><span className="num">{v}%</span></span>)}</div>} />
        <div className="card-b flex flex-col gap-6">
          {heat.isPending ? <TableSkeleton rows={4} cols={5} />
            : heat.error ? <ScreenState kind={heat.error.status === 403 ? 'forbidden' : 'error'} traceId={heat.error.traceId} onRetry={() => void heat.refetch()} />
            : heat.data.items.length === 0 ? <ScreenState kind="empty" title={t('cmp.cv.heatEmpty')} description={t('cmp.cv.heatEmptyD')} />
            : heat.data.items.map((f) => (
              <div key={f.frameworkId} data-testid="cmp-heat-row" data-short={f.short}>
                <div className="flex items-center gap-2 mb-2">
                  <FwDot color={f.color} />
                  <Link to="/frameworks/$id" params={{ id: f.frameworkId }} className="font-semibold text-[13.5px] hover:underline">{bi(f.nameEn, f.nameAr)}</Link>
                  <span className="muted text-[12px] num">{f.pct}%</span>
                </div>
                {/* At phone width the row scrolls sideways rather than clipping domain names (prompt: "the heatmap scrolls horizontally"). */}
                <div className="overflow-x-auto pb-1" data-testid="cmp-heat-scroll">
                <div className="heat" style={{ gridTemplateColumns: `repeat(${Math.max(1, f.cells.length)},minmax(88px,1fr))` }}>
                  {f.cells.map((c) => {
                    const n = bi(c.nameEn, c.nameAr);
                    return (
                      <Link key={c.domainId} to="/frameworks/$id" params={{ id: f.frameworkId }} search={{ domain: c.domainId }} className="cell !min-h-[64px] flex-col !gap-0.5 px-2 text-center"
                        style={{ background: heatFill(c.pct), color: heatInk(c.pct) }} data-testid="cmp-heat-cell">
                        <span className="text-[11.5px] font-semibold leading-tight"><span className="sr-only">{f.short} · </span>{n}</span>
                        <span className="text-[17px] font-bold num">{c.pct}%</span>
                        <span className="text-[10.5px] font-medium num">{c.mapped}/{c.controls}</span>
                      </Link>
                    );
                  })}
                </div>
                </div>
              </div>
            ))}
        </div>
      </Card>
      <TrendCard />
    </>
  );
}

function TrendCard() {
  const { t } = useTranslation();
  const fmt = useFmt();
  const trend = useApiQuery<{ items: TrendPoint[] }>([...CMP_KEY, 'trend'], '/coverage/trend');
  const pts = trend.data?.items ?? [];
  return (
    <Card className="mt-4" data-testid="cmp-trend">
      <CardHeader icon={<TrendingUp />} tone="t-teal" title={t('cmp.cv.trendT')} subtitle={t('cmp.cv.trendD')} />
      <div className="card-b !pt-0">
        {trend.isPending ? <TableSkeleton rows={3} cols={6} /> : pts.length < 2 ? <p className="muted text-[13px]">{t('cmp.cv.trendEmpty')}</p> : (
          <Chart height={200} label={t('cmp.cv.trendT')} option={(th) => ({
            ...baseOption(th),
            tooltip: { ...((baseOption(th) as { tooltip?: object }).tooltip ?? {}), trigger: 'axis', valueFormatter: (v: unknown) => `${String(v)}%` },
            grid: { top: 16, bottom: 24, left: 36, right: 12 },
            xAxis: { type: 'category', data: pts.map((p) => fmt.day(p.date, { month: 'short', year: '2-digit' })), axisLabel: { color: th.muted }, axisLine: { lineStyle: { color: th.grid } } },
            yAxis: { type: 'value', min: 0, max: 100, axisLabel: { color: th.muted, formatter: '{value}%' }, splitLine: { lineStyle: { color: th.grid } } },
            series: [{ type: 'line', smooth: true, data: pts.map((p) => p.pct), symbolSize: 5, lineStyle: { color: '#00869B', width: 2 }, itemStyle: { color: '#00869B' }, areaStyle: { color: 'rgba(0,134,155,.12)' } }],
          })} />
        )}
      </div>
    </Card>
  );
}

function GapsSection() {
  const { t } = useTranslation();
  const bi = useBilingual();
  const gaps = useApiQuery<CoverageGaps>([...CMP_KEY, 'gaps'], '/coverage/gaps');
  if (gaps.isPending) return <Card><TableSkeleton rows={6} cols={2} /></Card>;
  if (gaps.error) return <Card><ScreenState kind="error" traceId={gaps.error.traceId} onRetry={() => void gaps.refetch()} /></Card>;
  const g = gaps.data;
  return (
    <Card data-testid="cmp-gaps">
      <div className="grid md:grid-cols-2">
        <div className="md:border-e border-[var(--border)]">
          <CardHeader icon={<ShieldOff />} tone="t-red" title={t('cmp.cv.noDoc')} subtitle={t('cmp.cv.noDocD')} count={g.controls.length} />
          {g.controls.length === 0 ? <ScreenState kind="success" title={t('cmp.cv.noDocNone')} /> : (
            <ul data-testid="cmp-gap-controls">{g.controls.map((c) => (
              <li key={c.id}><Link to="/controls/$code" params={{ code: c.code }} className="flex items-center gap-3 px-5 py-3 border-b border-[var(--border)] hover:bg-[var(--surface-2)]" data-testid="cmp-gap-control">
                <span className="id">{c.code}</span><span className="flex-1 text-[13px] truncate">{bi(c.titleEn, c.titleAr)}</span><span className="tag">{c.frameworkShort}</span>
              </Link></li>
            ))}</ul>
          )}
        </div>
        <div>
          <CardHeader icon={<Unlink />} tone="t-amber" title={t('cmp.cv.noMap')} subtitle={t('cmp.cv.noMapD')} count={g.documents.length} />
          {g.documents.length === 0 ? <ScreenState kind="success" title={t('cmp.cv.noMapNone')} /> : (
            <ul data-testid="cmp-gap-docs">{g.documents.map((d) => (
              <li key={d.id}><Link to="/documents/$code" params={{ code: d.code }} className="flex items-center gap-3 px-5 py-3 border-b border-[var(--border)] hover:bg-[var(--surface-2)]">
                <span className="id">{d.code}</span><span className="flex-1 text-[13px] truncate">{bi(d.titleEn, d.titleAr)}</span><ArrowRight className="ic muted flip-rtl" aria-hidden />
              </Link></li>
            ))}</ul>
          )}
        </div>
      </div>
    </Card>
  );
}

function CrossSection() {
  const { t } = useTranslation();
  const bi = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const list = useApiQuery<EquivalenceList>([...CMP_KEY, 'equivalences'], '/coverage/equivalences');
  const [adding, setAdding] = useState(false);
  const remove = async (id: string) => {
    try { await api.delete(`/coverage/equivalences/${id}`); toast.success(t('cmp.eq.removed')); await qc.invalidateQueries({ queryKey: CMP_KEY }); } catch (e) { onError(e); }
  };
  const l = list.data;
  return (
    <Card data-testid="cmp-cross">
      <CardHeader icon={<GitMerge />} tone="t-navy" title={t('cmp.eq.title')} subtitle={t('cmp.eq.sub')}
        actions={l?.canManage ? <Button variant="secondary" size="sm" icon={<Plus />} onClick={() => setAdding(true)} data-testid="cmp-eq-add">{t('cmp.eq.add')}</Button> : undefined} />
      {l && !l.countsAsCoverage && <p className="px-5 pb-3 text-[12.5px] muted">{t('cmp.eq.notCounted')}</p>}
      {list.isPending ? <TableSkeleton rows={4} cols={4} />
        : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} />
        : list.data.items.length === 0 ? <ScreenState kind="empty" title={t('cmp.eq.empty')} description={t('cmp.eq.emptyD')} />
        : (
          <div className="tbl-wrap"><table className="tbl">
            <thead><tr><th>{t('cmp.eq.from')}</th><th><span className="sr-only">{t('cmp.eq.equivalentTo')}</span></th><th>{t('cmp.eq.to')}</th><th>{t('cmp.eq.basis')}</th>{list.data.canManage && <th><span className="sr-only">{t('common.actions')}</span></th>}</tr></thead>
            <tbody>{list.data.items.map((r) => (
              <tr key={r.id} data-testid="cmp-eq-row">
                <td><Link to="/controls/$code" params={{ code: r.a.code }} className="id">{r.a.code}</Link> <span className="tag">{r.a.frameworkShort}</span></td>
                <td><ArrowLeftRight className="ic c-brand" aria-label={t('cmp.eq.equivalentTo')} /></td>
                <td><Link to="/controls/$code" params={{ code: r.b.code }} className="id">{r.b.code}</Link> <span className="tag">{r.b.frameworkShort}</span></td>
                <td>{bi(r.basisEn, r.basisAr)}</td>
                {list.data.canManage && <td><div className="actions"><IconButton label={t('cmp.eq.removeOf', { a: r.a.code, b: r.b.code })} tone="danger" onClick={() => void remove(r.id)} data-testid="cmp-eq-remove"><Trash2 className="ic" aria-hidden /></IconButton></div></td>}
              </tr>
            ))}</tbody>
          </table></div>
        )}
      <AddEquivalenceModal open={adding} onOpenChange={setAdding} />
    </Card>
  );
}

function AddEquivalenceModal({ open, onOpenChange }: { open: boolean; onOpenChange: (o: boolean) => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [a, setA] = useState<ControlInfo | null>(null);
  const [b, setB] = useState<ControlInfo | null>(null);
  const [basis, setBasis] = useState('');
  const [busy, setBusy] = useState(false);
  const sameFw = !!a && !!b && a.frameworkId === b.frameworkId;
  const save = async () => {
    if (!a || !b || sameFw) return;
    setBusy(true);
    try {
      await api.post('/coverage/equivalences', { controlA: a.id, controlB: b.id, basisEn: basis.trim() || null, basisAr: null });
      toast.success(t('cmp.eq.added'));
      await qc.invalidateQueries({ queryKey: CMP_KEY });
      setA(null); setB(null); setBasis('');
      onOpenChange(false);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open={open} onOpenChange={onOpenChange} title={t('cmp.eq.add')} description={t('cmp.eq.addD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} disabled={!a || !b || sameFw} onClick={() => void save()} data-testid="cmp-eq-save">{t('common.save')}</Button></>}>
      <div className="flex flex-col gap-4">
        <Field label={t('cmp.eq.from')} required>{(id) => <ControlPicker id={id} value={a} onChange={setA} exclude={b?.id} />}</Field>
        <Field label={t('cmp.eq.to')} required error={sameFw ? t('cmp.eq.sameFw') : undefined}>{(id) => <ControlPicker id={id} value={b} onChange={setB} exclude={a?.id} />}</Field>
        <Field label={t('cmp.eq.basis')}>{(id) => <Input id={id} value={basis} onChange={(e) => setBasis(e.target.value)} maxLength={300} />}</Field>
      </div>
    </Modal>
  );
}

function AiSection({ enabled }: { enabled: boolean }) {
  const { t } = useTranslation();
  const bi = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const list = useApiQuery<{ items: SuggestionRow[] }>([...CMP_KEY, 'suggestions'], '/mapping-suggestions', { enabled });
  const [busy, setBusy] = useState<string | null>(null);
  const act = async (key: string, work: () => Promise<unknown>, done: string) => {
    setBusy(key);
    try { await work(); toast.success(done); await qc.invalidateQueries({ queryKey: CMP_KEY }); } catch (e) { onError(e); } finally { setBusy(null); }
  };
  if (!enabled) return <Card data-testid="cmp-ai"><ScreenState kind="empty" title={t('cmp.ai.off')} description={t('cmp.ai.offD')} /></Card>;
  const items = list.data?.items ?? [];
  const canBulk = items.some((s) => s.status === 'new' && s.canDecide && s.confidence >= 85);
  return (
    <Card data-testid="cmp-ai">
      <CardHeader icon={<Sparkles />} tone="t-violet" title={t('cmp.ai.title')} subtitle={t('cmp.ai.sub')}
        actions={canBulk ? <Button variant="secondary" size="sm" loading={busy === 'bulk'} icon={<Check />} data-testid="cmp-ai-bulk"
          onClick={() => void act('bulk', async () => { const r = await api.post<{ accepted: number }>('/mapping-suggestions/accept-bulk', { minConfidence: 85 }); return r; }, t('cmp.ai.bulkDone'))}>{t('cmp.ai.bulk')}</Button> : undefined} />
      {list.isPending ? <TableSkeleton rows={4} cols={4} />
        : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} />
        : items.length === 0 ? <ScreenState kind="empty" title={t('cmp.ai.empty')} description={t('cmp.ai.emptyD')} />
        : <ul>{items.map((s) => (
          <li key={s.id} className={`flex flex-wrap items-center gap-3 px-5 py-3.5 border-b border-[var(--border)] ${s.status === 'accepted' ? 'bg-[var(--success-soft)]' : ''}`} data-testid="cmp-ai-row" data-status={s.status} data-control={s.controlCode}>
            <div className="min-w-[180px]">
              <div className="text-[12px] muted">{bi(s.documentTitleEn, s.documentTitleAr)} · <span dir="ltr">{s.documentCode}</span></div>
              <div className="font-semibold text-[13px]">{s.clauseNumber && <span className="clause-n">§{s.clauseNumber}</span>} {bi(s.excerptEn, s.excerptAr)}</div>
              {s.status !== 'accepted' && <div className="mt-1"><AiLabel>{t('cmp.ai.suggested')}</AiLabel></div>}
            </div>
            <ArrowRight className="ic muted flip-rtl" aria-hidden />
            <div className="flex-1 min-w-[160px]"><Link to="/controls/$code" params={{ code: s.controlCode }} className="id">{s.controlCode}</Link> <span className="text-[12.5px]">{bi(s.controlTitleEn, s.controlTitleAr)}</span></div>
            <div className="w-32">
              <div className="flex justify-between text-[11px]"><span className="muted">{t('cmp.ai.confidence')}</span><b className="num">{Math.round(s.confidence)}%</b></div>
              <ProgressBar value={s.confidence} size="thin" tone={s.confidence > 85 ? 'success' : s.confidence > 70 ? 'warning' : 'danger'} label={t('cmp.ai.confidenceOf', { pct: Math.round(s.confidence) })} />
            </div>
            {s.status === 'new' && s.canDecide && (
              <div className="flex gap-1">
                <IconButton label={t('cmp.ai.accept', { code: s.controlCode })} className="c-success" disabled={busy !== null} data-testid="cmp-ai-accept"
                  onClick={() => void act(s.id, () => api.post(`/mapping-suggestions/${s.id}/accept`), t('cmp.ai.accepted'))}><Check className="ic" aria-hidden /></IconButton>
                <IconButton label={t('cmp.ai.dismiss', { code: s.controlCode })} tone="danger" disabled={busy !== null} data-testid="cmp-ai-dismiss"
                  onClick={() => void act(s.id, () => api.post(`/mapping-suggestions/${s.id}/dismiss`), t('cmp.ai.dismissed'))}><X className="ic" aria-hidden /></IconButton>
              </div>
            )}
            {s.status === 'accepted' && <Chip tone="green">{t('cmp.ai.st.accepted')}</Chip>}
            {s.status === 'dismissed' && <Chip tone="slate">{t('cmp.ai.st.dismissed')}</Chip>}
          </li>
        ))}</ul>}
    </Card>
  );
}
