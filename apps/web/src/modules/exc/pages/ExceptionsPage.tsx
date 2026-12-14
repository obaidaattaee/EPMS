import { useState } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { AlarmClock, Download, FileWarning, Flag, Grid3x3, Hourglass, Search, ShieldCheck, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Input, KpiSkeleton, KpiTile, ScreenState, Select, TableSkeleton } from '@epms/ui';
import { download } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { useNum } from '../../pub/lib';
import { EXC_KEY, ExcRiskMatrix, RiskLegend } from '../lib';
import { RegisterTable } from '../RegisterTable';
import type { ExcKpis, ExcPage, ExcStatus, RiskCell } from '../types';

type RegSearch = { cell?: string; status?: string };
const STATUSES: readonly ExcStatus[] = ['pending', 'approved', 'expired', 'rejected', 'closed', 'revoked'];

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
  const params = new URLSearchParams();
  if (selected) { params.set('l', String(selected[0])); params.set('i', String(selected[1])); params.set('status', search.status ?? 'approved,pending'); }
  else if (search.status) params.set('status', search.status);
  if (needle.trim()) params.set('q', needle.trim());
  const filter = params.toString();
  params.set('limit', '200');

  const kpis = useApiQuery<ExcKpis>([...EXC_KEY, 'kpis'], '/exceptions/kpis');
  const matrix = useApiQuery<{ cells: RiskCell[] }>([...EXC_KEY, 'matrix'], '/exceptions/matrix');
  const list = useApiQuery<ExcPage>([...EXC_KEY, 'register', filter], `/exceptions?${params}`);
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
        <CardHeader icon={<FileWarning />} title={t('exc.reg.all')} count={list.data ? num(list.data.total) : undefined}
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
          {(selected || search.status) && (
            <Button variant="ghost" size="sm" onClick={() => set({ cell: undefined, status: undefined })} data-testid="exc-clear"><X className="ic" aria-hidden />{t('exc.reg.clear')}</Button>
          )}
        </div>
        {list.isPending ? <TableSkeleton rows={6} cols={7} />
          : list.error ? <ScreenState kind={list.error.status === 403 ? 'forbidden' : 'error'} traceId={list.error.traceId} onRetry={() => void list.refetch()} />
          : list.data.items.length === 0 ? <ScreenState kind="empty" title={t('exc.reg.empty')} description={t('exc.reg.emptyD')} />
          : <RegisterTable rows={list.data.items} />}
      </Card>
    </div>
  );
}
