import { useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { Link, useParams, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, CheckCheck, Eye, EyeOff, Languages, Lock, Sparkles, TriangleAlert } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, Chip, PillTabs, ProgressBar, ScreenState, Skeleton, Tooltip, toast } from '@epms/ui';
import type { JsonNode } from '@epms/editor';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast } from '../../iam/lib';
import { useLabels } from '../../lib/lib';
import type { DocumentDetail } from '../../lib/types';
import { canConfirm, canMarkUpdated, filterRows, nextFlagged, useDocumentTranslations, useTranslationGrid, type RowFilter } from '../lib';
import type { GridRow, Lang, TranslationGrid } from '../types';
import { InlineView, MasterDiff, RichCell, RowStateChip } from '../components';

export interface TranslateSearch { lang?: Lang }

/** Translation editor (M06 §7.1, mockup translate.html): master and translation side by side, aligned by stable key. */
export function TranslatePage() {
  const { t } = useTranslation();
  const { code } = useParams({ from: '/documents/$code/translate' });
  const search = useSearch({ from: '/documents/$code/translate' }) as TranslateSearch;
  const detail = useApiQuery<DocumentDetail>(['lib', 'doc', code], `/lib/documents/${encodeURIComponent(code)}`, { retry: (n, e) => e.status !== 404 && n < 2 });
  const overview = useDocumentTranslations(detail.data?.document.id);
  const languages = overview.data?.languages ?? [];
  const lang: Lang | undefined = search.lang ?? languages.find((l) => l.translationId)?.language ?? languages[0]?.language
    ?? (overview.data ? (overview.data.masterLanguage === 'en' ? 'ar' : 'en') : undefined);
  const current = languages.find((l) => l.language === lang);
  const grid = useTranslationGrid(overview.data?.versionId, lang, !!current?.translationId);

  if (detail.isPending || (detail.data && overview.isPending) || grid.isLoading) return <Page><GridSkeleton /></Page>;
  const err = detail.error ?? overview.error ?? grid.error;
  if (err) {
    return (
      <Page><Card className="mt-6 max-w-xl mx-auto">
        {err.status === 404
          ? <ScreenState kind="notFound" title={t('lib.doc.notFound.t')} description={t('lib.doc.notFound.d')} action={<Link to="/$page" params={{ page: 'library' }} className="btn btn-primary">{t('lib.doc.backToLibrary')}</Link>} />
          : err.status === 403 ? <ScreenState kind="forbidden" title={t('loc.forbidden')} />
            : <ScreenState kind="error" traceId={err.traceId} onRetry={() => { void overview.refetch(); void grid.refetch(); }} />}
      </Card></Page>
    );
  }
  const ov = overview.data!;
  if (!grid.data || !lang) return <Page><StartTranslation code={code} lang={lang ?? 'ar'} canStart={!!lang && ov.startable.includes(lang)} versionId={ov.versionId} locked={ov.locked} /></Page>;
  return <Page><GridScreen grid={grid.data} title={detail.data!.document} languages={languages.filter((l) => l.translationId).map((l) => l.language)} /></Page>;
}

function GridSkeleton() {
  return (
    <div data-testid="translate-loading">
      <Card className="p-4"><Skeleton className="h-6 w-1/3" /><Skeleton className="h-4 w-1/4 mt-2" /></Card>
      <Card className="mt-4 p-4 flex flex-col gap-3">{[0, 1, 2, 3, 4].map((i) => <Skeleton key={i} className="h-16 w-full" />)}</Card>
    </div>
  );
}

function StartTranslation({ code, lang, canStart, versionId, locked }: { code: string; lang: Lang; canStart: boolean; versionId: string; locked: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [busy, setBusy] = useState(false);
  const start = async () => {
    setBusy(true);
    try {
      await api.post(`/loc/versions/${versionId}/translations`, { language: lang });
      toast.success(t('loc.started', { lang: t(`loc.lang.${lang}`) }));
      await qc.invalidateQueries({ queryKey: ['loc'] });
      await qc.invalidateQueries({ queryKey: ['lib'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card className="mt-6 max-w-xl mx-auto" data-testid="translate-empty">
      <ScreenState kind="empty" title={t('loc.empty.t', { lang: t(`loc.lang.${lang}`) })} description={t(locked ? 'loc.empty.locked' : 'loc.empty.d')}
        action={(
          <div className="flex gap-2 justify-center">
            <Link to="/documents/$code" params={{ code }} className="btn btn-secondary">{t('loc.openDoc')}</Link>
            {canStart && <Button icon={<Languages />} loading={busy} onClick={() => void start()} data-testid="start-translation">{t('loc.start', { lang: t(`loc.lang.${lang}`) })}</Button>}
          </div>
        )} />
    </Card>
  );
}

function GridScreen({ grid, title, languages }: { grid: TranslationGrid; title: DocumentDetail['document']; languages: Lang[] }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const { flags } = useSession();
  const lbl = useLabels();
  const [filter, setFilter] = useState<RowFilter>('all');
  const [showMaster, setShowMaster] = useState(true);
  const [busy, setBusy] = useState<string | null>(null);
  const rowsRef = useRef<HTMLDivElement>(null);
  const editable = !grid.readOnly;
  const rows = filterRows(grid.rows, filter);
  const masterLang = t(`loc.lang.${grid.masterLanguage}`);
  const trLang = t(`loc.lang.${grid.language}`);
  const aiOn = !!flags['loc.ai_translate'];

  const apply = (next: TranslationGrid) => {
    qc.setQueryData(['loc', 'grid', grid.versionId, grid.language], next);
    void qc.invalidateQueries({ queryKey: ['loc', 'doc'] });
    void qc.invalidateQueries({ queryKey: ['loc', 'version'] });
    void qc.invalidateQueries({ queryKey: ['lib'] });
  };
  const act = async (key: string, path: string, success?: string) => {
    setBusy(key);
    try {
      const next = await api.post<TranslationGrid>(`/loc/translations/${grid.translationId}${path}`, undefined);
      apply(next);
      if (success) toast.success(success);
    } catch (e) { onError(e); } finally { setBusy(null); }
  };
  // G-M06-2: the inline rich content is saved, so bold, links and footnotes survive translation.
  const save = async (row: GridRow, content: JsonNode[]) => {
    try {
      const r = await api.put<TranslationGrid>(`/loc/translations/${grid.translationId}/clauses/${encodeURIComponent(row.stableKey)}`, { content });
      apply(r.data);
    } catch (e) { onError(e); throw e; }
  };

  // Alt+↓ / Alt+↑: next / previous flagged row (M06 §7.1).
  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (!e.altKey || (e.key !== 'ArrowDown' && e.key !== 'ArrowUp')) return;
    const el = (e.target as HTMLElement).closest<HTMLElement>('[data-row]');
    const from = el ? Number(el.dataset.idx) : -1;
    const idx = nextFlagged(rows, from < 0 ? (e.key === 'ArrowDown' ? -1 : 0) : from, e.key === 'ArrowDown' ? 1 : -1);
    if (idx < 0) return;
    e.preventDefault();
    const target = rowsRef.current?.querySelector<HTMLElement>(`[data-idx="${idx}"]`);
    target?.focus();
    target?.scrollIntoView({ block: 'center', behavior: 'smooth' });
  };

  const backToEditor = ['draft', 'in_review'].includes(grid.versionStatus);
  const statusChip = grid.flagged > 0
    ? <Chip tone="amber" data-testid="tr-status">{t('loc.nOut', { count: grid.flagged })}</Chip>
    : grid.status === 'current' ? <Chip tone="green" data-testid="tr-status">{t('lib.tr.current')}</Chip>
      : <Chip tone="grey" data-testid="tr-status">{t('lib.tr.in_progress')}</Chip>;
  const markCurrentDisabled = !editable || grid.flagged > 0 || grid.status === 'current';
  const markCurrent = (
    <Button icon={<CheckCheck />} size="sm" disabled={markCurrentDisabled} loading={busy === 'mark-current'} data-testid="mark-current"
      onClick={() => void act('mark-current', '/mark-current', t('loc.markedCurrent', { lang: trLang }))}>{t('loc.markCurrent')}</Button>
  );

  return (
    <div data-testid="translate-page">
      <Card className="p-4 flex flex-wrap items-center gap-4">
        {backToEditor
          ? <Link to="/documents/$code/edit" params={{ code: grid.code }} className="icon-btn" aria-label={t('loc.backEditor')} data-testid="tr-back"><ArrowLeft className="ic flip-rtl" aria-hidden /></Link>
          : <Link to="/documents/$code" params={{ code: grid.code }} className="icon-btn" aria-label={t('loc.openDoc')} data-testid="tr-back"><ArrowLeft className="ic flip-rtl" aria-hidden /></Link>}
        <div className="flex-1 min-w-[200px]">
          <h2 className="font-bold text-[16px]">{lbl.title(title)}</h2>
          <div className="text-[12.5px] muted" dir="ltr" data-testid="tr-sub">{`${grid.code} · ${grid.versionLabel} · ${grid.masterLanguage.toUpperCase()} → ${grid.language.toUpperCase()}`}</div>
        </div>
        <div className="min-w-[220px] flex-1 max-w-[320px]">
          <div className="flex justify-between text-[12px] mb-1"><span className="muted">{t('loc.progress')}</span><b className="num" data-testid="tr-pct">{grid.pct}%</b></div>
          <ProgressBar value={grid.pct} tone={grid.pct === 100 ? 'success' : 'warning'} size="thin" label={t('loc.progress')} />
        </div>
        {statusChip}
        {aiOn && editable && grid.flagged > 0 && <Button variant="secondary" size="sm" icon={<Sparkles />} className="c-violet" disabled data-testid="ai-all">{t('loc.aiAll')}</Button>}
        {markCurrentDisabled && editable && grid.flagged > 0 ? <Tooltip content={t('loc.resolveFirst')}><span>{markCurrent}</span></Tooltip> : markCurrent}
      </Card>

      {languages.length > 1 && (
        <div className="mt-3"><PillTabs label={t('loc.language')} value={grid.language} onChange={() => undefined}
          items={languages.map((l) => ({ id: l, label: t(`loc.lang.${l}`) }))} /></div>
      )}
      {grid.locked && <Callout icon={<Lock />} className="mt-4"><span data-testid="tr-locked">{t(grid.versionStatus === 'in_review' ? 'loc.lockedReview' : 'loc.lockedFrozen')}</span></Callout>}
      {!grid.locked && grid.readOnly && <Callout icon={<Eye />} className="mt-4"><span data-testid="tr-readonly">{t('loc.readOnly')}</span></Callout>}
      {grid.flagged > 0 && (
        <div className="callout callout-warning mt-4 text-[13px] flex items-center gap-2" role="status" data-testid="tr-br19">
          <TriangleAlert className="ic c-warning" aria-hidden /><span>{t('loc.br19')}</span>
        </div>
      )}

      <div className="flex flex-wrap items-center gap-3 mt-4">
        <PillTabs label={t('loc.filter')} value={filter} onChange={(v) => setFilter(v as RowFilter)} items={[
          { id: 'all', label: t('loc.f.all'), count: grid.rows.length },
          { id: 'flagged', label: t('loc.f.flagged'), count: grid.flagged },
          { id: 'untranslated', label: t('loc.f.untranslated'), count: grid.untranslated },
        ]} />
        <p className="muted text-[12px] hidden md:block">{t('loc.kbd')}</p>
        <Button variant="ghost" size="sm" className="lg:hidden ms-auto" icon={showMaster ? <EyeOff /> : <Eye />} onClick={() => setShowMaster((v) => !v)} aria-pressed={!showMaster}
          data-testid="toggle-master">{t(showMaster ? 'loc.hideMaster' : 'loc.showMaster')}</Button>
      </div>

      <Card className="mt-3 overflow-hidden">
        <div className="hidden md:grid grid-cols-2 border-b border-[var(--border)] bg-[var(--surface-2)] text-[12px] font-bold uppercase tracking-wide muted sticky top-0 z-10" role="presentation">
          <div className="px-5 py-3 flex items-center gap-2" data-testid="col-master"><Chip tone="navy" dot={false}>{grid.masterLanguage.toUpperCase()}</Chip><span>{t('loc.masterCol', { lang: masterLang, v: grid.versionLabel })}</span></div>
          <div className="px-5 py-3 flex items-center gap-2 border-s border-[var(--border)]" data-testid="col-translation"><Chip tone="teal" dot={false}>{grid.language.toUpperCase()}</Chip><span>{t('loc.translationCol', { lang: trLang })}</span></div>
        </div>
        <div ref={rowsRef} onKeyDown={onKeyDown} data-testid="tr-grid">
          {rows.length === 0 && <ScreenState kind="empty" title={t('loc.noRows')} />}
          {rows.map((r, i) => (
            <Row key={r.stableKey} row={r} idx={i} editable={editable} aiOn={aiOn} showMaster={showMaster} busy={busy} trLang={trLang} masterLang={masterLang}
              onSave={(content) => save(r, content)}
              onAction={(action) => void act(`${action}:${r.stableKey}`, `/clauses/${encodeURIComponent(r.stableKey)}/${action}`,
                action === 'remove' ? t('loc.removed') : undefined)} />
          ))}
        </div>
      </Card>
    </div>
  );
}

const BORDER: Record<string, string> = {
  outdated: 'border-s-4 border-s-[var(--warning)] bg-[var(--warning-soft)]',
  ai_pending: 'border-s-4 border-s-[var(--violet)]',
  untranslated: 'border-s-4 border-dashed border-s-[var(--border-strong)]',
  current: '',
};

function Row({ row, idx, editable, aiOn, showMaster, busy, trLang, masterLang, onSave, onAction }: {
  row: GridRow; idx: number; editable: boolean; aiOn: boolean; showMaster: boolean; busy: string | null; trLang: string; masterLang: string;
  onSave: (content: JsonNode[]) => Promise<void>; onAction: (action: 'mark-updated' | 'confirm' | 'remove') => void;
}) {
  const { t, i18n } = useTranslation();
  const [saving, setSaving] = useState(false);
  const removed = row.masterChange === 'removed';
  const isBusy = (a: string) => busy === `${a}:${row.stableKey}`;
  const initial = useMemo(() => row.translation.inline ?? (row.translation.text ? [{ type: 'text', text: row.translation.text }] : []),
    [row.translation.inline, row.translation.text]);
  const save = async (content: JsonNode[]) => {
    setSaving(true);
    try { await onSave(content); } finally { setSaving(false); }
  };
  const stateLabel = t(`loc.state.${removed ? 'removed' : row.state}`);
  return (
    <div className={`grid grid-cols-1 md:grid-cols-2 border-b border-[var(--border)] last:border-0 outline-none focus-visible:outline focus-visible:outline-2 focus-visible:outline-[var(--focus)] ${BORDER[row.state] ?? ''}`}
      data-row data-idx={idx} data-key={row.stableKey} data-state={row.state} data-change={row.masterChange ?? ''} tabIndex={-1} role="group"
      aria-label={t('loc.rowLabel', { n: row.number || row.stableKey, state: stateLabel })} data-testid={`row-${row.stableKey}`}>
      <div className={`p-4 flex gap-3 ${showMaster ? '' : 'hidden lg:flex'}`} dir={row.master.dir} lang={row.master.lang} data-testid="cell-master">
        <span className="clause-n shrink-0 num">{row.number}</span>
        <div className="flex-1 min-w-0">
          {removed
            ? <div className="muted italic text-[13px]">{t('loc.removedFromMaster', { lang: masterLang })}</div>
            : <div className={row.heading ? 'font-bold text-[15px]' : 'text-[13.5px] leading-relaxed'}>{row.master.inline ? <InlineView content={row.master.inline} /> : row.master.text}</div>}
          {row.masterChange === 'modified' && row.masterDiffTokens.length > 0 && <MasterDiff tokens={row.masterDiffTokens} label={t('loc.diffLabel')} />}
          <span className="tag mt-1.5" dir="ltr">#{row.stableKey}</span>
        </div>
      </div>
      <div className="p-4 flex gap-3 md:border-s border-[var(--border)]" dir={row.translation.dir} lang={row.translation.lang} data-testid="cell-translation">
        <span className="clause-n shrink-0 num">{row.number}</span>
        <div className="flex-1 min-w-0">
          {editable && !removed
            ? (
              <RichCell initial={initial} heading={row.heading} dir={row.translation.dir} lang={row.translation.lang} busy={saving} onSave={save}
                placeholder={t('loc.placeholder', { lang: trLang, n: row.number })} label={t('loc.editLabel', { lang: trLang, n: row.number || row.stableKey })} />
            )
            : <div className={row.heading ? 'font-bold text-[15px]' : 'text-[13.5px] leading-relaxed'} data-testid="tr-text">{row.translation.text
              ? (row.translation.inline ? <InlineView content={row.translation.inline} /> : row.translation.text) : <span className="muted">{t('loc.empty.cell')}</span>}</div>}
          <div className="flex flex-wrap items-center gap-2 mt-2" dir={i18n.dir()}>
            <RowStateChip row={row} />
            {editable && row.state !== 'current' && !removed && (
              <>
                <Button variant="secondary" size="sm" disabled={!canMarkUpdated(row) || saving} loading={isBusy('mark-updated')} onClick={() => onAction('mark-updated')}
                  data-testid="mark-updated">{t('loc.markUpdated')}</Button>
                {canConfirm(row) && <Button variant="ghost" size="sm" loading={isBusy('confirm')} onClick={() => onAction('confirm')} data-testid="confirm">{t('loc.confirm')}</Button>}
                {aiOn && <Button variant="ghost" size="sm" className="c-violet" icon={<Sparkles />} disabled data-testid="ai-translate">{t('loc.aiTranslate')}</Button>}
              </>
            )}
            {editable && removed && row.state !== 'current' && (
              <>
                <Button variant="secondary" size="sm" loading={isBusy('remove')} onClick={() => onAction('remove')} data-testid="remove">{t('loc.remove')}</Button>
                <Button variant="ghost" size="sm" loading={isBusy('confirm')} onClick={() => onAction('confirm')} data-testid="keep">{t('loc.keep')}</Button>
              </>
            )}
            {saving && <span className="muted text-[12px]" role="status">{t('loc.saving')}</span>}
          </div>
        </div>
      </div>
    </div>
  );
}
