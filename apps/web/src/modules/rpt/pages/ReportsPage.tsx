import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import {
  BarChart3, CalendarClock, Cable, ChartLine, Database, Eye, FileBarChart, FileSpreadsheet, FileText, PieChart, Plus, Search, ShieldCheck, Table2, Trash2,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { perm } from '@epms/permissions';
import { api, useApiQuery, type ApiError } from '@epms/api-client';
import { Avatar, Button, Card, CardHeader, Chart, Chip, Drawer, Field, IconButton, Input, Modal, ScreenState, Select, TableSkeleton, Tag, toast, type ChartTheme } from '@epms/ui';
import { useSession } from '../../../lib/session';
import { download } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { CHART_COLORS, DataAlt, RPT_KEY, useCell, useExport, useFmt, useReportParams } from '../lib';
import { ScheduleModal, weekdayName } from '../ScheduleModal';
import type { DatasetDefinition, DatasetResult, ExportJob, SavedReport } from '../types';

type ChartKind = SavedReport['chart'];
const CHARTS: readonly { id: ChartKind; icon: React.ReactNode }[] = [
  { id: 'bar', icon: <BarChart3 /> }, { id: 'line', icon: <ChartLine /> }, { id: 'doughnut', icon: <PieChart /> }, { id: 'table', icon: <Table2 /> },
];

/** Chart or table for a dataset result (builder preview and the results drawer). */
export function ResultView({ result, chart, defs }: { result: DatasetResult; chart: ChartKind; defs?: DatasetDefinition[] }) {
  const { t, i18n } = useTranslation();
  const cell = useCell();
  const def = defs?.find((d) => d.key === result.source);
  const label = useCallback((k: string) => { const fd = def?.fields.find((x) => x.key === k); return fd ? (i18n.language === 'ar' ? fd.labelAr : fd.labelEn) : t(`rpt.col.${k}`, { defaultValue: k }); },
    [def, i18n.language, t]);
  const measures = useMemo(() => result.fields.filter((x) => x !== result.groupBy), [result]);
  const cats = useMemo(() => result.rows.map((r) => String(r[result.groupBy] ?? '—')), [result]);
  const option = useCallback((th: ChartTheme) => chart === 'doughnut'
    ? { tooltip: { trigger: 'item' }, legend: { bottom: 0, type: 'scroll', textStyle: { color: th.muted } },
        series: [{ type: 'pie', radius: ['48%', '75%'], center: ['50%', '45%'], label: { show: false }, data: result.rows.map((r, i) => ({ name: cats[i], value: Number(r[measures[0] ?? ''] ?? 0) })) }] }
    // Long or many categories rotate; the legend moves to the top so rotated labels never run into it (FS-M17-12).
    : { grid: { left: 44, right: 16, top: 36, bottom: 8, containLabel: true }, tooltip: { trigger: 'axis' }, legend: { top: 0, type: 'scroll', textStyle: { color: th.muted } },
        xAxis: { type: 'category', inverse: th.rtl, data: cats, axisLabel: { color: th.muted, interval: 0, rotate: cats.length > 8 ? 35 : 0, width: 120, overflow: 'truncate' } },
        yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted }, splitLine: { lineStyle: { color: th.grid } } },
        series: measures.map((m, i) => ({ name: label(m), type: chart === 'line' ? 'line' : 'bar', smooth: true, data: result.rows.map((r) => r[m]), itemStyle: { color: CHART_COLORS[i % CHART_COLORS.length] } })) },
  [result, chart, cats, measures, label]);
  if (result.rows.length === 0) return <ScreenState kind="empty" title={t('rpt.empty')} description={t('rpt.emptyD')} />;
  const table = (
    <div className="tbl-wrap max-h-80 overflow-auto"><table className="tbl" data-testid="rpt-result-table">
      <thead><tr>{result.fields.map((k) => <th key={k} scope="col">{label(k)}</th>)}</tr></thead>
      <tbody>{result.rows.map((r, i) => <tr key={i}>{result.fields.map((k) => <td key={k} className={k === result.groupBy ? '' : 'num'}>{cell(r[k] ?? null)}</td>)}</tr>)}</tbody>
    </table></div>
  );
  return chart === 'table' ? table : <>
    <Chart option={option} height={320} label={t('rpt.b.preview')} />
    <DataAlt label={t('rpt.b.preview')} columns={result.fields.map(label)} rows={result.rows.map((r) => result.fields.map((k) => r[k] ?? null))} />
  </>;
}

/** Reports (M17 §7.3): saved custom reports, the builder with a live preview, results, export, schedule chips and the BI entry points (M20). */
export function ReportsPage() {
  const { t, i18n } = useTranslation();
  const f = useFmt();
  const qc = useQueryClient();
  const { can } = useSession();
  const onError = useApiErrorToast();
  const { exportId, set } = useReportParams('reports');
  const canBuild = can(perm('rpt.build'));
  const canSchedule = can(perm('rpt.schedule'));
  const list = useApiQuery<{ items: SavedReport[] }>([...RPT_KEY, 'saved'], '/reports/saved');
  const defs = useApiQuery<{ items: DatasetDefinition[] }>([...RPT_KEY, 'datasets'], '/reports/datasets', { enabled: canBuild });
  const [needle, setNeedle] = useState('');
  const [builder, setBuilder] = useState(false);
  const [viewing, setViewing] = useState<SavedReport | null>(null);
  const [scheduleFor, setScheduleFor] = useState<string | null>(null);
  const exp = useExport();

  // A delivery notification links to ?export=<id>: fetch the file once, then drop the parameter.
  const handled = useRef<string | null>(null);
  useEffect(() => {
    if (!exportId || handled.current === exportId) return;
    handled.current = exportId;
    api.get<ExportJob>(`/reports/exports/${exportId}`).then(async (j) => { if (j.status === 'ready') await download(`/reports/exports/${j.id}/file`, j.fileName ?? 'report'); else toast.info(t('rpt.export.preparing')); })
      .catch(onError).finally(() => set({ export: undefined }));
  }, [exportId, onError, set, t]);

  const rows = (list.data?.items ?? []).filter((r) => !needle.trim() || r.name.toLowerCase().includes(needle.trim().toLowerCase()));
  const sched = (s: SavedReport['schedule']) => !s ? <Chip tone="grey" dot={false}>{t('rpt.sched.none')}</Chip>
    : <Chip tone="sky" icon={<CalendarClock />}>{s.cadence === 'weekly' ? t('rpt.sched.chipWeekly', { day: weekdayName(s.weekday ?? 0, i18n.language), at: s.at })
      : t('rpt.sched.chipMonthly', { day: s.dayOfMonth ?? 1, at: s.at })}</Chip>;
  const remove = async (r: SavedReport) => {
    try { await api.delete(`/reports/saved/${r.id}`); toast.success(t('rpt.r.deleted')); void qc.invalidateQueries({ queryKey: RPT_KEY }); } catch (e) { onError(e); }
  };

  return (
    <div className="page" data-testid="rpt-reports">
      <div className="page-h"><div><h2 className="page-title">{t('rpt.r.title')}</h2><p className="page-sub">{t('rpt.r.sub')}</p></div></div>
      <Card>
        <CardHeader icon={<FileBarChart />} title={t('rpt.r.saved')} count={list.data ? `· ${f.num(rows.length)}` : undefined} subtitle={t('rpt.r.savedSub')}
          actions={canBuild ? <Button variant="primary" size="sm" onClick={() => setBuilder(true)} data-testid="rpt-new-report"><Plus className="ic" aria-hidden />{t('rpt.r.new')}</Button> : undefined} />
        <div className="px-5 pb-3"><div className="relative max-w-sm"><Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted" aria-hidden />
          <Input className="ps-9" inputSize="sm" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('rpt.r.search')} aria-label={t('rpt.r.search')} /></div></div>
        {list.isPending ? <TableSkeleton rows={5} cols={5} />
          : list.error ? <ScreenState kind={list.error.status === 403 ? 'forbidden' : 'error'} traceId={list.error.traceId} onRetry={() => void list.refetch()} />
          : rows.length === 0 ? <ScreenState kind="empty" title={t('rpt.r.empty')} />
          : <div className="tbl-wrap"><table className="tbl">
            <thead><tr><th scope="col">{t('rpt.col.name')}</th><th scope="col" className="hidden md:table-cell">{t('rpt.col.source')}</th>
              <th scope="col" className="hidden lg:table-cell">{t('rpt.col.owner')}</th><th scope="col">{t('rpt.col.schedule')}</th>
              <th scope="col" className="hidden md:table-cell">{t('rpt.col.lastRun')}</th><th scope="col"><span className="sr-only">{t('rpt.col.actions')}</span></th></tr></thead>
            <tbody>{rows.map((r) => (
              <tr key={r.id} data-testid="rpt-saved-row" data-name={r.nameEn ?? r.name}>
                <td><div className="flex items-center gap-3"><span className={`tile sm ${r.tone}`} aria-hidden><span className="ic"><FileBarChart /></span></span><span className="strong">{r.name}</span></div></td>
                <td className="hidden md:table-cell"><Tag>{t(`rpt.src.${r.source}`)}</Tag></td>
                <td className="hidden lg:table-cell">{r.owner && <div className="flex items-center gap-2"><Avatar name={r.owner.name} seed={r.owner.id} size="sm" /><span>{r.owner.name}</span></div>}</td>
                <td>{canSchedule ? <button type="button" onClick={() => setScheduleFor(r.id)} aria-label={t('rpt.sched.button')}>{sched(r.schedule)}</button> : sched(r.schedule)}</td>
                <td className="hidden md:table-cell muted">{r.lastRunAt ? f.rel(r.lastRunAt) : '—'}</td>
                <td><div className="actions">
                  <IconButton label={t('rpt.r.view')} onClick={() => setViewing(r)}><Eye /></IconButton>
                  <IconButton label={t('rpt.export.pdf')} disabled={exp.busy} onClick={() => void exp.run(`report:${r.id}`, 'pdf')}><FileText /></IconButton>
                  <IconButton label={t('rpt.export.xlsx')} disabled={exp.busy} onClick={() => void exp.run(`report:${r.id}`, 'xlsx')}><FileSpreadsheet /></IconButton>
                  {r.canEdit && <IconButton label={t('rpt.r.delete')} tone="danger" onClick={() => void remove(r)}><Trash2 /></IconButton>}
                </div></td>
              </tr>
            ))}</tbody>
          </table></div>}
      </Card>

      <div className="grid grid-cols-1 md:grid-cols-3 gap-4 mt-4">
        {[{ k: 'api', icon: <Cable />, tone: 't-navy' }, { k: 'feed', icon: <Database />, tone: 't-teal' }, { k: 'scope', icon: <ShieldCheck />, tone: 't-green' }].map((c) => (
          <Card key={c.k} className="p-5"><div className="flex items-start gap-3"><span className={`tile ${c.tone}`} aria-hidden><span className="ic">{c.icon}</span></span>
            <div><h3 className="font-semibold">{t(`rpt.info.${c.k}`)}</h3><p className="muted text-[13px] mt-1">{t(`rpt.info.${c.k}D`)}</p>
              {c.k !== 'scope' && <p className="text-[12.5px] mt-2 muted">{t('rpt.info.contact')}</p>}</div></div></Card>
        ))}
      </div>

      {builder && <Builder defs={defs.data?.items ?? []} onClose={() => setBuilder(false)} onSaved={(id, scheduleIt) => {
        setBuilder(false);
        void qc.invalidateQueries({ queryKey: RPT_KEY });
        if (scheduleIt && canSchedule) setScheduleFor(id);
      }} />}
      <ResultsDrawer report={viewing} onClose={() => setViewing(null)} defs={defs.data?.items} />
      <ScheduleModal open={!!scheduleFor} reportId={scheduleFor ?? undefined} onClose={() => setScheduleFor(null)} />
    </div>
  );
}

function ResultsDrawer({ report, onClose, defs }: { report: SavedReport | null; onClose: () => void; defs?: DatasetDefinition[] }) {
  const { t } = useTranslation();
  const q = useApiQuery<DatasetResult>([...RPT_KEY, 'run', report?.id ?? ''], `/reports/saved/${report?.id ?? ''}/run`, { enabled: !!report });
  return (
    <Drawer open={!!report} onOpenChange={(o) => { if (!o) onClose(); }} title={report?.name ?? ''} closeLabel={t('rpt.close')}>
      <div data-testid="rpt-results">
        {q.isPending ? <TableSkeleton rows={6} cols={3} /> : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
          : <><p className="muted text-[12.5px] mb-2">{t('rpt.r.yourScope')}</p><ResultView result={q.data} chart={report?.chart ?? 'table'} defs={defs} /></>}
      </div>
    </Drawer>
  );
}

/** Report builder (RPT-04): source → group by → fields → filters → chart, live preview (debounced 300 ms), save, then optionally schedule. */
function Builder({ defs, onClose, onSaved }: { defs: DatasetDefinition[]; onClose: () => void; onSaved: (id: string, schedule: boolean) => void }) {
  const { t, i18n } = useTranslation();
  const onError = useApiErrorToast();
  const L = (x: { labelEn: string; labelAr: string }) => (i18n.language === 'ar' ? x.labelAr : x.labelEn);
  const [source, setSource] = useState('attestations');
  const def = defs.find((d) => d.key === source) ?? defs[0];
  const [groupBy, setGroupBy] = useState('department');
  const [fields, setFields] = useState<string[]>(['assigned', 'completed', 'overdue', 'rate']);
  const [period, setPeriod] = useState('');
  const [chart, setChart] = useState<ChartKind>('bar');
  const [schedule, setSchedule] = useState('none');
  const [nameEn, setNameEn] = useState('');
  const [nameAr, setNameAr] = useState('');
  const [preview, setPreview] = useState<DatasetResult | null>(null);
  const [previewError, setPreviewError] = useState<ApiError | null>(null);
  const [saving, setSaving] = useState(false);

  const pickSource = (key: string) => {
    const d = defs.find((x) => x.key === key);
    setSource(key);
    setGroupBy(d?.fields.find((x) => x.groupable)?.key ?? '');
    setFields(d?.fields.filter((x) => x.measure).slice(0, 3).map((x) => x.key) ?? []);
  };
  const body = useMemo(() => ({ nameEn: nameEn || null, nameAr: nameAr || null, source, groupBy, fields, filters: period ? { period } : {}, chart }),
    [nameEn, nameAr, source, groupBy, fields, period, chart]);
  useEffect(() => {
    if (!groupBy || fields.length === 0) return undefined;
    const h = setTimeout(() => {
      api.post<DatasetResult>('/reports/preview', body).then((r) => { setPreview(r); setPreviewError(null); }).catch((e: ApiError) => setPreviewError(e));
    }, 300);
    return () => clearTimeout(h);
  }, [body, groupBy, fields.length]);

  const save = async () => {
    setSaving(true);
    try {
      const r = await api.post<SavedReport>('/reports/saved', body);
      toast.success(t('rpt.b.saved'));
      onSaved(r.id, schedule !== 'none');
    } catch (e) { onError(e); } finally { setSaving(false); }
  };

  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t('rpt.b.title')} description={t('rpt.b.sub')} closeLabel={t('rpt.close')} size="xl"
      footer={<><Button variant="ghost" onClick={onClose}>{t('rpt.cancel')}</Button>
        <Button variant="primary" loading={saving} disabled={!nameEn.trim() && !nameAr.trim()} onClick={() => void save()} data-testid="rpt-builder-save">{t('rpt.b.save')}</Button></>}>
      <div className="grid grid-cols-1 lg:grid-cols-[280px_1fr] gap-5" data-testid="rpt-builder">
        <div className="flex flex-col gap-3">
          <Field label={t('rpt.b.source')}>{(id) => <Select id={id} value={source} onChange={(e) => pickSource(e.target.value)} data-testid="rpt-builder-source"
            options={defs.map((d) => ({ value: d.key, label: L(d) }))} />}</Field>
          <Field label={t('rpt.b.groupBy')}>{(id) => <Select id={id} value={groupBy} onChange={(e) => setGroupBy(e.target.value)} data-testid="rpt-builder-group"
            options={(def?.fields ?? []).filter((x) => x.groupable).map((x) => ({ value: x.key, label: L(x) }))} />}</Field>
          <fieldset><legend className="text-[13px] font-medium mb-1.5">{t('rpt.b.fields')}</legend>
            <div className="flex flex-wrap gap-1.5">{(def?.fields ?? []).filter((x) => x.measure).map((x) => {
              const on = fields.includes(x.key);
              return <button key={x.key} type="button" aria-pressed={on} className={`chip nodot ${on ? 'chip-green' : ''}`} data-testid={`rpt-field-${x.key}`}
                onClick={() => setFields(on ? fields.filter((k) => k !== x.key) : [...fields, x.key])}>{L(x)}</button>;
            })}</div></fieldset>
          <Field label={t('rpt.b.period')}>{(id) => <Select id={id} value={period} onChange={(e) => setPeriod(e.target.value)}
            options={[{ value: '', label: t('rpt.b.allTime') }, { value: '30d', label: t('rpt.p.30d') }, { value: 'qtr', label: t('rpt.p.qtr') }, { value: 'ytd', label: t('rpt.p.ytd') }]} />}</Field>
          <fieldset><legend className="text-[13px] font-medium mb-1.5">{t('rpt.b.chart')}</legend>
            <div className="seg" role="radiogroup" aria-label={t('rpt.b.chart')}>{CHARTS.map((c) => (
              <button key={c.id} type="button" role="radio" aria-checked={chart === c.id} className={chart === c.id ? 'on' : ''} onClick={() => setChart(c.id)} data-testid={`rpt-chart-${c.id}`}
                aria-label={t(`rpt.b.c.${c.id}`)} title={t(`rpt.b.c.${c.id}`)}><span className="ic" aria-hidden>{c.icon}</span></button>))}</div></fieldset>
          <Field label={t('rpt.b.schedule')}>{(id) => <Select id={id} value={schedule} onChange={(e) => setSchedule(e.target.value)}
            options={[{ value: 'none', label: t('rpt.sched.none') }, { value: 'weekly', label: t('rpt.sched.chipWeekly', { day: weekdayName(0, i18n.language), at: '08:00' }) },
              { value: 'monthly', label: t('rpt.sched.chipMonthly', { day: 1, at: '08:00' }) }]} />}</Field>
          <Field label={t('rpt.b.nameEn')}>{(id) => <Input id={id} value={nameEn} onChange={(e) => setNameEn(e.target.value)} data-testid="rpt-builder-name" dir="ltr" />}</Field>
          <Field label={t('rpt.b.nameAr')}>{(id) => <Input id={id} value={nameAr} onChange={(e) => setNameAr(e.target.value)} dir="rtl" />}</Field>
        </div>
        <div className="min-w-0">
          <div className="border border-[var(--border)] rounded-xl p-4 min-h-[360px]" data-testid="rpt-builder-preview" aria-live="polite">
            <div className="flex items-center justify-between mb-2"><h3 className="font-semibold text-[14px]">{t('rpt.b.preview')}</h3>
              {preview?.truncated && <Chip tone="amber" dot={false}>{t('rpt.b.truncated')}</Chip>}</div>
            {previewError ? <ScreenState kind="error" title={previewError.message} traceId={previewError.traceId} />
              : !preview ? <TableSkeleton rows={6} cols={3} /> : <ResultView result={preview} chart={chart} defs={defs} />}
          </div>
        </div>
      </div>
    </Modal>
  );
}
