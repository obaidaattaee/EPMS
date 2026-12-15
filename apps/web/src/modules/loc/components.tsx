import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import { EditorContent, useEditor, useEditorState } from '@tiptap/react';
import { Asterisk, Bold, Info, Italic, Languages, Link2, Sparkles, Underline, Unlink } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { docToInline, inlineExtensions, inlineText, inlineToDoc, type JsonNode } from '@epms/editor';
import { Button, Callout, Chip, Input, cn, toast } from '@epms/ui';
import type { EditorPanelProps } from '../authoring/slots';
import { Tokens } from '../versions/components';
import type { ReaderLanguageState } from '../lib/slots';
import type { DocumentDetail } from '../lib/types';
import { useDocumentTranslations, useReaderLanguage, useVersionTranslations } from './lib';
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

/** Inline rich text (marks, links, footnotes) drawn as React elements: no HTML injection (G-M06-2). */
export function InlineView({ content }: { content: JsonNode[] }) {
  return (
    <>
      {content.map((n, i) => {
        if (n.type === 'hardBreak') return <br key={i} />;
        if (n.type === 'footnote') return <sup key={i} className="epms-footnote c-brand" title={String(n.attrs?.text ?? '')} data-testid="inline-footnote">*</sup>;
        let el: ReactNode = n.text ?? '';
        for (const m of n.marks ?? []) {
          if (m.type === 'bold') el = <strong>{el}</strong>;
          else if (m.type === 'italic') el = <em>{el}</em>;
          else if (m.type === 'underline') el = <u>{el}</u>;
          else if (m.type === 'superscript') el = <sup>{el}</sup>;
          else if (m.type === 'link' && /^(https?:|mailto:)/i.test(String(m.attrs?.href ?? ''))) el = <a href={String(m.attrs!.href)} target="_blank" rel="noreferrer" className="underline">{el}</a>;
        }
        return <span key={i}>{el}</span>;
      })}
    </>
  );
}

/** Same inline content? (key order in JSON objects is not significant). */
export function sameInline(a: JsonNode[], b: JsonNode[]) {
  const norm = (c: JsonNode[]) => JSON.stringify(docToInline(inlineToDoc(c)).map((n) => ({ t: n.type, x: n.text ?? '', a: n.attrs?.text ?? '', m: (n.marks ?? []).map((m) => `${m.type}:${String(m.attrs?.href ?? '')}`).sort() })));
  return norm(a) === norm(b);
}

/**
 * The translation cell editor (G-M06-2): a one-paragraph rich-text editor on the policy editor's inline model, so bold, italic,
 * underline, links and footnotes survive translation. Saves the inline content when focus leaves the cell.
 */
export function RichCell({ initial, heading, dir, lang, placeholder, label, busy, onSave }: {
  initial: JsonNode[]; heading: boolean; dir: 'ltr' | 'rtl'; lang: string; placeholder: string; label: string; busy: boolean;
  onSave: (content: JsonNode[], text: string) => Promise<void>;
}) {
  const { t } = useTranslation();
  const box = useRef<HTMLDivElement>(null);
  const [extra, setExtra] = useState<{ kind: 'link' | 'footnote'; value: string } | null>(null);
  const saved = useRef(initial);
  const save = useRef<() => void>(() => undefined);
  const editor = useEditor({
    extensions: inlineExtensions(placeholder),
    content: inlineToDoc(initial),
    immediatelyRender: true,
    editorProps: {
      attributes: {
        class: cn('input !h-auto min-h-[40px] max-h-[320px] overflow-y-auto whitespace-pre-wrap', heading ? 'font-bold' : '!min-h-[64px] text-[13.5px] leading-relaxed'),
        role: 'textbox', 'aria-multiline': 'true', 'aria-label': label, 'data-testid': 'tr-input', dir, lang,
      },
    },
    onBlur: ({ event }) => { if (!box.current?.contains(event.relatedTarget as Node | null)) save.current(); },
  });
  save.current = () => {
    if (!editor) return;
    const content = docToInline(editor.getJSON() as JsonNode);
    if (sameInline(content, saved.current)) return;
    void onSave(content, inlineText(content)).then(() => { saved.current = content; }, () => { editor.commands.setContent(inlineToDoc(saved.current)); });
  };
  // A new value from the server (another save, a refresh) replaces the content unless the user is typing in it.
  useEffect(() => {
    if (!editor || editor.isFocused || sameInline(initial, saved.current)) return;
    saved.current = initial;
    editor.commands.setContent(inlineToDoc(initial));
  }, [editor, initial]);
  const s = useEditorState({ editor, selector: ({ editor: e }) => e ? { bold: e.isActive('bold'), italic: e.isActive('italic'), underline: e.isActive('underline'), link: e.isActive('link') } : null });
  if (!editor) return null;
  const B = ({ on, active, label: l, children, testId }: { on: () => void; active?: boolean; label: string; children: ReactNode; testId?: string }) => (
    <button type="button" className={cn('icon-btn !w-7 !h-7', active && 'on')} aria-label={l} title={l} aria-pressed={active ?? undefined}
      onMouseDown={(e) => e.preventDefault()} onClick={on} data-testid={testId}><span className="ic" aria-hidden>{children}</span></button>
  );
  const apply = () => {
    if (!extra) return;
    const v = extra.value.trim();
    if (extra.kind === 'link') {
      if (!/^(https?:\/\/|mailto:)/i.test(v)) { toast.error(t('aut.ed.linkInvalid')); return; }
      editor.chain().focus().extendMarkRange('link').setLink({ href: v }).run();
    } else if (v) editor.chain().focus().insertContent({ type: 'footnote', attrs: { text: v } }).run();
    setExtra(null);
  };
  return (
    <div ref={box} onBlur={(e) => { if (!box.current?.contains(e.relatedTarget as Node | null) && !editor.isFocused) save.current(); }} aria-busy={busy || undefined}>
      <div role="toolbar" aria-label={t('aut.ed.toolbar')} className="flex items-center gap-0.5 mb-1" data-testid="tr-toolbar">
        <B label={t('aut.ed.bold')} active={s?.bold} on={() => editor.chain().focus().toggleBold().run()} testId="tr-bold"><Bold /></B>
        <B label={t('aut.ed.italic')} active={s?.italic} on={() => editor.chain().focus().toggleItalic().run()}><Italic /></B>
        <B label={t('aut.ed.underline')} active={s?.underline} on={() => editor.chain().focus().toggleUnderline().run()}><Underline /></B>
        <B label={t('aut.ed.link')} active={s?.link} on={() => setExtra({ kind: 'link', value: (editor.getAttributes('link').href as string | undefined) ?? 'https://' })} testId="tr-link"><Link2 /></B>
        {s?.link && <B label={t('aut.ed.unlink')} on={() => editor.chain().focus().extendMarkRange('link').unsetLink().run()}><Unlink /></B>}
        <B label={t('aut.ed.footnote')} on={() => setExtra({ kind: 'footnote', value: '' })} testId="tr-footnote"><Asterisk /></B>
      </div>
      <EditorContent editor={editor} />
      {extra && (
        <div className="flex items-center gap-2 mt-1.5">
          <Input aria-label={t(extra.kind === 'link' ? 'aut.ed.linkUrl' : 'aut.ed.footnoteText')} dir={extra.kind === 'link' ? 'ltr' : 'auto'} value={extra.value} autoFocus
            onChange={(e) => setExtra({ ...extra, value: e.target.value })} onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); apply(); } if (e.key === 'Escape') setExtra(null); }}
            data-testid="tr-extra" />
          <Button size="sm" variant="secondary" onClick={apply} data-testid="tr-extra-apply">{t('common.save')}</Button>
          <Button size="sm" variant="ghost" onClick={() => setExtra(null)}>{t('common.cancel')}</Button>
        </div>
      )}
    </div>
  );
}

/**
 * Approval task context (G-M06-3): "Arabic translation: out of date (3)" for each translation of the version under review that has
 * flagged or untranslated clauses, so the approver sees it before deciding. Nothing when every translation is current.
 */
export function TranslationApprovalContext({ documentId }: { documentId: string }) {
  const { t } = useTranslation();
  const q = useDocumentTranslations(documentId);
  const behind = translationsBehind(q.data?.languages ?? [], q.data?.masterLanguage);
  if (behind.length === 0) return null;
  return (
    <div className="mt-4 flex flex-wrap gap-1.5" data-testid="loc-approval">
      {behind.map((l) => (
        <Chip key={l.language} tone="amber" icon={<Languages />} dot={false}>
          {t('loc.appr.behind', { lang: t(`loc.lang.${l.language}`), n: l.flagged })}
        </Chip>
      ))}
    </div>
  );
}

/** Translations (not the master) with clauses still to update or translate (`flagged` counts both). */
export function translationsBehind<T extends { language: string; flagged: number }>(languages: T[], master: string | undefined): T[] {
  return languages.filter((l) => l.language !== master && l.flagged > 0);
}
