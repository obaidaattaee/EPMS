import { useMemo, useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { Download, LibraryBig } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiList, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Card, CardHeader, PillTabs, ScreenState, StatusChip, Tag, TableSkeleton, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useFmt } from '../../adm/components';
import { CategoryTile, ClassificationChip, DocLink, FavouriteButton, fetchAllDocuments, qs, toCsv, useCatalog, useLabels } from '../lib';
import { useSession } from '../../../lib/session';
import { perm } from '@epms/permissions';
import { useApiErrorToast } from '../../iam/lib';
import { FilterSelect, SavedViewsMenu, Toolbar, useDebounced, type Filters } from '../components';
import type { DocumentListItem } from '../types';
import { AckStateChip, useAckStates } from '../../prt/lib';

const FILTER_KEYS = ['type', 'dept', 'cls', 'framework', 'status'] as const;

/** Policy Library (M03 §7.1): published (and, on request, retired) documents the reader may see. */
export function LibraryPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const fmt = useFmt();
  const lbl = useLabels();
  const catalog = useCatalog();
  const [f, setF] = useState<Filters>({ scope: 'mine' });
  const [q, setQ] = useState('');
  const [open, setOpen] = useState(false);
  const dq = useDebounced(q);
  const set = (k: string, v: string) => setF((x) => ({ ...x, [k]: v }));

  const query = { view: 'library', scope: f.scope, q: dq, category: f.category, type: f.type, dept: f.dept, cls: f.cls, framework: f.framework, status: f.status, favourites: f.favourites === 'true', effectiveFrom: f.effectiveFrom, effectiveTo: f.effectiveTo };
  const path = `/lib/documents${qs(query)}`;
  const list = useApiList<DocumentListItem>(['lib', 'documents', path], path, 50);
  const counts = useApiQuery<Record<string, number>>(['lib', 'cat-counts', path], `/lib/documents/category-counts${qs({ ...query, category: undefined })}`);
  const rows = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);
  const total = list.data?.pages[0]?.total ?? 0;
  const active = FILTER_KEYS.filter((k) => f[k]).length + (f.favourites === 'true' ? 1 : 0) + (f.effectiveFrom || f.effectiveTo ? 1 : 0);
  const cat = catalog.data;
  // My acknowledgment column (M12 §7.3): the latest request per document, from the portal.
  const acks = useAckStates();

  // G-M12-7: export of the filtered list (role-based: people who report on documents).
  const { can } = useSession();
  const canExport = can(perm('rpt.view', 'all')) || can(perm('doc.view_drafts'));
  const onError = useApiErrorToast();
  const [exporting, setExporting] = useState(false);
  const exportCsv = async () => {
    setExporting(true);
    try {
      const all = await fetchAllDocuments(path);
      const csv = toCsv([t('lib.col.id'), t('lib.col.title'), t('lib.col.type'), t('lib.col.department'), t('lib.col.status'), t('lib.col.version'), t('lib.col.effective'), t('lib.col.owner')],
        all.map((d) => [d.code, lbl.L(d.titleEn ?? d.code, d.titleAr), lbl.type(d.typeCode), lbl.dept(d.departmentCode), t(`status.${d.status}`, { defaultValue: d.status }),
          d.versionLabel, d.effectiveDate ? fmt.day(d.effectiveDate) : '', d.owner ? lbl.L(d.owner.nameEn, d.owner.nameAr) : '']));
      const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
      const a = document.createElement('a');
      a.href = url; a.download = `library-${new Date().toISOString().slice(0, 10)}.csv`; a.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (e) { onError(e); } finally { setExporting(false); }
  };

  const open_ = (d: DocumentListItem) => void navigate({ to: '/documents/$code', params: { code: d.code } });
  const apply = (v: Filters) => { setQ(v.q ?? ''); setF({ scope: v.scope ?? 'mine', ...v }); };

  return (
    <Page title={t('nav.library')} subtitle={t('lib.sub')}
      actions={<PillTabs label={t('lib.scope')} value={f.scope ?? 'mine'} onChange={(v) => set('scope', v)} items={[{ id: 'mine', label: t('lib.forMe') }, { id: 'all', label: t('lib.allPermitted') }]} />}>
      <div className="flex md:grid md:grid-cols-4 2xl:grid-cols-8 gap-3 overflow-x-auto pb-1" data-testid="category-tiles">
        {(cat?.categories ?? []).map((c) => {
          const on = f.category === c.id;
          return (
            <button key={c.id} type="button" aria-pressed={on} onClick={() => set('category', on ? '' : c.id)} data-category={c.key}
              className={cn('card lift p-3.5 text-start flex flex-col gap-3 min-w-[150px]', on && '!border-[var(--brand)] ring-2 ring-[var(--brand-soft)]')}>
              <CategoryTile category={c} />
              <div>
                <div className="font-semibold text-[13px] leading-tight">{lbl.L(c.nameEn, c.nameAr)}</div>
                <div className="text-[12px] muted mt-0.5">{t('lib.nDocs', { count: counts.data?.[c.id] ?? 0 })}</div>
              </div>
            </button>
          );
        })}
      </div>

      <Card className="mt-4">
        <CardHeader title={t('lib.docs')} subtitle={t('lib.docsSub')} icon={<LibraryBig />} count={list.data ? total : undefined} />
        <Toolbar q={q} onQ={setQ} placeholder={t('lib.ph')} filterCount={active} filtersOpen={open} onToggleFilters={() => setOpen(!open)}>
          <SavedViewsMenu screen="library" current={{ ...f, q }} onApply={apply} />
          {canExport && <Button variant="secondary" size="sm" icon={<Download />} loading={exporting} onClick={() => void exportCsv()} data-testid="library-export">{t('lib.export')}</Button>}
        </Toolbar>
        {open && cat && (
          <div className="filter-panel" data-testid="filter-panel">
            <FilterSelect label={t('lib.col.type')} value={f.type ?? ''} onChange={(v) => set('type', v)} options={cat.types.map((x) => ({ value: x.code, label: lbl.L(x.nameEn, x.nameAr) }))} />
            <FilterSelect label={t('lib.col.department')} value={f.dept ?? ''} onChange={(v) => set('dept', v)} options={cat.departments.map((x) => ({ value: x.code, label: lbl.L(x.nameEn, x.nameAr) }))} />
            <FilterSelect label={t('lib.col.classification')} value={f.cls ?? ''} onChange={(v) => set('cls', v)} options={cat.classifications.map((x) => ({ value: x.key, label: lbl.L(x.labelEn, x.labelAr) }))} />
            <FilterSelect label={t('lib.col.framework')} value={f.framework ?? ''} onChange={(v) => set('framework', v)} options={cat.frameworks.map((x) => ({ value: x.id, label: x.code }))} />
            <FilterSelect label={t('lib.col.status')} value={f.status ?? ''} onChange={(v) => set('status', v)} options={[{ value: 'published', label: t('status.published') }, { value: 'retired', label: t('status.retired') }]} />
            <FilterSelect label={t('lib.favourites')} value={f.favourites ?? ''} onChange={(v) => set('favourites', v)} options={[{ value: 'true', label: t('lib.favouritesOnly') }]} />
            <div className="field justify-end"><Button variant="ghost" size="sm" onClick={() => { setF({ scope: f.scope ?? 'mine' }); setQ(''); }}>{t('lib.reset')}</Button></div>
          </div>
        )}
        {list.isPending ? <TableSkeleton rows={8} cols={6} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
          <ScreenState kind="empty" title={t('lib.noRes.t')} description={t('lib.noRes.d')} />
        ) : (
          <>
            <div className="tbl-wrap max-md:hidden">
              <table className="tbl" data-testid="library-table">
                <caption className="sr-only">{t('lib.docs')}</caption>
                <thead><tr>
                  <th className="w-[44px]"><span className="sr-only">{t('lib.favourites')}</span></th><th>{t('lib.col.title')}</th><th className="hidden lg:table-cell">{t('lib.col.type')}</th>
                  <th className="hidden xl:table-cell">{t('lib.col.owner')}</th><th className="hidden lg:table-cell">{t('lib.col.version')}</th><th className="hidden lg:table-cell">{t('lib.col.effective')}</th>
                  <th>{t('lib.col.classification')}</th><th>{t('lib.col.status')}</th><th className="hidden sm:table-cell whitespace-normal min-w-[110px]">{t('lib.myAtt')}</th>
                </tr></thead>
                <tbody>
                  {rows.map((d) => (
                    <tr key={d.id} className="cursor-pointer" onClick={() => open_(d)} data-code={d.code}>
                      <td><FavouriteButton id={d.id} title={lbl.title(d)} on={d.favourite} /></td>
                      <td className="max-w-[260px] 2xl:max-w-[380px]">
                        <div className="flex items-center gap-3">
                          <CategoryTile category={d.category} size="sm" />
                          <div className="min-w-0">
                            <DocLink doc={d} className="strong truncate block hover:underline" title={lbl.L(d.summaryEn, d.summaryAr) || undefined}>{lbl.title(d)}</DocLink>
                            <div className="id">{d.code}</div>
                          </div>
                        </div>
                      </td>
                      <td className="hidden lg:table-cell"><Tag>{lbl.type(d.typeCode)}</Tag></td>
                      <td className="hidden xl:table-cell">{d.owner && <div className="flex items-center gap-2 min-w-0" title={lbl.L(d.owner.nameEn, d.owner.nameAr)}><Avatar name={lbl.L(d.owner.nameEn, d.owner.nameAr)} seed={d.owner.id} size="sm" /><span className="truncate hidden 2xl:inline">{lbl.L(d.owner.nameEn, d.owner.nameAr)}</span></div>}</td>
                      <td className="hidden lg:table-cell num">{d.versionLabel ? t('lib.versionN', { v: d.versionLabel }) : '—'}</td>
                      <td className="hidden lg:table-cell">{d.effectiveDate ? fmt.day(d.effectiveDate) : '—'}</td>
                      <td><ClassificationChip value={d.classification} /></td>
                      <td><StatusChip status={d.status} /></td>
                      <td className="hidden sm:table-cell"><AckStateChip state={acks.map.get(d.id)?.state} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <ul className="md:hidden divide-y divide-[var(--border)]" data-testid="library-cards">
              {rows.map((d) => (
                <li key={d.id} className="flex items-start gap-3 p-4">
                  <CategoryTile category={d.category} size="sm" />
                  <div className="min-w-0 flex-1">
                    <DocLink doc={d} className="strong block">{lbl.title(d)}</DocLink>
                    <div className="id mt-0.5">{d.code}</div>
                    <div className="flex flex-wrap gap-1.5 mt-2"><StatusChip status={d.status} /><ClassificationChip value={d.classification} />{acks.map.get(d.id) && <AckStateChip state={acks.map.get(d.id)?.state} />}</div>
                  </div>
                  <FavouriteButton id={d.id} title={lbl.title(d)} on={d.favourite} />
                </li>
              ))}
            </ul>
            <div className="flex items-center justify-between gap-2 px-4 py-3 border-t border-[var(--border)] text-[12.5px] muted">
              <span>{t('lib.showingOf', { shown: rows.length, total })}</span>
              {list.hasNextPage && <Button size="sm" variant="secondary" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('common.loadMore')}</Button>}
            </div>
          </>
        )}
      </Card>
    </Page>
  );
}
