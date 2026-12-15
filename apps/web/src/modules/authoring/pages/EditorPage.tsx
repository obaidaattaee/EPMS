import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import type { Editor } from '@tiptap/react';
import { ArrowLeft, MessageSquarePlus, CloudCheck, CloudOff, Download, Eye, FileUp, Loader2, Lock, RefreshCw, TriangleAlert, Wand2, WifiOff } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiQuery } from '@epms/api-client';
import { project, wordCount, type JsonNode } from '@epms/editor';
import { Avatar, Button, Callout, Card, DropdownMenu, Modal, ScreenState, Skeleton, StatusChip, Tabs, Tooltip, toast, cn } from '@epms/ui';
import { useSession } from '../../../lib/session';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { FileRejectedError, uploadScanned } from '../../adm/lib';
import { useFmt } from '../../adm/components';
import { PolicyEditor } from '../editor/PolicyEditor';
import { changedChips } from '../editor/chrome';
import { PdfViewer } from '../editor/PdfViewer';
import { CommentsPanel, DetailsPanel, FilesPanel, type CommentDraft } from '../editor/panels';
import { structureImportedHtml } from '../editor/convert';
import { useCollab, type Collab } from '../editor/useCollab';
import { getPending, setPending } from '../editor/pending';
import { useEditorPanels } from '../slots';
import { readingMinutes, runExport, useEditorView } from '../lib';
import type { ConvertResult, EditorView, ThreadDto } from '../types';
import type { DocumentTypeDto } from '../../adm/types';

const PALETTE = ['#0F766E', '#1D4ED8', '#7C3AED', '#BE185D', '#B45309', '#15803D', '#0369A1', '#9333EA'];
const colorFor = (id: string) => PALETTE[[...id].reduce((a, c) => (a * 31 + c.charCodeAt(0)) >>> 0, 7) % PALETTE.length]!;
const initialsOf = (name: string) => name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]).join('').toUpperCase();

/** Policy editor (M04 §7.2): header, outline, the collaborative editor and the side panels. */
export function EditorPage() {
  const { t } = useTranslation();
  const { code } = useParams({ from: '/documents/$code/edit' });
  const q = useEditorView(code);
  if (q.isPending) return <EditorSkeleton />;
  if (q.error) {
    return (
      <div className="page"><Card className="mt-6 max-w-xl mx-auto">
        {q.error.status === 404 || q.error.status === 403
          ? <ScreenState kind="notFound" title={t('aut.ed.notFound.t')} description={t('aut.ed.notFound.d')} action={<Link to="/$page" params={{ page: 'documents' }} className="btn btn-primary">{t('aut.ed.back')}</Link>} />
          : <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />}
      </Card></div>
    );
  }
  return <EditorScreen view={q.data} refetch={() => void q.refetch()} />;
}

function EditorSkeleton() {
  return (
    <div className="page !max-w-none" aria-busy="true">
      <Card className="px-4 py-3"><Skeleton className="h-5 w-1/3" /><Skeleton className="h-3 w-1/4 mt-2" /></Card>
      <div className="grid grid-cols-1 xl:grid-cols-[220px_1fr_340px] gap-4 mt-4">
        <Card className="p-3 hidden xl:block"><Skeleton className="h-40" /></Card>
        <Card className="p-10 flex flex-col gap-3">{[0, 1, 2, 3, 4].map((i) => <Skeleton key={i} className="h-4 w-full" />)}</Card>
        <Card className="p-3"><Skeleton className="h-40" /></Card>
      </div>
    </div>
  );
}

function EditorScreen({ view, refetch }: { view: EditorView; refetch: () => void }) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const { me } = useSession();
  const uiLang = i18n.language === 'ar' ? 'ar' : 'en';
  const fmt = useFmt();
  // G-M05-2: "Changed by {editor} · {time}" under each clause changed in this version.
  const changed = useMemo(() => changedChips(view.clauseChanges, (name, at) => t('aut.ed.changedBy', { name, at }), L, fmt.dateTime),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [view.clauseChanges, t, L, i18n.language]);
  const d = view.document;
  const uploaded = view.variant.sourceMode === 'uploaded';
  const editable = view.canEdit && !uploaded;
  const user = useMemo(() => {
    const name = L(me?.user?.nameEn ?? me?.displayName, me?.user?.nameAr ?? me?.displayNameAr) || '—';
    const id = me?.userId ?? 'me';
    return { id, name, initials: initialsOf(name), color: colorFor(id) };
  }, [me, L]);
  const collab = useCollab(view, user, editable);
  const types = useApiQuery<DocumentTypeDto[]>(['adm', 'doc-types'], '/adm/document-types');
  const type = types.data?.find((x) => x.code === d.typeCode);
  const typeName = type ? L(type.nameEn, type.nameAr) : d.typeCode;
  const [editor, setEditor] = useState<Editor | null>(null);
  const [stats, setStats] = useState({ words: view.variant.wordCount, clauses: view.variant.clauseCount, rows: [] as ReturnType<typeof project> });
  const [panel, setPanel] = useState('comments');
  const sidePanels = useEditorPanels('side');
  const toolbarPanels = useEditorPanels('toolbar');
  const [draft, setDraft] = useState<CommentDraft | null>(null);
  const [commentsTick, setCommentsTick] = useState(0);
  const [preview, setPreview] = useState(false);
  const [pendingHtml, setPendingHtml] = useState<string | null>(null);
  const statsTimer = useRef<ReturnType<typeof setTimeout>>(undefined);

  const computeStats = useCallback((ed: Editor) => {
    clearTimeout(statsTimer.current);
    statsTimer.current = setTimeout(() => {
      const json = ed.getJSON() as JsonNode;
      const rows = project(json);
      setStats({ words: wordCount(json), clauses: rows.filter((r) => !r.heading).length, rows });
    }, 250);
  }, []);

  // Other editors' comment changes arrive as a ping over the collaboration socket.
  useEffect(() => {
    if (!collab) return undefined;
    const onMsg = ({ payload }: { payload: string }) => { try { if ((JSON.parse(payload) as { type?: string }).type === 'comments') setCommentsTick((n) => n + 1); } catch { /* ignore */ } };
    collab.provider.on('stateless', onMsg);
    return () => { collab.provider.off('stateless', onMsg); };
  }, [collab]);

  // Converted Word content is loaded once the collaborative document is ready (it replaces the template skeleton).
  useEffect(() => {
    if (!pendingHtml || !editor || !collab?.ready) return;
    editor.chain().setMeta('epmsForce', true).setContent(pendingHtml).run();
    setPendingHtml(null);
    toast.success(t('aut.src.converted'));
  }, [pendingHtml, editor, collab?.ready, t]);

  const findClause = (ed: Editor, key: string) => {
    let found: { pos: number; size: number } | null = null;
    ed.state.doc.descendants((n, pos) => { if (found) return false; if (n.type.name === 'clause' && n.attrs.stableKey === key) { found = { pos, size: n.nodeSize }; return false; } return true; });
    return found as { pos: number; size: number } | null;
  };

  const onAiDecision = async (ed: Editor, key: string, decision: 'accepted' | 'rejected') => {
    const at = findClause(ed, key);
    if (!at) return;
    if (decision === 'accepted') ed.view.dispatch(ed.state.tr.setNodeAttribute(at.pos, 'aiSuggested', false).setNodeAttribute(at.pos, 'aiInteractionId', null));
    else ed.view.dispatch(ed.state.tr.delete(at.pos, at.pos + at.size));
    try {
      await collab?.saveNow();
      await api.post(`/aut/versions/${view.version.id}/ai-decisions`, { stableKey: key, decision });
      toast.success(t(decision === 'accepted' ? 'aut.ed.aiAccepted' : 'aut.ed.aiRejected'));
    } catch (e) { onError(e); }
  };

  /** The drafted comment was posted: the highlighted text gets the real (shared) comment mark. */
  const anchorThread = (ed: Editor, threadId: string) => {
    const r = getPending(ed.state);
    setPending(ed, null);
    if (r) ed.view.dispatch(ed.state.tr.addMark(r.from, r.to, ed.schema.marks.comment!.create({ threadId })));
  };

  const onComment = (ed: Editor) => {
    const { from, to, empty, $from } = ed.state.selection;
    if (empty) { toast.info(t('aut.cm.selectFirst')); return; }
    let clauseKey: string | null = null;
    for (let depth = $from.depth; depth > 0; depth--) {
      const n = $from.node(depth);
      if (n.type.name === 'clause' || n.type.name === 'section') { clauseKey = (n.attrs.stableKey as string | null) ?? null; break; }
    }
    const pendingId = `pending-${crypto.randomUUID()}`;
    setPending(ed, { from, to });
    setDraft({ pendingId, clauseKey, quote: ed.state.doc.textBetween(from, to, ' ').slice(0, 500) });
    setPanel('comments');
  };

  const onJump = (th: ThreadDto) => {
    const root = editor?.view.dom;
    const el = root?.querySelector(`[data-thread="${th.id}"]`) ?? (th.clauseKey ? root?.querySelector(`[data-key="${th.clauseKey}"]`) : null);
    if (!el) { toast.info(t('aut.cm.notInText')); return; }
    el.scrollIntoView({ behavior: 'smooth', block: 'center' });
    el.classList.add('epms-flash');
    setTimeout(() => el.classList.remove('epms-flash'), 1600);
  };

  const saveNow = async () => {
    if (!collab) return;
    await collab.saveNow();
    toast.success(t('aut.ed.savedNow'));
  };

  const exportAs = async (format: 'pdf' | 'docx', lang: 'en' | 'ar') => {
    const id = toast.info(t('aut.exp.preparing'));
    void id;
    try {
      await collab?.saveNow();
      const url = await runExport({ documentId: d.id, versionId: view.version.id, lang, format });
      window.location.assign(url);
    } catch (e) { if (e instanceof ApiError) onError(e); else toast.error(t(e instanceof Error && e.message === 'pdf_unavailable' ? 'aut.exp.pdfUnavailable' : 'aut.exp.failed')); }
  };

  const outline = stats.rows.length ? stats.rows.filter((r) => r.heading) : view.clauses.filter((c) => c.isHeading).map((c) => ({ key: c.stableKey, number: c.number, text: c.textPlain, heading: true, section: c.sectionKey }));
  const contentLang = view.variant.language;

  return (
    <div className="page !max-w-none" data-testid="editor-page">
      <Header view={view} editor={editor} collab={collab} onPreview={() => setPreview(true)} onExport={exportAs} />
      {view.readOnlyReason && <Callout icon={<Lock />} className="mt-3"><span data-testid="readonly-banner">{t(`aut.ro.${view.readOnlyReason}`)}</span></Callout>}
      {collab?.state === 'offline' && <Callout icon={<WifiOff />} className="mt-3 callout-warn"><span data-testid="offline-banner" role="status">{t('aut.ed.offlineBanner')}</span></Callout>}

      <div className="grid grid-cols-1 xl:grid-cols-[220px_1fr_340px] gap-4 mt-4">
        <aside className="card p-3 h-fit hidden xl:block xl:sticky xl:top-20" aria-label={t('aut.ed.outline')}>
          <div className="text-[11.5px] font-bold muted uppercase tracking-wide px-2 mb-2">{t('aut.ed.outline')}</div>
          <nav><ol data-testid="outline">
            {outline.map((s) => (
              <li key={s.key}><a href={`#${s.key}`} className="flex items-center gap-2 px-2 py-1.5 rounded-lg hover:bg-[var(--surface-2)] text-[13px]"
                onClick={(e) => { e.preventDefault(); const el = editor?.view.dom.querySelector(`[data-key="${s.key}"]`); el?.scrollIntoView({ behavior: 'smooth', block: 'start' }); }}>
                <span className="clause-n">{s.number}</span><span className="truncate" dir="auto">{s.text}</span></a></li>
            ))}
          </ol></nav>
          <div className="divider my-3" />
          <dl className="px-2 text-[12px] muted flex flex-col gap-1.5" data-testid="stats">
            <div className="flex justify-between"><dt>{t('aut.ed.words')}</dt><dd className="text-2 font-bold">{new Intl.NumberFormat(uiLang === 'ar' ? 'ar-u-nu-latn' : 'en').format(stats.words)}</dd></div>
            <div className="flex justify-between"><dt>{t('aut.ed.clauses')}</dt><dd className="text-2 font-bold">{stats.clauses}</dd></div>
            <div className="flex justify-between"><dt>{t('aut.ed.readTime')}</dt><dd className="text-2 font-bold">{t('aut.ed.minutes', { n: readingMinutes(stats.words, contentLang) })}</dd></div>
          </dl>
        </aside>

        <section className="card min-w-0" aria-label={t('aut.ed.editorCard')}>
          {uploaded ? <SourceMode view={view} onChanged={refetch} onConverted={(html) => { setPendingHtml(html); refetch(); }} /> : (
            editable && collab && !collab.ready
              ? <div className="p-10 flex flex-col gap-3" aria-busy="true"><span className="sr-only">{t('aut.ed.connecting')}</span>{[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-4 w-full" />)}</div>
              : null
          )}
          {!uploaded && !editable && view.canComment && (
            // Reviewers on an open approval task comment on the locked version (G-M04-2): select text, then this button.
            <div className="flex justify-end px-4 pt-3">
              <Button size="sm" variant="secondary" icon={<MessageSquarePlus />} onClick={() => editor && onComment(editor)} data-testid="review-comment">{t('aut.ed.comment')}</Button>
            </div>
          )}
          {!uploaded && (!editable || collab?.ready) && (
            <div lang={contentLang}>
              <PolicyEditor key={collab ? `c-${view.variant.id}-${view.variant.collabEpoch}` : `r-${view.variant.id}`} content={view.variant.content} collab={editable ? collab : null}
                editable={editable} lang={uiLang} typeName={typeName} user={user}
                onReady={(ed) => { setEditor(ed); computeStats(ed); }} onUpdate={computeStats}
                onAiDecision={(ed, k, dec) => void onAiDecision(ed, k, dec)} onComment={onComment}
                onBlocked={() => toast.error(t('aut.ed.mandatoryBlocked', { type: typeName }))} onSaveShortcut={() => void saveNow()} changed={changed}
                toolbarExtra={toolbarPanels.length ? toolbarPanels.map((P) => <P.component key={P.id} view={view} editor={editor} />) : undefined} />
            </div>
          )}
        </section>

        <aside className="card h-fit xl:sticky xl:top-20 min-w-0" aria-label={t('aut.ed.panels')}>
          {/* The side panel is narrow: its tabs wrap onto a second row instead of clipping the last one (FS-M04-2). */}
          <div className="px-3 border-b border-[var(--border)] [&_.tabs]:flex-wrap [&_.tabs]:px-0 [&_.tabs]:shadow-none">
            <Tabs label={t('aut.ed.panels')} value={panel} onChange={setPanel}
              items={[
                ...sidePanels.filter((x) => x.order < 50).map((x) => ({ id: x.id, label: t(x.labelKey) })),
                { id: 'comments', label: t('aut.p.comments') }, { id: 'files', label: t('aut.p.files') }, { id: 'meta', label: t('aut.p.meta') },
                ...sidePanels.filter((x) => x.order >= 50).map((x) => ({ id: x.id, label: t(x.labelKey) })),
              ]} />
          </div>
          <div role="tabpanel" aria-label={t(sidePanels.find((x) => x.id === panel)?.labelKey ?? `aut.p.${panel}`)}>
            {sidePanels.filter((x) => x.id === panel).map((x) => <x.component key={x.id} view={view} editor={editor} />)}
            {panel === 'comments' && <CommentsPanel view={view} draft={draft} refreshKey={commentsTick}
              onDraftSaved={(_pending, id) => { if (editor && editable) anchorThread(editor, id); else if (editor) setPending(editor, null); setDraft(null); }}
              onDraftCancel={() => { if (editor) setPending(editor, null); setDraft(null); }}
              onJump={onJump} notifyOthers={() => collab?.provider.sendStateless(JSON.stringify({ type: 'comments' }))} />}
            {panel === 'files' && <FilesPanel view={view} />}
            {panel === 'meta' && <DetailsPanel view={view} onChanged={() => { void qc.invalidateQueries({ queryKey: ['aut', 'editor', d.code] }); }} />}
          </div>
        </aside>
      </div>

      {preview && <PreviewModal view={view} onClose={() => setPreview(false)} beforeExport={() => collab?.saveNow() ?? Promise.resolve()} />}
    </div>
  );
}

function useTick(ms: number) {
  const [, set] = useState(0);
  useEffect(() => { const h = setInterval(() => set((n) => n + 1), ms); return () => clearInterval(h); }, [ms]);
}

function SaveStatus({ collab, view }: { collab: Collab | null; view: EditorView }) {
  const { t } = useTranslation();
  useTick(5000);
  const at = collab?.savedAt ?? (view.variant.savedAt ? new Date(view.variant.savedAt) : null);
  const secs = at ? Math.max(0, Math.round((Date.now() - at.getTime()) / 1000)) : null;
  const ago = secs === null ? t('aut.ed.neverSaved') : secs < 10 ? t('aut.ed.savedJustNow') : secs < 60 ? t('aut.ed.savedS', { n: secs }) : secs < 3600 ? t('aut.ed.savedM', { n: Math.floor(secs / 60) }) : t('aut.ed.savedLong');
  const state = collab?.state ?? 'saved';
  const icon = state === 'offline' ? <CloudOff className="ic c-warning" aria-hidden /> : state === 'saving' || state === 'connecting' ? <Loader2 className="ic animate-spin" aria-hidden /> : <CloudCheck className="ic c-success" aria-hidden />;
  const text = state === 'offline' ? t('aut.ed.offline') : state === 'saving' ? t('aut.ed.saving') : state === 'connecting' ? t('aut.ed.connecting') : state === 'reconnected' ? t('aut.ed.reconnected') : ago;
  // Only the state is announced; the ticking "n s ago" text would repeat every few seconds.
  const spoken = state === 'saved' ? t('aut.ed.savedNow') : text;
  return (
    <span className="flex items-center gap-1.5" data-testid="save-status" data-state={state}>
      {icon}<span aria-hidden>{text}</span><span className="sr-only" role="status" aria-live="polite">{spoken}</span>
    </span>
  );
}

function Header({ view, editor, collab, onPreview, onExport }: { view: EditorView; editor: Editor | null; collab: Collab | null; onPreview: () => void; onExport: (f: 'pdf' | 'docx', l: 'en' | 'ar') => void }) {
  const actions = useEditorPanels('action');
  const { t } = useTranslation();
  const L = useBilingual();
  const d = view.document;
  const title = d.masterLanguage === 'ar' ? d.titleAr ?? d.titleEn : d.titleEn ?? d.titleAr;
  const people = useMemo(() => {
    const live = new Map((collab?.peers ?? []).map((p) => [p.userId, p]));
    return [...live.values()];
  }, [collab?.peers]);
  return (
    <Card className="px-4 py-3 flex flex-wrap items-center gap-3" data-testid="editor-header">
      <Link to="/$page" params={{ page: 'documents' }} className="icon-btn" aria-label={t('aut.ed.back')} title={t('aut.ed.back')}><ArrowLeft className="ic flip-rtl" aria-hidden /></Link>
      <div className="min-w-0 flex-1">
        <div className="flex items-center gap-2 flex-wrap">
          <h1 className="font-bold text-[16px] truncate" dir="auto">{title}</h1>
          <StatusChip status={d.status} />
          <span className="tag font-mono" dir="ltr" data-testid="version-chip">{d.code} · {view.version.label}</span>
        </div>
        <div className="text-[12px] muted flex items-center gap-1.5 flex-wrap mt-0.5">
          <SaveStatus collab={collab} view={view} />
          <span aria-hidden>·</span>
          <span className="av-stack" data-testid="presence" aria-label={people.length ? t('aut.ed.presence', { n: people.length }) : undefined}>
            {people.map((p) => <span key={p.clientId} className="avatar sm" style={{ background: p.color, color: '#fff' }} title={p.name}>{p.initials || p.name.slice(0, 1)}</span>)}
            {!people.length && view.version.author && <Avatar name={L(view.version.author.nameEn, view.version.author.nameAr)} seed={view.version.author.id} size="sm" />}
          </span>
          {view.version.coAuthors.length > 0 && <span>{t('aut.ed.coauthorsN', { count: view.version.coAuthors.length })}</span>}
          {people.length > 0 && <span className="c-brand">· {t('aut.ed.editingNow', { count: people.length })}</span>}
        </div>
      </div>
      <div className="flex gap-2 flex-wrap">
        {actions.map((x) => <x.component key={x.id} view={view} editor={editor} />)}
        <Button variant="secondary" size="sm" icon={<Eye />} onClick={onPreview} data-testid="preview">{t('aut.ed.preview')}</Button>
        <DropdownMenu trigger={<Button variant="secondary" size="sm" icon={<Download />} data-testid="export">{t('aut.ed.export')}</Button>}
          sections={[{ label: t('aut.exp.title'), items: [
            { id: 'pdf-en', label: t('aut.exp.pdfEn'), onSelect: () => onExport('pdf', 'en') },
            { id: 'pdf-ar', label: t('aut.exp.pdfAr'), onSelect: () => onExport('pdf', 'ar') },
            { id: 'docx-en', label: t('aut.exp.docxEn'), onSelect: () => onExport('docx', 'en') },
            { id: 'docx-ar', label: t('aut.exp.docxAr'), onSelect: () => onExport('docx', 'ar') },
          ] }]} />
      </div>
    </Card>
  );
}

function PreviewModal({ view, onClose, beforeExport }: { view: EditorView; onClose: () => void; beforeExport: () => Promise<void> }) {
  const { t } = useTranslation();
  const [lang, setLang] = useState<'en' | 'ar'>(view.variant.language);
  const [url, setUrl] = useState<string | null>(null);
  const [error, setError] = useState(false);
  useEffect(() => {
    const ctrl = new AbortController();
    setUrl(null); setError(false);
    void (async () => {
      try {
        await beforeExport();
        setUrl(await runExport({ documentId: view.document.id, versionId: view.version.id, lang, format: 'pdf' }, ctrl.signal));
      } catch { if (!ctrl.signal.aborted) setError(true); }
    })();
    return () => ctrl.abort();
  }, [lang, view.document.id, view.version.id]); // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('aut.pv.title')} description={t('aut.pv.desc')} closeLabel={t('common.cancel')} size="xl"
      footer={<>
        <div className="seg me-auto" role="radiogroup" aria-label={t('aut.pv.lang')}>
          {(['en', 'ar'] as const).map((l) => <button key={l} type="button" role="radio" aria-checked={lang === l} className={cn(lang === l && 'on')} onClick={() => setLang(l)} lang={l}>{l === 'en' ? 'English' : 'العربية'}</button>)}
        </div>
        {url && <a className="btn btn-primary" href={url} data-testid="preview-download"><span className="ic" aria-hidden><Download /></span>{t('common.download')}</a>}
      </>}>
      <div className="max-h-[70vh] overflow-auto bg-[var(--surface-2)] rounded-xl p-4" data-testid="preview-body">
        {error ? <ScreenState kind="error" title={t('aut.exp.failed')} /> : url ? <PdfViewer url={url} label={t('aut.pv.title')} /> : (
          <div className="flex flex-col items-center gap-3 py-16 muted" role="status"><Loader2 className="ic animate-spin" aria-hidden />{t('aut.exp.preparing')}</div>
        )}
      </div>
    </Modal>
  );
}

function SourceMode({ view, onChanged, onConverted }: { view: EditorView; onChanged: () => void; onConverted: (html: string) => void }) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const src = view.variant.source;
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (src && !src.previewUrl && src.status !== 'rejected') { const h = setTimeout(onChanged, 3000); return () => clearTimeout(h); }
    return undefined;
  }, [src, onChanged]);

  const replace = async (file: File | undefined) => {
    if (!file) return;
    setBusy(true);
    try {
      const fileId = await uploadScanned(file, 'aut');
      await api.put(`/aut/versions/${view.version.id}/variants/${view.variant.language}/source`, { fileId });
      toast.success(t('aut.src.replaced'));
      onChanged();
    } catch (e) { if (e instanceof FileRejectedError) toast.error(t('aut.file.rejected')); else onError(e); } finally { setBusy(false); }
  };
  const convert = async () => {
    setBusy(true);
    try {
      const r = await api.post<ConvertResult>(`/aut/versions/${view.version.id}/variants/${view.variant.language}/convert`);
      setConfirm(false);
      if (r.warnings.length) toast.info(t('aut.src.warnings', { n: r.warnings.length }));
      onConverted(structureImportedHtml(r.html, t('aut.src.untitled')));
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <div data-testid="source-mode">
      <div className="flex flex-wrap items-center gap-2 px-4 py-3 border-b border-[var(--border)]">
        <FileUp className="ic c-brand" aria-hidden />
        <span className="text-[13px] font-semibold flex-1 min-w-[200px]">{t('aut.src.banner')}</span>
        <Tooltip content={t('aut.src.limits')}><span className="tag" tabIndex={0}>{t('aut.src.docLevel')}</span></Tooltip>
        {view.canEdit && <>
          <Button variant="secondary" size="sm" icon={<RefreshCw />} loading={busy} onClick={() => input.current?.click()}>{t('aut.src.replace')}</Button>
          {src?.convertible && view.allowDocxConvert && <Button variant="primary" size="sm" icon={<Wand2 />} onClick={() => setConfirm(true)} data-testid="convert">{t('aut.src.convert')}</Button>}
          <input ref={input} type="file" className="sr-only" tabIndex={-1} aria-hidden accept=".docx,.pdf" onChange={(e) => { void replace(e.target.files?.[0]); e.target.value = ''; }} />
        </>}
      </div>
      <div className="p-4 bg-[var(--surface-2)] rounded-b-2xl">
        {src?.status === 'rejected' ? <ScreenState kind="error" title={t('aut.file.rejected')} />
          : src?.previewUrl ? <PdfViewer url={src.previewUrl} label={src.name} />
          : <div className="flex flex-col items-center gap-3 py-16 muted" role="status"><Loader2 className="ic animate-spin" aria-hidden />{t('aut.src.preparing')}</div>}
      </div>
      <Modal open={confirm} onOpenChange={setConfirm} title={t('aut.src.convertT')} closeLabel={t('common.cancel')}
        footer={<><Button variant="ghost" onClick={() => setConfirm(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void convert()} data-testid="convert-confirm">{t('aut.src.convert')}</Button></>}>
        <div className="flex gap-3"><TriangleAlert className="ic c-warning shrink-0" aria-hidden />
          <div><p className="text-[13px]">{t('aut.src.convertD')}</p>
            <ul className="list-disc ps-5 mt-2 text-[13px] flex flex-col gap-1">{['formatting', 'tracked', 'comments', 'objects'].map((k) => <li key={k}>{t(`aut.src.lose.${k}`)}</li>)}</ul></div></div>
      </Modal>
    </div>
  );
}
