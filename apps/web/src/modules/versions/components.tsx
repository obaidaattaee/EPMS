import { Fragment, useState, type ReactNode } from 'react';
import { ArrowRightLeft, GitCommitHorizontal, GitCommitVertical, Lock, Sparkles } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { AiLabel, Chip, PillTabs, ScreenState, Skeleton, StatusChip, Tag, Tooltip, toast, type LifecycleStatus } from '@epms/ui';
import { useFmt } from '../adm/components';
import { useLabels } from '../lib/lib';
import { useCompare, versionDate } from './lib';
import type { ClauseDiff, DiffSummary, DiffToken, VersionComparison, VersionInfo, VersionItem } from './types';

/*
 * Reusable version components (M05 frontend contract, used by M06 translation, M08 approval and M15 mapping):
 *
 * <VersionCompare a b lang view changesOnly />   fetches GET /ver/compare and renders the redline or the aligned side-by-side view.
 *   - a, b: version ids (A = older side). Same id or a missing side → the "pick two different versions" state.
 *   - lang: 'en' | 'ar' — the text compared; the body's `dir` follows it, whatever the UI language.
 *   - view: 'redline' | 'side'; changesOnly hides unchanged clauses (headings of changed sections stay).
 *   - labels: { a, b } column headings for the side-by-side view (e.g. "v3.1", "v4.0").
 *   - legend: shows the Inserted / Deleted legend above the body (M08 approval tab).
 *   - path: fetch the same comparison from another endpoint (M08 reviewers read it through their task, without draft access).
 *   Insertions and deletions are never colour-only: <ins>/<del> with strike-through and a screen-reader prefix.
 * <DiffSummaryChips summary />                    "+1 added · 2 modified · 0 removed · 0 moved" from IVersionDiff.Summary.
 * <VersionTimeline items onPick? />               the compact list used by the document page tab.
 * <ClassChip value /> <VersionStatusChip status /> chips with the M05 colours.
 */

export function ClassChip({ value }: { value: string | null }) {
  const { t } = useTranslation();
  if (!value) return null;
  return <Chip tone={value === 'major' ? 'violet' : 'slate'} dot={false}>{t(`ver.cc.${value}`)}</Chip>;
}

export function VersionStatusChip({ status }: { status: string }) {
  return <StatusChip status={status as LifecycleStatus} />;
}

/** "+1 added · 2 modified · 0 removed · 0 moved". */
export function DiffSummaryChips({ summary }: { summary: DiffSummary }) {
  const { t } = useTranslation();
  return (
    <ul className="flex flex-wrap gap-1.5" aria-label={t('ver.sum.label')} data-testid="diff-summary">
      <li><Chip tone="green">{t('ver.sum.added', { n: summary.added })}</Chip></li>
      <li><Chip tone="amber">{t('ver.sum.modified', { n: summary.modified })}</Chip></li>
      <li><Chip tone="red">{t('ver.sum.removed', { n: summary.removed })}</Chip></li>
      <li><Chip tone="sky">{t('ver.sum.moved', { n: summary.moved })}</Chip></li>
    </ul>
  );
}

function Del({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  return <del className="diff-del"><span className="sr-only">{t('ver.legendDel')}: </span>{children}</del>;
}
function Ins({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  return <ins className="diff-ins no-underline"><span className="sr-only">{t('ver.legendIns')}: </span>{children}</ins>;
}

/** Inline word diff of one clause. */
export function Tokens({ tokens }: { tokens: readonly DiffToken[] }) {
  return <>{tokens.map((x, i) => x.op === 'eq' ? <Fragment key={i}>{x.text}</Fragment> : x.op === 'del' ? <Del key={i}>{x.text}</Del> : <Ins key={i}>{x.text}</Ins>)}</>;
}

export function DiffLegend() {
  const { t } = useTranslation();
  return (
    <div className="flex items-center gap-3 text-[12.5px]" role="note" aria-label={t('ver.legend')}>
      <span className="diff-ins inline-block w-6 h-3 rounded" aria-hidden /><span>{t('ver.legendIns')}</span>
      <span className="diff-del inline-block w-6 h-3 rounded" aria-hidden /><span>{t('ver.legendDel')}</span>
    </div>
  );
}

/** Clauses to show: everything, or only the changes plus the headings of the sections they sit in. */
function visible(clauses: readonly ClauseDiff[], changesOnly: boolean) {
  if (!changesOnly) return clauses;
  const sections = new Set(clauses.filter((c) => c.change !== 'unchanged' && !c.heading).map((c) => c.sectionKey));
  return clauses.filter((c) => c.change !== 'unchanged' || (c.heading && sections.has(c.sectionKey)));
}

function ChangeChip({ c }: { c: ClauseDiff }) {
  const { t } = useTranslation();
  if (c.change === 'added') return <Chip tone="green" dot={false}>{t('ver.new')}</Chip>;
  if (c.change === 'removed') return <Chip tone="red" dot={false}>{t('ver.removed')}</Chip>;
  if (c.movedFrom) return <Chip tone="sky" dot={false} icon={<ArrowRightLeft className="ic" aria-hidden />}>{t('ver.movedFrom', { n: c.movedFrom })}</Chip>;
  return null;
}

function Redline({ cmp, changesOnly }: { cmp: VersionComparison; changesOnly: boolean }) {
  const list = visible(cmp.clauses, changesOnly);
  return (
    <div className="doc-body flex flex-col gap-1.5" data-testid="redline">
      {list.map((c) => c.heading
        ? <h3 key={c.stableKey} className="text-[15px] font-bold mt-3" data-key={c.stableKey}><span className="clause-n">{(c.numberB ?? c.numberA) + '.'}</span> {c.change === 'unchanged' ? (c.textB ?? c.textA) : <Tokens tokens={c.tokens} />}</h3>
        : (
          <p key={c.stableKey} data-key={c.stableKey} data-change={c.change}
            className={`flex gap-3 rounded-lg p-1.5 ${c.change !== 'unchanged' ? 'bg-[var(--surface-2)]' : ''}`}>
            <span className="clause-n shrink-0">{c.numberB ?? c.numberA}</span>
            <span className="flex-1 min-w-0"><Tokens tokens={c.tokens} /> <ChangeChip c={c} /></span>
          </p>
        ))}
    </div>
  );
}

function SideBySide({ cmp, changesOnly, labels }: { cmp: VersionComparison; changesOnly: boolean; labels: { a: string; b: string } }) {
  const { t } = useTranslation();
  const [mobileSide, setMobileSide] = useState<'a' | 'b'>('b');
  const list = visible(cmp.clauses, changesOnly).filter((c) => !c.heading);
  const cell = (c: ClauseDiff, side: 'a' | 'b') => {
    const n = side === 'a' ? c.numberA : c.numberB;
    const text = side === 'a' ? c.textA : c.textB;
    if (text == null) return <div className="side-empty rounded-lg border border-dashed border-[var(--border)] min-h-[2rem]" aria-hidden />;
    const tokens = c.change === 'unchanged' ? null : c.tokens.filter((x) => x.op === 'eq' || x.op === (side === 'a' ? 'del' : 'ins'));
    return <p className="flex gap-3 text-[13px]"><span className="clause-n shrink-0">{n}</span><span className="flex-1 min-w-0">{tokens ? <Tokens tokens={tokens} /> : text}</span></p>;
  };
  // One scroll container whose rows hold both cells keeps the two columns aligned and scrolling together.
  return (
    <div data-testid="side-by-side">
      <div className="md:hidden sticky top-0 z-10 bg-[var(--surface)] p-2 border-b border-[var(--border)]">
        <PillTabs label={t('ver.view')} value={mobileSide} onChange={(v) => setMobileSide(v as 'a' | 'b')} items={[{ id: 'a', label: labels.a }, { id: 'b', label: labels.b }]} />
      </div>
      <div className="grid md:grid-cols-2 gap-x-6 doc-body" role="table" aria-label={`${labels.a} · ${labels.b}`}>
        <div role="row" className="contents">
          <div role="columnheader" className={`${mobileSide === 'a' ? '' : 'hidden'} md:block pb-2`}><Chip tone="slate" dot={false}>{labels.a}</Chip></div>
          <div role="columnheader" className={`${mobileSide === 'b' ? '' : 'hidden'} md:block pb-2`}><Chip tone="amber" dot={false}>{labels.b}</Chip></div>
        </div>
        {list.map((c) => (
          <div role="row" key={c.stableKey} className={`contents ${c.change !== 'unchanged' ? 'changed' : ''}`} data-key={c.stableKey}>
            <div role="cell" className={`${mobileSide === 'a' ? '' : 'hidden'} md:block py-1.5 border-t border-[var(--border)]`}>{cell(c, 'a')}</div>
            <div role="cell" className={`${mobileSide === 'b' ? '' : 'hidden'} md:block py-1.5 border-t border-[var(--border)]`}>{cell(c, 'b')}</div>
          </div>
        ))}
      </div>
    </div>
  );
}

export interface VersionCompareProps {
  a: string | undefined;
  b: string | undefined;
  lang: 'en' | 'ar';
  view: 'redline' | 'side';
  changesOnly: boolean;
  labels: { a: string; b: string };
  legend?: boolean;
  /** Called with the result (e.g. to show summary chips elsewhere). */
  header?: (cmp: VersionComparison) => ReactNode;
  /** Alternative endpoint returning the same comparison; `lang` is appended. */
  path?: string;
}

export function VersionCompare({ a, b, lang, view, changesOnly, labels, legend, header, path }: VersionCompareProps) {
  const { t } = useTranslation();
  const q = useCompare(a, b, lang, path);
  if (!a || !b || a === b) return <ScreenState kind="empty" title={t('ver.samePick')} />;
  if (q.isPending) return <div className="flex flex-col gap-3" data-testid="compare-loading"><Skeleton className="h-5 w-2/3" /><Skeleton className="h-5 w-full" /><Skeleton className="h-5 w-5/6" /></div>;
  if (q.error) return <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />;
  const cmp = q.data;
  const nothing = cmp.mode === 'clauses' ? cmp.clauses.every((c) => c.change === 'unchanged') : !cmp.textTokens?.some((x) => x.op !== 'eq');
  return (
    <div dir={lang === 'ar' ? 'rtl' : 'ltr'} lang={lang} data-testid="version-compare" data-view={view}>
      {header?.(cmp)}
      {legend && <div className="mb-3"><DiffLegend /></div>}
      {nothing && <p className="muted text-[13px] mb-2" data-testid="no-changes">{t('ver.noChanges')}</p>}
      {cmp.mode === 'document'
        ? <>
            <p className="muted text-[12.5px] mb-2" data-testid="upload-note">{t('ver.uploadNote')}</p>
            <div className="doc-body whitespace-pre-wrap"><Tokens tokens={cmp.textTokens ?? []} /></div>
          </>
        : view === 'redline' ? <Redline cmp={cmp} changesOnly={changesOnly} /> : <SideBySide cmp={cmp} changesOnly={changesOnly} labels={labels} />}
    </div>
  );
}

/** "What changed" strip with the AI provenance label (VER-07). */
export function WhatChanged({ v, lang }: { v: VersionInfo; lang: 'en' | 'ar' }) {
  const { t } = useTranslation();
  const text = lang === 'ar' ? v.whatChangedAr ?? v.whatChangedEn : v.whatChangedEn ?? v.whatChangedAr;
  if (!text) return null;
  return (
    <div className="p-4 rounded-2xl ai-glow text-[13.5px]" data-testid="what-changed">
      {v.whatChangedAiSourced
        ? <span className="me-2 inline-flex"><AiLabel>{v.whatChangedConfirmed ? t('ver.aiConfirmed') : t('ver.aiUnconfirmed')}</AiLabel></span>
        : <span className="me-2 inline-flex items-center gap-1 font-semibold"><Sparkles className="ic" aria-hidden />{t('ver.whatChanged')}</span>}
      <span dir="auto">{text}</span>
    </div>
  );
}

/** Lock with the hash prefix; a click copies the full hash (auditors verify it). */
export function HashLock({ hash }: { hash: string }) {
  const { t } = useTranslation();
  const copy = async () => {
    try { await navigator.clipboard.writeText(hash); toast.success(t('ver.hashCopied')); } catch { toast.error(t('dk.toastErr')); }
  };
  return (
    <Tooltip content={<span className="font-mono">{t('ver.immutable', { hash: hash.slice(0, 8) })}</span>}>
      <button type="button" className="icon-btn !h-7 !w-7" aria-label={`${t('ver.immutable', { hash: hash.slice(0, 8) })} ${t('ver.copyHash')}`} onClick={() => void copy()} data-testid="hash-lock">
        <Lock className="ic" aria-hidden />
      </button>
    </Tooltip>
  );
}

export function VersionIcon({ v }: { v: VersionInfo }) {
  const tone = v.status === 'published' ? 't-green' : v.status === 'in_review' ? 't-amber' : v.changeClass === 'major' ? 't-navy' : 't-slate';
  return <span className={`tile sm z-10 ${tone}`}>{v.changeClass === 'major' ? <GitCommitVertical className="ic" aria-hidden /> : <GitCommitHorizontal className="ic" aria-hidden />}</span>;
}

/** Compact list for the document page tab (M05 §7.2). */
export function VersionTimeline({ items }: { items: readonly VersionItem[] }) {
  const { i18n } = useTranslation();
  const fmt = useFmt();
  const lbl = useLabels();
  const lang = i18n.language === 'ar' ? 'ar' : 'en';
  return (
    <ol className="timeline" data-testid="version-timeline">
      {items.map(({ version: v, author }) => (
        <li key={v.id} className="tl-item" data-version={v.displayLabel}>
          <VersionIcon v={v} />
          <div className="flex-1 min-w-0 pb-1">
            <div className="flex items-center gap-2 flex-wrap"><b className="ltr">{v.displayLabel}</b><VersionStatusChip status={v.status} /><ClassChip value={v.changeClass} /></div>
            <div className="text-[12px] muted mt-0.5">{fmt.day(versionDate(v))}{author ? ` · ${lbl.L(author.nameEn, author.nameAr)}` : ''}</div>
            {(lang === 'ar' ? v.changeSummaryAr ?? v.changeSummaryEn : v.changeSummaryEn ?? v.changeSummaryAr) &&
              <div className="text-[12.5px] text-2 mt-1" dir="auto">{lang === 'ar' ? v.changeSummaryAr ?? v.changeSummaryEn : v.changeSummaryEn ?? v.changeSummaryAr}</div>}
          </div>
        </li>
      ))}
    </ol>
  );
}

export { Tag };
