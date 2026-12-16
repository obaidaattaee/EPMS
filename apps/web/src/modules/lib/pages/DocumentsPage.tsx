import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Eye, Files, Languages, Plus, Trash2, UploadCloud } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiList, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, IconButton, OverdueFlag, ScreenState, StatusChip, TableSkeleton, Tooltip, cn, toast, type ChipTone, type LifecycleStatus } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { perm } from '@epms/permissions';
import { useApiErrorToast } from '../../iam/lib';
import { ConfirmModal, useFmt } from '../../adm/components';
import { CategoryTile, DOC_STATUSES, DocLink, attestTone, qs, reviewDueSoon, statusFromSearch, useCatalog, useLabels } from '../lib';
import { FilterSelect, SavedViewsMenu, Toolbar, useDebounced, type Filters } from '../components';
import type { DocumentListItem } from '../types';

const STATUSES = DOC_STATUSES as readonly LifecycleStatus[];
const BAR: Record<string, string> = {
  draft: '#A8B3BC', in_review: '#E9A100', approved: '#016BF8', published: '#00A35C', under_revision: '#7B3FF2', retired: '#5C6C7A', archived: '#3D4F5B',
};
const TR_TONE: Record<string, ChipTone> = { current: 'green', outdated: 'amber', missing: 'outline', in_progress: 'grey', not_started: 'grey', not_required: 'outline' };

/** Documents workspace (M03 §7.4): every governed document across its lifecycle, within the reader's draft scope. */
export function DocumentsPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const fmt = useFmt();
  const lbl = useLabels();
  const onError = useApiErrorToast();
  const catalog = useCatalog();
  const cat = catalog.data;
  // The status filter lives in the URL (`?status=published`), so dashboard links filter and tiles update the address (FS-M17-3).
  const urlStatus = statusFromSearch(useSearch({ strict: false }) as { status?: unknown });
  const [f, setF] = useState<Filters>(() => (urlStatus ? { status: urlStatus } : {} as Filters));
  useEffect(() => { setF((x) => ((x.status ?? '') === urlStatus ? x : { ...x, status: urlStatus })); }, [urlStatus]);
  useEffect(() => {
    const want = f.status ?? '';
    if (want !== urlStatus) void navigate({ to: '/$page', params: { page: 'documents' }, search: want ? { status: want } : {}, replace: true });
  }, [f.status]); // eslint-disable-line react-hooks/exhaustive-deps
  const [q, setQ] = useState('');
  const [open, setOpen] = useState(false);
  const [del, setDel] = useState<DocumentListItem | null>(null);
  const [busy, setBusy] = useState(false);
  const dq = useDebounced(q);
  const set = (k: string, v: string) => setF((x) => ({ ...x, [k]: v }));

  const query = { view: 'documents', q: dq, status: f.status, type: f.type, owner: f.owner, translation: f.translation, overdue: f.overdue === 'true', reviewFrom: f.reviewFrom, reviewTo: f.reviewTo, sort: 'updated' };
  const path = `/lib/documents${qs(query)}`;
  const list = useApiList<DocumentListItem>(['lib', 'documents', path], path, 50);
  const counts = useApiQuery<Record<string, number>>(['lib', 'status-counts', path], `/lib/documents/status-counts${qs({ ...query, status: undefined })}`);
  const rows = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);
  const total = list.data?.pages[0]?.total ?? 0;
  // G-M13-5: attestation completion per listed document (M17 facts, the caller's dashboard scope); hidden without a dashboard scope.
  const { can } = useSession();
  const seesRates = can(perm('rpt.view', 'all', 'team', 'own_docs'));
  const rateIds = rows.filter((d) => d.attestationRequired && d.status === 'published').map((d) => d.id).slice(0, 200);
  const rates = useApiQuery<{ items: { documentId: string; completed: number; total: number; pct: number }[] }>(['rpt', 'doc-rates', rateIds.join(',')],
    `/reports/dashboard/document-rates?ids=${rateIds.join(',')}`, { enabled: seesRates && rateIds.length > 0, retry: false, staleTime: 60_000 });
  const rateOf = useMemo(() => new Map((rates.data?.items ?? []).map((r) => [r.documentId, r])), [rates.data]);
  const active = ['type', 'owner', 'translation'].filter((k) => f[k]).length + (f.overdue === 'true' ? 1 : 0) + (f.reviewFrom || f.reviewTo ? 1 : 0);
  const canEdit = !!cat?.abilities.edit;
  const canImport = !!cat?.abilities.import;
  const anyFilter = !!(dq || active || f.status);

  const remove = async () => {
    if (!del) return;
    setBusy(true);
    try {
      await api.delete(`/lib/documents/${del.id}`);
      toast.success(t('lib.ws.deleted'));
      setDel(null);
      await qc.invalidateQueries({ queryKey: ['lib'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Page title={t('nav.documents')} subtitle={t('lib.ws.sub')}>
      <div className="flex lg:grid lg:grid-cols-7 gap-3 overflow-x-auto pb-1" role="group" aria-label={t('lib.ws.statusTiles')} data-testid="status-tiles">
        {STATUSES.map((s) => {
          const on = f.status === s;
          return (
            <button key={s} type="button" aria-pressed={on} onClick={() => set('status', on ? '' : s)} data-status={s}
              className={cn('card lift p-3.5 text-start min-w-[140px] flex flex-col gap-2', on && '!border-[var(--brand)] ring-2 ring-[var(--brand-soft)]')}>
              <StatusChip status={s} />
              <span className="text-[28px] font-bold num leading-none">{counts.data?.[s] ?? '–'}</span>
              <span className="block h-1 rounded-full" style={{ background: BAR[s] }} aria-hidden />
            </button>
          );
        })}
      </div>

      <Card className="mt-4">
        <CardHeader title={t('lib.docs')} subtitle={t('lib.ws.cardSub')} icon={<Files />} count={list.data ? total : undefined}
          actions={canEdit ? (
            <div className="flex gap-2">
              {canImport && <Link to="/$page" params={{ page: 'import' }} className="btn btn-secondary btn-sm"><UploadCloud className="ic" aria-hidden />{t('lib.ws.import')}</Link>}
              <Button variant="primary" size="sm" icon={<Plus />} onClick={() => void navigate({ to: '/documents/new' })} data-testid="new-document">{t('lib.ws.new')}</Button>
            </div>
          ) : undefined} />
        <Toolbar q={q} onQ={setQ} placeholder={t('lib.ph')} filterCount={active} filtersOpen={open} onToggleFilters={() => setOpen(!open)}>
          <SavedViewsMenu screen="documents" current={{ ...f, q }} onApply={(v) => { setQ(v.q ?? ''); setF(v); }} />
        </Toolbar>
        {open && cat && (
          <div className="filter-panel" data-testid="filter-panel">
            <FilterSelect label={t('lib.col.type')} value={f.type ?? ''} onChange={(v) => set('type', v)} options={cat.types.map((x) => ({ value: x.code, label: lbl.L(x.nameEn, x.nameAr) }))} />
            <FilterSelect label={t('lib.col.owner')} value={f.owner ?? ''} onChange={(v) => set('owner', v)} options={cat.owners.map((x) => ({ value: x.id, label: lbl.L(x.nameEn, x.nameAr) }))} />
            <FilterSelect label={t('lib.col.translation')} value={f.translation ?? ''} onChange={(v) => set('translation', v)} options={['current', 'outdated', 'in_progress', 'missing'].map((x) => ({ value: x, label: t(`lib.tr.${x}`) }))} />
            <FilterSelect label={t('lib.col.nextReview')} value={f.overdue ?? ''} onChange={(v) => set('overdue', v)} options={[{ value: 'true', label: t('lib.ws.overdueOnly') }]} />
            <div className="field justify-end"><Button variant="ghost" size="sm" onClick={() => { setF({}); setQ(''); }}>{t('lib.reset')}</Button></div>
          </div>
        )}
        {list.isPending ? <TableSkeleton rows={8} cols={6} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
          anyFilter ? <ScreenState kind="empty" title={t('lib.ws.noRes.t')} description={t('lib.ws.noRes.d')} />
            : <ScreenState kind="empty" title={t('lib.ws.empty.t')} description={t('lib.ws.empty.d')} action={canEdit ? <Button variant="primary" icon={<Plus />} onClick={() => void navigate({ to: '/documents/new' })}>{t('lib.ws.new')}</Button> : undefined} />
        ) : (
          <>
            <div className="tbl-wrap">
              <table className="tbl" data-testid="documents-table">
                <caption className="sr-only">{t('lib.docs')}</caption>
                <thead><tr>
                  <th>{t('lib.col.title')}</th><th className="hidden xl:table-cell">{t('lib.col.owner')}</th><th>{t('lib.col.status')}</th><th className="hidden md:table-cell">{t('lib.col.version')}</th>
                  <th className="hidden lg:table-cell">{t('lib.col.translation')}</th><th className="hidden md:table-cell">{t('lib.col.nextReview')}</th><th className="hidden lg:table-cell">{t('lib.col.attestation')}</th>
                  <th><span className="sr-only">{t('common.actions')}</span></th>
                </tr></thead>
                <tbody>
                  {rows.map((d) => (
                    <tr key={d.id} className="cursor-pointer" onClick={() => void navigate({ to: '/documents/$code', params: { code: d.code } })} data-code={d.code}>
                      <td className="max-w-[360px]">
                        <div className="flex items-center gap-3">
                          <CategoryTile category={d.category} size="sm" />
                          <div className="min-w-0">
                            <DocLink doc={d} className="strong truncate block hover:underline">{lbl.title(d)}</DocLink>
                            <div className="id flex items-center gap-2">{d.code}{d.missingRequiredMetadata && <Chip tone="amber">{t('lib.missingMeta')}</Chip>}</div>
                          </div>
                        </div>
                      </td>
                      <td className="hidden xl:table-cell">{d.owner ? lbl.L(d.owner.nameEn, d.owner.nameAr) : '—'}{d.owner && !d.owner.active && <Chip tone="amber" className="ms-1">{t('lib.ownerInactive')}</Chip>}</td>
                      <td><StatusChip status={d.status} /></td>
                      <td className="hidden md:table-cell num">{d.versionLabel ? t('lib.versionN', { v: d.versionLabel }) : '—'}</td>
                      <td className="hidden lg:table-cell"><Chip tone={TR_TONE[d.translationStatus] ?? 'grey'} icon={<Languages />} dot={false}>{t(`lib.tr.${d.translationStatus}`, { defaultValue: d.translationStatus })}</Chip></td>
                      <td className="hidden md:table-cell">{d.overdue ? <span className="flex flex-col"><span>{d.nextReviewDate && fmt.day(d.nextReviewDate)}</span><OverdueFlag /></span>
                        : d.nextReviewDate ? (reviewDueSoon(d.nextReviewDate)
                          ? <span className="inline-flex items-center gap-1.5 c-warning font-semibold" data-testid="review-soon"><span className="dot-s bg-warning" aria-hidden />{fmt.day(d.nextReviewDate)}<span className="sr-only">{t('lib.ws.reviewSoon')}</span></span>
                          : fmt.day(d.nextReviewDate)) : '—'}</td>
                      <td className="hidden lg:table-cell">{rateOf.get(d.id) ? <span className={cn('num font-semibold', attestTone(rateOf.get(d.id)!.pct))} data-testid="att-rate">{`${rateOf.get(d.id)!.pct}%`}</span> : <span className="muted">—</span>}</td>
                      <td className="text-end whitespace-nowrap" onClick={(e) => e.stopPropagation()}>
                        <Tooltip content={t('lib.ws.open', { code: d.code })}><Link to="/documents/$code" params={{ code: d.code }} className="icon-btn" aria-label={t('lib.ws.open', { code: d.code })}><Eye className="ic" aria-hidden /></Link></Tooltip>
                        {d.canDelete && <IconButton label={t('lib.ws.delete', { code: d.code })} tone="danger" onClick={() => setDel(d)} data-testid={`delete-${d.code}`}><Trash2 /></IconButton>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="flex items-center justify-between gap-2 px-4 py-3 border-t border-[var(--border)] text-[12.5px] muted">
              <span>{t('lib.showingOf', { shown: rows.length, total })}</span>
              {list.hasNextPage && <Button size="sm" variant="secondary" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('common.loadMore')}</Button>}
            </div>
          </>
        )}
      </Card>

      <ConfirmModal open={!!del} title={t('lib.ws.deleteT')} body={t('lib.ws.delD')} confirmLabel={t('common.delete')} danger busy={busy} onConfirm={() => void remove()} onClose={() => setDel(null)}>
        {del && <p className="mt-2 strong">{lbl.title(del)} <span className="id">{del.code}</span></p>}
      </ConfirmModal>
    </Page>
  );
}
