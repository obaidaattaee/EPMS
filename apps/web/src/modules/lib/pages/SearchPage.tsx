import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { Languages, Search } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, useApiList } from '@epms/api-client';
import { Button, Callout, Card, Checkbox, Chip, Input, ScreenState, StatusChip, TableSkeleton } from '@epms/ui';
import { Page } from '../../../pages/system';
import { CategoryTile, qs, useCatalog, useLabels } from '../lib';
import { useDebounced } from '../components';
import { Highlighted } from '../highlight';
import type { SearchHit, SearchParams, SearchResult } from '../types';
import { ControlResults } from '../../cmp/search';


const FACETS = [['type', 'type', 'lib.facet.type'], ['category', 'cat', 'lib.facet.category'], ['language', 'lang', 'lib.facet.language']] as const;

/** Search results (M03 §7.2): permission-filtered full-text search across titles, clauses and attachments. */
export function SearchPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const lbl = useLabels();
  const catalog = useCatalog().data;
  const params = useSearch({ from: '/search' }) as SearchParams;
  const [text, setText] = useState(params.q ?? '');
  const dq = useDebounced(text.trim());
  useEffect(() => { setText(params.q ?? ''); }, [params.q]);
  useEffect(() => {
    if (dq !== (params.q ?? '')) void navigate({ to: '/search', search: { ...params, q: dq || undefined }, replace: true });
  }, [dq]); // eslint-disable-line react-hooks/exhaustive-deps

  const q = params.q ?? '';
  const path = `/lib/search${qs({ q, type: params.type, cat: params.cat, lang: params.lang })}`;
  const list = useApiList<SearchHit>(['lib', 'search', path], path, 20);
  const hits = useMemo(() => list.data?.pages.flatMap((p) => p.items) ?? [], [list.data]);
  const first = list.data?.pages[0] as unknown as SearchResult | undefined;
  const unavailable = list.error instanceof ApiError && list.error.status === 503;

  const toggle = (param: 'type' | 'cat' | 'lang', key: string) => {
    const cur = params[param] ?? [];
    const next = cur.includes(key) ? cur.filter((x) => x !== key) : [...cur, key];
    void navigate({ to: '/search', search: { ...params, [param]: next.length ? next : undefined }, replace: true });
  };
  const facetLabel = (facet: string, key: string) => {
    if (facet === 'type') return lbl.type(key);
    if (facet === 'language') return t(`lib.lang.${key}`, { defaultValue: key });
    const c = catalog?.categories.find((x) => x.id === key);
    return c ? lbl.L(c.nameEn, c.nameAr) : key;
  };

  return (
    <Page title={t('nav.search')}>
      <Card className="p-4">
        <form role="search" className="flex flex-wrap items-center gap-3" onSubmit={(e) => { e.preventDefault(); void navigate({ to: '/search', search: { ...params, q: text.trim() || undefined } }); }}>
          <div className="relative flex-1 min-w-[240px]">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-4 muted pointer-events-none" aria-hidden />
            <Input type="search" value={text} onChange={(e) => setText(e.target.value)} placeholder={t('lib.search.ph')} aria-label={t('lib.search.ph')}
              className="ps-11 !h-14 !text-[16px]" autoFocus data-testid="search-input" />
          </div>
          <Chip tone="sky" icon={<Languages />} dot={false}>{t('lib.search.norm')}</Chip>
          <Button type="submit" variant="primary" size="lg" icon={<Search />}>{t('common.search')}</Button>
        </form>
      </Card>

      <div className="grid lg:grid-cols-[240px_1fr] gap-4 mt-4">
        <aside className="flex flex-col gap-4" aria-label={t('lib.filters')}>
          {FACETS.map(([facet, param, labelKey]) => {
            const buckets = first?.facets?.[facet] ?? [];
            const selected = params[param] ?? [];
            if (!q || (!buckets.length && !selected.length)) return null;
            return (
              <Card key={facet} className="p-4">
                <fieldset>
                  <legend className="font-semibold text-[13px] mb-2">{t(labelKey)}</legend>
                  <div className="flex flex-col gap-2" data-facet={facet}>
                    {buckets.map((b) => (
                      <Checkbox key={b.key} className="w-full [&>span]:flex-1" checked={selected.includes(b.key)} onChange={() => toggle(param, b.key)}
                        label={<span className="flex-1 flex justify-between gap-2"><span>{facetLabel(facet, b.key)}</span><span className="muted num">{b.count}</span></span>} />
                    ))}
                  </div>
                </fieldset>
              </Card>
            );
          })}
        </aside>

        <section aria-live="polite">
          {q && <ControlResults q={q} />}
          {!q ? <Card><ScreenState kind="empty" title={t('lib.search.start.t')} description={t('lib.search.start.d')} /></Card>
            : unavailable ? <Callout icon={<Search />}><span role="alert">{t('lib.search.unavailable')}</span> <Link to="/$page" params={{ page: 'library' }} className="link">{t('lib.search.browse')}</Link></Callout>
            : list.isPending ? <Card><TableSkeleton rows={5} cols={2} /></Card>
            : list.error ? <Card><ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /></Card>
            : hits.length === 0 ? <Card><ScreenState kind="empty" title={t('lib.search.noRes.t')} description={t('lib.search.noRes.d')} /></Card>
            : (
              <>
                {first?.degraded && <Callout icon={<Search />} className="mb-3"><span data-testid="search-degraded">{t('lib.search.degraded')}</span></Callout>}
                <p className="text-[13px] text-2 mb-3" data-testid="search-count">{t('lib.search.results', { count: first?.total ?? hits.length, q })}</p>
                <Card>
                  <ul className="divide-y divide-[var(--border)]" data-testid="search-results">
                    {hits.map((h) => <ResultRow key={h.id} hit={h} />)}
                  </ul>
                </Card>
                {list.hasNextPage && <div className="mt-3 text-center"><Button variant="secondary" loading={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>{t('common.loadMore')}</Button></div>}
              </>
            )}
        </section>
      </div>
    </Page>
  );
}

function ResultRow({ hit }: { hit: SearchHit }) {
  const { t } = useTranslation();
  const lbl = useLabels();
  const pct = Math.round(hit.relevance * 100);
  return (
    <li data-code={hit.code}>
      <Link to="/documents/$code" params={{ code: hit.code }} hash={hit.clause ? `c${hit.clause.number}` : undefined}
        className="flex items-start gap-3 p-4 hover:bg-[var(--surface-2)] focus-visible:bg-[var(--surface-2)]">
        <CategoryTile category={hit.category} />
        <div className="min-w-0 flex-1">
          <div className="flex items-center gap-2 flex-wrap">
            <span className="font-semibold">{hit.titleHtml ? <Highlighted html={hit.titleHtml} /> : lbl.title(hit)}</span>
            <StatusChip status={hit.status} />
          </div>
          <div className="text-[12.5px] muted mt-0.5">
            <span className="id">{hit.code}</span> · {lbl.type(hit.typeCode)}{hit.versionLabel ? <> · {t('lib.versionN', { v: hit.versionLabel })}</> : null} · {lbl.dept(hit.departmentCode)}
          </div>
          {(hit.snippetHtml || hit.attachmentName) && (
            <p className="text-[13px] text-2 mt-1.5">
              {hit.clause && <b className="text-[var(--success-ink)] me-1.5">{t('lib.search.clause', { n: hit.clause.number })}</b>}
              {hit.attachmentName && !hit.clause && <b className="me-1.5">{t('lib.search.attachment', { name: hit.attachmentName })}</b>}
              {hit.snippetHtml && <Highlighted html={hit.snippetHtml} />}
            </p>
          )}
        </div>
        {/* The fallback search has no scores (relevance 0): no empty "0%" bar then (FS-M03-2). */}
        {pct > 0 && (
          <div className="hidden sm:block w-[110px] shrink-0 text-end">
            <div className="text-[11.5px] muted">{t('lib.search.relevance', { n: pct })}</div>
            <div className="bar mt-1" aria-hidden><span className="bg-success" style={{ width: `${pct}%` }} /></div>
          </div>
        )}
      </Link>
    </li>
  );
}
