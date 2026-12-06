import { useState } from 'react';
import { Link } from '@tanstack/react-router';
import { Info, Languages, Sparkles } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Button, Callout, Chip } from '@epms/ui';
import type { EditorPanelProps } from '../authoring/slots';
import { Tokens } from '../versions/components';
import type { ReaderLanguageState } from '../lib/slots';
import type { DocumentDetail } from '../lib/types';
import { useReaderLanguage, useVersionTranslations } from './lib';
import type { DiffToken, GridRow, Lang } from './types';

/** The master's own change since the translation was synced, as a mini redline (M05 tokens). */
export function MasterDiff({ tokens, label }: { tokens: DiffToken[]; label: string }) {
  return (
    <div className="mt-2 text-[12.5px] leading-relaxed rounded-lg border border-[var(--border)] bg-[var(--surface-2)] px-2.5 py-1.5" data-testid="master-diff">
      <span className="sr-only">{label}: </span><Tokens tokens={tokens} />
    </div>
  );
}

/** The row's state as text (never colour only, M06 cross-cutting). */
export function RowStateChip({ row }: { row: GridRow }) {
  const { t } = useTranslation();
  if (row.masterChange === 'removed' && row.state !== 'current') return <Chip tone="amber" data-testid="row-chip">{t('loc.state.removed')}</Chip>;
  switch (row.state) {
    case 'outdated': return <Chip tone="amber" data-testid="row-chip">{t(row.masterChange === 'added' ? 'loc.state.added' : 'loc.state.outdated')}</Chip>;
    case 'untranslated': return <Chip tone="grey" data-testid="row-chip">{t(row.masterChange === 'added' ? 'loc.state.added' : 'loc.state.untranslated')}</Chip>;
    case 'ai_pending': return <span className="ai-label" data-testid="row-chip"><Sparkles className="ic" aria-hidden />{t('loc.state.ai_pending')}</span>;
    default: return <Chip tone="green" data-testid="row-chip">{t(row.masterChange === 'removed' ? 'loc.state.kept' : 'loc.state.current')}</Chip>;
  }
}

/**
 * Editor header action (M06 §7.3): a chip "AR: 2 out of date" and the Translation button that opens the grid. Hidden for single-language
 * documents that list no translation.
 */
export function TranslationAction({ view }: EditorPanelProps) {
  const { t } = useTranslation();
  const tr = useVersionTranslations(view.version.id);
  const langs = tr.data?.languages ?? [];
  if (!tr.data || langs.length === 0) return null;
  const first = langs.find((l) => l.translationId) ?? langs[0]!;
  return (
    <div className="flex items-center gap-2" data-testid="translation-action">
      {langs.map((l) => (
        <Chip key={l.language} tone={l.status === 'current' ? 'green' : l.status === 'outdated' ? 'amber' : l.status === 'missing' ? 'outline' : 'grey'} dot={false}
          icon={<Languages />} className="max-xl:!hidden" data-testid={`tr-chip-${l.language}`}>
          {l.status === 'outdated' ? t('loc.chipOut', { lang: l.language.toUpperCase(), count: l.flagged }) : t('loc.chip', { lang: l.language.toUpperCase(), status: t(`lib.tr.${l.status}`) })}
        </Chip>
      ))}
      <Link to="/documents/$code/translate" params={{ code: view.document.code }} search={{ lang: first.language }} className="btn btn-secondary btn-sm" data-testid="open-translation">
        <Languages className="ic" aria-hidden />{t('loc.translation')}
      </Link>
    </div>
  );
}

/** Reader language for the document page (registered into lib's slot): resolved language, disabled pills, notice A or banner B. */
export function useLocReaderLanguage(detail: DocumentDetail, requested: Lang | null): ReaderLanguageState | null {
  const r = useReaderLanguage(detail.document.id, requested);
  if (!r.data) return null;
  const data = r.data;
  return {
    lang: data.lang,
    available: data.available,
    masterLanguage: data.masterLanguage,
    outdatedKeys: new Set(data.outdatedKeys),
    notice: data.notice ? <ReaderNotice notice={data.notice} lang={data.lang} master={data.masterLanguage} /> : null,
  };
}

function ReaderNotice({ notice, lang, master }: { notice: 'master_only' | 'translation_outdated'; lang: Lang; master: Lang }) {
  const { t } = useTranslation();
  return notice === 'master_only'
    ? <Callout icon={<Info />} className="mt-3 callout-info"><span data-testid="notice-a">{t('loc.noticeA', { lang: t(`loc.lang.${master}`) })}</span></Callout>
    : <Callout icon={<Languages />} className="mt-3 callout-warning"><span data-testid="banner-b">{t('loc.bannerB', { lang: t(`loc.lang.${lang}`), master: t(`loc.lang.${master}`) })}</span></Callout>;
}

/** "Updated in English — view": reveals the master text of an outdated clause beneath it (banner B mode). */
export function OutdatedClauseLink({ masterText, master }: { masterText: string; master: Lang }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return (
    <span className="block mt-1" data-testid="outdated-link">
      <Button variant="ghost" size="sm" className="!h-6 !px-1.5 text-[12px] text-[var(--warning-ink)]" aria-expanded={open} onClick={() => setOpen((v) => !v)}>
        {t('loc.updatedIn', { lang: t(`loc.lang.${master}`) })}
      </Button>
      {open && <span className="block mt-1 text-[13px] text-2 border-s-2 border-[var(--warning)] ps-3" lang={master} dir={master === 'ar' ? 'rtl' : 'ltr'} data-testid="outdated-master">{masterText}</span>}
    </span>
  );
}
