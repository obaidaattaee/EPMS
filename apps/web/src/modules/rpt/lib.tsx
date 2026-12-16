import { useState, type ReactNode } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { Download, ExternalLink, FileSpreadsheet, FileText, Table2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery, type ApiError } from '@epms/api-client';
import { Button, Card, CardHeader, Drawer, DropdownMenu, ScreenState, Skeleton, TableSkeleton, toast } from '@epms/ui';
import { download } from '../adm/lib';
import { useApiErrorToast } from '../iam/lib';
import type { Cell, DepartmentBar, DrillDto, ExportJob, PeriodKey, ScopeKind } from './types';

export const RPT_KEY = ['rpt'] as const;
export const PERIODS: readonly PeriodKey[] = ['30d', 'qtr', 'ytd'];

/** Fixed chart colours (DESIGN.md palette and status colours). */
export const C = {
  green: '#00A35C', greenDark: '#00684A', teal: '#00869B', amber: '#E9A100', red: '#DB3030', blue: '#016BF8', violet: '#7B3FF2', grey: '#A8B3BC',
  slate: '#5C6C7A', ink: '#3D4F5B', pink: '#F06BB8',
} as const;
/** Series colours in fixed order (DESIGN.md chart palette). */
export const CHART_COLORS = ['#00684A', '#016BF8', '#00A35C', '#7B3FF2', '#FA6E39', '#F06BB8', '#A8B3BC', '#3D4F9F'] as const;
export const STATUS_COLOR: Record<string, string> = {
  published: C.green, in_review: C.amber, approved: C.blue, draft: C.grey, under_revision: C.violet, retired: C.slate, archived: C.ink,
};
export const RISK_COLOR: Record<string, string> = { low: '#00A35C', medium: '#E9A100', high: '#DB3030', critical: '#970606' };
export const CLASS_COLOR: Record<string, string> = { public: C.teal, internal: C.greenDark, confidential: C.amber, restricted: C.red };

/** Key of the aggregated "Others" bar (not drillable). */
export const OTHERS_KEY = '__others';

/**
 * FS-M17-9: at most `n` bars. A long list (a manager's team by person, many departments) keeps the rows that need attention most
 * (most overdue, then least completed) and folds the rest into one "Others" bar with the summed counts.
 */
export function topBars(items: DepartmentBar[], n: number, othersLabel: (count: number) => string): DepartmentBar[] {
  if (items.length <= n) return items;
  const ranked = [...items].sort((a, b) => b.overduePct - a.overduePct || a.completedPct - b.completedPct || a.label.localeCompare(b.label));
  const keep = ranked.slice(0, n - 1);
  const rest = ranked.slice(n - 1);
  const sum = (k: 'completed' | 'inProgress' | 'overdue') => rest.reduce((t, x) => t + x[k], 0);
  const completed = sum('completed'), inProgress = sum('inProgress'), overdue = sum('overdue');
  const total = completed + inProgress + overdue;
  const pct = (v: number) => (total === 0 ? 0 : Math.round((v * 1000) / total) / 10);
  return [...keep, { key: OTHERS_KEY, label: othersLabel(rest.length), completed, inProgress, overdue, total,
    completedPct: pct(completed), inProgressPct: pct(inProgress), overduePct: pct(overdue) }];
}

/** Heatmap / bar colour by attestation %: < 60 red, 60–74 amber, ≥ 75 dark green (mockup `pctColor`). */
export const pctColor = (v: number) => (v < 60 ? C.red : v < 75 ? C.amber : C.greenDark);
/** White text on cells above 80 %. */
export const pctInk = (v: number) => (v > 80 || v < 60 ? '#fff' : '#001E2B');

export interface ReportSearch { period?: PeriodKey; scope?: ScopeKind; section?: string; export?: string }

/** Period and scope from the URL (`?period=ytd&scope=team`), so a refresh or a shared link keeps them. */
export function useReportParams(page: string) {
  const search = useSearch({ from: '/$page' }) as ReportSearch;
  const navigate = useNavigate();
  const period: PeriodKey = search.period && PERIODS.includes(search.period) ? search.period : 'ytd';
  const set = (patch: Partial<ReportSearch>) =>
    void navigate({ to: '/$page', params: { page }, search: (s: ReportSearch) => ({ ...s, ...patch }), replace: true });
  return { period, scope: search.scope, section: search.section, exportId: search.export, set };
}

export const qs = (o: Record<string, string | number | undefined | null>) => {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(o)) if (v !== undefined && v !== null && v !== '') p.set(k, String(v));
  const s = p.toString();
  return s ? `?${s}` : '';
};

/** Latin digits in both languages (NFR-LOC-01 default). */
export function useFmt() {
  const { i18n } = useTranslation();
  const loc = i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en';
  const nf = new Intl.NumberFormat(loc, { maximumFractionDigits: 1 });
  const mf = new Intl.DateTimeFormat(loc, { month: 'short' });
  const myf = new Intl.DateTimeFormat(loc, { month: 'short', year: 'numeric' });
  const df = new Intl.DateTimeFormat(loc, { dateStyle: 'medium' });
  return {
    num: (n: number) => nf.format(n),
    pct: (n: number) => `${nf.format(n)}%`,
    month: (ym: string) => mf.format(new Date(`${ym}-01T00:00:00`)),
    monthYear: (ym: string) => myf.format(new Date(`${ym}-01T00:00:00`)),
    date: (d: string) => df.format(new Date(d.length === 10 ? `${d}T00:00:00` : d)),
    rel: (iso: string) => {
      const mins = Math.round((Date.now() - new Date(iso).getTime()) / 60000);
      const rtf = new Intl.RelativeTimeFormat(loc, { numeric: 'auto' });
      if (Math.abs(mins) < 60) return rtf.format(-mins, 'minute');
      if (Math.abs(mins) < 60 * 24) return rtf.format(-Math.round(mins / 60), 'hour');
      return rtf.format(-Math.round(mins / 1440), 'day');
    },
  };
}

/** A cell for tables and "View data": numbers with Latin digits, ISO dates short, booleans as ✓. */
export function useCell() {
  const f = useFmt();
  return (v: Cell | undefined) => (v === null || v === undefined ? '—' : typeof v === 'number' ? f.num(v) : typeof v === 'boolean' ? (v ? '✓' : '—')
    : /^\d{4}-\d{2}-\d{2}T/.test(v) ? f.date(v) : /^\d{4}-\d{2}-\d{2}$/.test(v) ? f.date(v) : v);
}

/** Accessible data alternative for a chart (M17 cross-cutting): a collapsed table under the chart. */
export function DataAlt({ columns, rows, label }: { columns: readonly string[]; rows: readonly (readonly (Cell | undefined)[])[]; label: string }) {
  const { t } = useTranslation();
  const cell = useCell();
  return (
    <details className="mt-2 text-[12.5px]" data-testid="rpt-data-alt">
      <summary className="cursor-pointer muted inline-flex items-center gap-1"><Table2 className="ic" aria-hidden />{t('rpt.viewData')}</summary>
      <div className="tbl-wrap mt-2 max-h-72 overflow-auto">
        <table className="tbl"><caption className="sr-only">{label}</caption>
          <thead><tr>{columns.map((c) => <th key={c} scope="col">{c}</th>)}</tr></thead>
          <tbody>{rows.map((r, i) => <tr key={i}>{r.map((v, j) => <td key={j} className="num">{cell(v)}</td>)}</tr>)}</tbody>
        </table>
      </div>
    </details>
  );
}

/** Per-widget states (never one page spinner): skeleton, inline error with retry, empty "No data for this period". */
export function WidgetState<T>({ query, empty, children, rows = 4 }: { query: { isPending: boolean; error: ApiError | null; data: T | undefined; refetch: () => unknown };
  empty?: (d: T) => boolean; children: (d: T) => ReactNode; rows?: number }) {
  const { t } = useTranslation();
  if (query.isPending) return <div className="card-b"><TableSkeleton rows={rows} cols={3} /></div>;
  if (query.error) return <ScreenState kind={query.error.status === 403 ? 'forbidden' : 'error'} traceId={query.error.traceId} onRetry={() => void query.refetch()} />;
  if (query.data === undefined) return <div className="card-b"><Skeleton className="h-24" /></div>;
  if (empty?.(query.data)) return <ScreenState kind="empty" title={t('rpt.empty')} description={t('rpt.emptyD')} />;
  return <>{children(query.data)}</>;
}

/** Async export (RPT-02): POST → "Export is being prepared" → poll the job → download. */
export function useExport() {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [busy, setBusy] = useState(false);
  const run = async (target: string, format: 'pdf' | 'xlsx' | 'csv', extra: { period?: string; scope?: string } = {}) => {
    setBusy(true);
    try {
      let job = await api.post<ExportJob>('/reports/exports', { target, format, period: extra.period, scope: extra.scope });
      toast.info(t('rpt.export.preparing'));
      for (let i = 0; i < 120 && job.status !== 'ready' && job.status !== 'failed'; i++) {
        await new Promise((r) => setTimeout(r, i < 5 ? 600 : 1500));
        job = await api.get<ExportJob>(`/reports/exports/${job.id}`);
      }
      if (job.status !== 'ready') { toast.error(t(job.error === 'pdf_unavailable' ? 'rpt.export.pdfUnavailable' : 'rpt.export.failed')); return; }
      await download(`/reports/exports/${job.id}/file`, job.fileName ?? `export.${format}`);
      toast.success(t('rpt.export.ready'));
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return { run, busy };
}

export function ExportMenu({ onPick, busy, label, variant = 'primary' }: { onPick: (f: 'pdf' | 'xlsx' | 'csv') => void; busy?: boolean; label?: string; variant?: 'primary' | 'secondary' | 'on-dark' }) {
  const { t } = useTranslation();
  return (
    <DropdownMenu trigger={<Button variant={variant} size="sm" loading={busy} data-testid="rpt-export"><Download className="ic" aria-hidden />{label ?? t('rpt.export.label')}</Button>}
      sections={[{ items: [
        { id: 'pdf', label: t('rpt.export.pdf'), icon: <FileText />, onSelect: () => onPick('pdf') },
        { id: 'xlsx', label: t('rpt.export.xlsx'), icon: <FileSpreadsheet />, onSelect: () => onPick('xlsx') },
        { id: 'csv', label: t('rpt.export.csv'), icon: <Table2 />, onSelect: () => onPick('csv') },
      ] }]} />
  );
}

export interface DrillTarget { section: string; widget: string; key: string; title: string }

/** Drill-down drawer: the rows under a clicked bar, cell, slice or bubble, paginated, with "Open full list" and Export CSV. */
export function DrillDrawer({ target, onClose, period, scope }: { target: DrillTarget | null; onClose: () => void; period: string; scope?: string }) {
  const { t } = useTranslation();
  const cell = useCell();
  const f = useFmt();
  const [page, setPage] = useState(1);
  const dash = target?.section === 'dashboard';
  const path = target ? (dash ? `/reports/dashboard/drill${qs({ widget: target.widget, key: target.key, page, period, scope })}`
    : `/reports/analytics/${target.section}/drill${qs({ widget: target.widget, key: target.key, page, period })}`) : '';
  const q = useApiQuery<DrillDto>([...RPT_KEY, 'drill', path], path, { enabled: !!target });
  const exp = useExport();
  const pages = q.data ? Math.max(1, Math.ceil(q.data.total / q.data.pageSize)) : 1;
  return (
    <Drawer open={!!target} onOpenChange={(o) => { if (!o) { onClose(); setPage(1); } }} title={target?.title ?? ''} closeLabel={t('rpt.close')}
      footer={target && <>
        {q.data?.link && <a href={q.data.link} className="btn btn-ghost btn-sm" data-testid="rpt-drill-full"><ExternalLink className="ic" aria-hidden />{t('rpt.drill.full')}</a>}
        <Button size="sm" loading={exp.busy} data-testid="rpt-drill-export" onClick={() => void exp.run(`drill:${target.section}:${target.widget}:${target.key}`, 'csv', { period, scope })}>
          <Download className="ic" aria-hidden />{t('rpt.export.csv')}</Button>
      </>}>
      <div data-testid="rpt-drill">
        <WidgetState query={q} empty={(d) => d.rows.length === 0}>
          {(d) => <>
            <p className="muted text-[12.5px] mb-2" data-testid="rpt-drill-total">{t('rpt.drill.total', { n: f.num(d.total) })}</p>
            <div className="tbl-wrap"><table className="tbl">
              <thead><tr>{d.columns.map((c) => <th key={c} scope="col">{t(`rpt.col.${c}`, { defaultValue: c })}</th>)}</tr></thead>
              <tbody>{d.rows.map((r, i) => <tr key={i}>{r.map((v, j) => <td key={j}>{typeof v === 'string' && d.columns[j] === 'status' ? t(`rpt.st.${v}`, { defaultValue: v }) : cell(v)}</td>)}</tr>)}</tbody>
            </table></div>
            {pages > 1 && <div className="flex items-center justify-between mt-3">
              <Button size="sm" variant="ghost" disabled={page <= 1} onClick={() => setPage(page - 1)}>{t('rpt.drill.prev')}</Button>
              <span className="muted text-[12px] num">{f.num(page)} / {f.num(pages)}</span>
              <Button size="sm" variant="ghost" disabled={page >= pages} onClick={() => setPage(page + 1)}>{t('rpt.drill.next')}</Button>
            </div>}
          </>}
        </WidgetState>
      </div>
    </Drawer>
  );
}

/** A card with a header and an optional chart data alternative. */
export function WidgetCard({ title, sub, icon, tone, actions, children, className, testId }: { title: ReactNode; sub?: ReactNode; icon?: ReactNode; tone?: string;
  actions?: ReactNode; children: ReactNode; className?: string; testId?: string }) {
  return (
    <Card className={className} data-testid={testId}>
      <CardHeader title={title} subtitle={sub} icon={icon} tone={tone} actions={actions} />
      <div className="card-b !pt-1">{children}</div>
    </Card>
  );
}

/** A signed KPI delta ("+4", "−1"), isolated left-to-right so Arabic doesn't render it as "4+" (FS-M17-10). */
export function signedDelta(delta: number, num: (n: number) => string): string {
  return `\u2066${delta > 0 ? '+' : delta < 0 ? '−' : ''}${num(Math.abs(delta))}\u2069`;
}

