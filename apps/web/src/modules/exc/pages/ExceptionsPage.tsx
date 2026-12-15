import { useMemo, useState } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { AlarmClock, Download, FileWarning, Flag, Grid3x3, Hourglass, Search, ShieldCheck, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiList, useApiQuery, type UnitDto } from '@epms/api-client';
import { Button, Card, CardHeader, Input, KpiSkeleton, KpiTile, ScreenState, Select, TableSkeleton } from '@epms/ui';
import { download } from '../../adm/lib';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useNum } from '../../pub/lib';
import { EXC_KEY, ExcRiskMatrix, REGISTER_PAGE, RiskLegend, registerFilter, type RegSearch } from '../lib';
import { RegisterTable } from '../RegisterTable';
import type { ExcKpis, ExcRow, ExcStatus, RiskCell } from '../types';

const STATUSES: readonly ExcStatus[] = ['pending', 'approved', 'expired', 'rejected', 'closed', 'revoked'];
const RISKS = ['critical', 'high', 'medium', 'low'] as const;

/**
 * Exceptions register (M14 §7.2): KPIs, the clickable 5 × 5 matrix (open exceptions per cell, `?cell=l-i` filters the table), all
 * exceptions sorted by risk score, status filter, search and CSV export of exactly the filtered rows (audited on the server).
 */
export function ExceptionsPage() {
  const { t } = useTranslation();
  const num = useNum();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const [exporting, setExporting] = useState(false);
  const search = useSearch({ from: '/$page' }) as RegSearch;
  const [needle, setNeedle] = useState('');
  const set = (patch: Partial<RegSearch>) => void navigate({ to: '/$page', params: { page: 'exceptions' }, search: (s: RegSearch) => ({ ...s, ...patch }), replace: true });

  const cell = /^([1-5])-([1-5])$/.exec(search.cell ?? '');
  const selected: [number, number] | null = cell ? [Number(cell[1]), Number(cell[2])] : null;
  const filter = registerFilter(search, needle);
  const L = useBilingual();
  const [docText, setDocText] = useState(search.document ?? '');

  const kpis = useApiQuery<ExcKpis>([...EXC_KEY, 'kpis'], '/exceptions/kpis');
  const matrix = useApiQuery<{ cells: RiskCell[] }>([...EXC_KEY, 'matrix'], '/exceptions/matrix');
  const units = useApiQuery<UnitDto[]>(['iam', 'org-units'], '/iam/org-units', { staleTime: 300_000 });
  const list = useApiList<ExcRow>([...EXC_KEY, 'register', filter], `/exceptions${filter ? `?${filter}` : ''}`, REGISTER_PAGE);
  const rows = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);
  const total = list.data?.pages[0]?.total;
  const anyFilter = !!(selected || search.status || search.risk || search.department || search.document);
  const k = kpis.data;

  return (
    <div className="page" data-testid="exc-register">
      <div className="page-h"><div><h2 className="page-title">{t('exc.reg.title')}</h2><p className="page-sub">{t('exc.reg.sub')}</p></div></div>
      <div className="grid grid-cols-1 xl:grid-cols-[1fr_380px] gap-4">
        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4 content-start" data-testid="exc-kpis">
          {!k ? Array.from({ length: 4 }, (_, n) => <KpiSkeleton key={n} />) : <>
            <KpiTile label={t('exc.k.active')} value={num(k.active)} icon={<ShieldCheck />} tone="green" spark={k.sparkActive} />
            <KpiTile label={t('exc.k.pending')} value={num(k.pending)} icon={<Hourglass />} tone="amber" />
            <KpiTile label={t('exc.k.expiring')} value={num(k.expiring30)} icon={<AlarmClock />} tone="amber" />
            <KpiTile label={t('exc.k.expired')} value={num(k.expired)} icon={<Flag />} tone="red" />
          </>}
        </div>
        <Card>
          <CardHeader icon={<Grid3x3 />} title={t('exc.matrix.title')} subtitle={t('exc.matrix.sub')} />
          <div className="card-b !pt-2">
            {matrix.isPending ? <TableSkeleton rows={5} cols={5} /> : (
              <ExcRiskMatrix cells={matrix.data?.cells ?? []} selected={selected}
                onPick={(l, i) => set({ cell: selected && selected[0] === l && selected[1] === i ? undefined : `${l}-${i}` })} />
            )}
            <RiskLegend />
          </div>
        </Card>
      </div>

      <Card className="mt-4">
        <CardHeader icon={<FileWarning />} title={t('exc.reg.all')} count={total !== undefined ? num(total) : undefined}
          subtitle={selected ? t('exc.reg.cellFilter', { l: selected[0], i: selected[1] }) : t('exc.reg.sorted')}
          actions={<Button variant="secondary" size="sm" disabled={exporting} data-testid="exc-export" onClick={() => {
            setExporting(true);
            download(`/exceptions/export?${filter}`, `exceptions-${new Date().toISOString().slice(0, 10).replaceAll('-', '')}.csv`).catch(onError).finally(() => setExporting(false));
          }}><Download className="ic" aria-hidden />{t('exc.reg.export')}</Button>} />
        <div className="flex flex-wrap items-center gap-2 px-5 pb-3">
          <div className="relative flex-1 min-w-[200px]">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted" aria-hidden />
            <Input className="ps-9" inputSize="sm" value={needle} onChange={(e) => setNeedle(e.target.value)} placeholder={t('exc.reg.search')} aria-label={t('exc.reg.search')} data-testid="exc-search" />
          </div>
          <Select className="input-sm w-auto" aria-label={t('exc.f.status')} value={search.status ?? ''} onChange={(e) => set({ status: e.target.value || undefined })} data-testid="exc-status-filter"
            options={[{ value: '', label: t('exc.reg.anyStatus') }, ...STATUSES.map((s) => ({ value: s, label: t(`exc.status.${s}`) }))]} />
          <Select className="input-sm w-auto" aria-label={t('exc.f.risk')} value={search.risk ?? ''} onChange={(e) => set({ risk: e.target.value || undefined })} data-testid="exc-risk-filter"
            options={[{ value: '', label: t('exc.reg.anyRisk') }, ...RISKS.map((r) => ({ value: r, label: t(`exc.risk.${r}`) }))]} />
          <Select className="input-sm w-auto max-w-[220px]" aria-label={t('exc.f.department')} value={search.department ?? ''} onChange={(e) => set({ department: e.target.value || undefined })} data-testid="exc-dept-filter"
            options={[{ value: '', label: t('exc.reg.anyDepartment') }, ...(units.data ?? []).map((u) => ({ value: u.code, label: L(u.en, u.ar) }))]} />
          <form className="w-[150px]" onSubmit={(e) => { e.preventDefault(); set({ document: docText.trim() || undefined }); }}>
            <Input inputSize="sm" dir="ltr" value={docText} onChange={(e) => setDocText(e.target.value)} onBlur={() => set({ document: docText.trim() || undefined })}
              placeholder={t('exc.reg.documentCode')} aria-label={t('exc.f.document')} data-testid="exc-doc-filter" />
          </form>
          {anyFilter && (
            <Button variant="ghost" size="sm" onClick={() => { setDocText(''); set({ cell: undefined, status: undefined, risk: undefined, department: undefined, document: undefined }); }} data-testid="exc-clear"><X className="ic" aria-hidden />{t('exc.reg.clear')}</Button>
          )}
        </div>
        {list.isPending ? <TableSkeleton rows={6} cols={7} />
          : list.error ? <ScreenState kind={list.error.status === 403 ? 'forbidden' : 'error'} traceId={list.error.traceId} onRetry={() => void list.refetch()} />
          : rows.length === 0 ? <ScreenState kind="empty" title={t('exc.reg.empty')} description={t('exc.reg.emptyD')} />
          : <>
            <RegisterTable rows={rows} />
            {list.hasNextPage && <div className="flex justify-center p-3"><Button size="sm" variant="secondary" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()} data-testid="exc-more">{t('common.loadMore')}</Button></div>}
          </>}
      </Card>
    </div>
  );
}
