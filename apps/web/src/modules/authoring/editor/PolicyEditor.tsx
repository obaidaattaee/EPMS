import { useEffect, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { EditorContent, useEditor, useEditorState, type Editor } from '@tiptap/react';
import Collaboration from '@tiptap/extension-collaboration';
import CollaborationCaret from '@tiptap/extension-collaboration-caret';
import { EpmsImage, epmsExtensions } from '@epms/editor';
import {
  ArrowDown, ArrowUp, Asterisk, Bold, ImagePlus, Italic, Link2, List, ListOrdered, MessageSquarePlus, PanelTop, Quote, Redo2, Superscript, Table, Underline, Undo2, Languages,
} from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api } from '@epms/api-client';
import { Button, DropdownMenu, Field, Input, Modal, toast, cn } from '@epms/ui';
import { FileRejectedError, uploadScanned } from '../../adm/lib';
import { EditorChrome, chromeKey, type ChromeContext } from './chrome';
import { PendingComment } from './pending';
import { ClauseDrag, ClauseMove, canMoveClause, moveClause } from './move';
import './editor.css';
import type { Collab } from './useCollab';
import type { JsonNode } from '@epms/editor';

const imageUrls = new Map<string, Promise<string>>();
/** A fresh signed URL for an image stored by file id (signed URLs expire, so the stored `src` is only a fallback). */
function imageUrl(fileId: string) {
  let p = imageUrls.get(fileId);
  if (!p) {
    p = api.get<{ url: string }>(`/aut/images/${fileId}/url`).then((r) => r.url);
    imageUrls.set(fileId, p);
    p.catch(() => imageUrls.delete(fileId));
  }
  return p;
}

const WebImage = EpmsImage.extend({
  addNodeView() {
    return ({ node }) => {
      const img = document.createElement('img');
      const apply = (n: typeof node) => {
        img.alt = String(n.attrs.altEn || n.attrs.altAr || n.attrs.alt || '');
        if (n.attrs.fileId) void imageUrl(n.attrs.fileId as string).then((u) => { img.src = u; }).catch(() => { if (n.attrs.src) img.src = n.attrs.src as string; });
        else if (n.attrs.src) img.src = n.attrs.src as string;
      };
      apply(node);
      return { dom: img, update: (n) => { if (n.type.name !== 'image') return false; apply(n); return true; } };
    };
  },
});

export interface PolicyEditorProps {
  content: JsonNode;
  collab: Collab | null;
  editable: boolean;
  lang: 'en' | 'ar';
  /** The document type's name in the UI language, for "Required by the Policy template". */
  typeName: string;
  /** Shared with the caret extension: it owns the awareness "user" field, which presence reads too. */
  user: { id: string; name: string; color: string; initials: string };
  onReady: (editor: Editor) => void;
  onUpdate: (editor: Editor) => void;
  onAiDecision: (editor: Editor, stableKey: string, decision: 'accepted' | 'rejected') => void;
  onComment: (editor: Editor) => void;
  onBlocked: (keys: string[]) => void;
  onSaveShortcut: () => void;
  /** Chip text per clause key for clauses changed in this version (G-M05-2). */
  changed?: Record<string, string>;
  /** Controls other modules add at the end of the toolbar (editor slot area `toolbar`, G-M04-9). */
  toolbarExtra?: React.ReactNode;
}

/** The structured policy editor (M04 §5.3, §7.2): numbered sections and clauses, collaborative when a session is given. */
export function PolicyEditor(p: PolicyEditorProps) {
  const { t } = useTranslation();
  const cb = useRef(p);
  cb.current = p;
  const editorRef = useRef<Editor | null>(null);

  // Read on every render of the chrome decorations, so strings follow the UI language without rebuilding the editor.
  const chrome = useRef<ChromeContext>(null!);
  chrome.current = {
    lang: p.lang, editable: p.editable,
    labels: {
      aiEyebrow: t('aut.ed.aiEyebrow'), aiNeeds: t('aut.ed.aiNeeds'), accept: t('aut.ed.accept'), reject: t('aut.ed.reject'), regenerate: t('aut.ed.regenerate'),
      regenerateSoon: t('aut.ed.regenerateSoon'), locked: t('aut.ed.locked', { type: p.typeName }), guidance: t('aut.ed.guidance'),
    },
    onAiDecision: (key, decision) => { if (editorRef.current) cb.current.onAiDecision(editorRef.current, key, decision); },
    changed: p.changed,
  };
  const changedKey = JSON.stringify(p.changed ?? {});

  const extensions = useMemo(() => {
    const base = epmsExtensions({ collaboration: !!p.collab, guards: { onBlocked: (k) => cb.current.onBlocked(k) } }).filter((e) => e.name !== 'image');
    const list = [...base, WebImage.configure({ inline: false, allowBase64: false }), EditorChrome.configure({ context: () => chrome.current }), PendingComment, ClauseMove, ClauseDrag];
    if (p.collab) {
      list.push(Collaboration.configure({ document: p.collab.doc, field: 'default' }));
      list.push(CollaborationCaret.configure({ provider: p.collab.provider, user: p.user }));
    }
    return list;
    // The editor is rebuilt only when the collaboration session changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [p.collab?.doc]);

  const editor = useEditor({
    extensions,
    editable: p.editable,
    content: p.collab ? undefined : p.content,
    immediatelyRender: true,
    shouldRerenderOnTransaction: false,
    editorProps: {
      attributes: { id: 'editor-content', class: 'doc-body epms-doc', 'aria-label': t('aut.ed.content'), 'aria-multiline': 'true', role: 'textbox', 'data-testid': 'editor-content', spellcheck: 'true' },
      handleKeyDown: (_view, e) => {
        const mod = e.ctrlKey || e.metaKey;
        if (mod && !e.altKey && e.key.toLowerCase() === 's') { e.preventDefault(); cb.current.onSaveShortcut(); return true; }
        if (mod && e.altKey && (e.key.toLowerCase() === 'm' || e.code === 'KeyM')) { e.preventDefault(); if (editorRef.current) cb.current.onComment(editorRef.current); return true; }
        return false;
      },
    },
    // Deferred: the collaboration plugin can dispatch while the editor is being created during render.
    onUpdate: ({ editor: ed }) => queueMicrotask(() => { if (!ed.isDestroyed) cb.current.onUpdate(ed); }),
  }, [extensions]);
  // The live instance (React's development double mount can create and destroy a first one; never keep that one).
  editorRef.current = editor;
  useEffect(() => { if (editor && !editor.isDestroyed) cb.current.onReady(editor); }, [editor]);

  useEffect(() => { if (editor && !editor.isDestroyed) editor.setEditable(p.editable); }, [editor, p.editable]);
  // Language switch: redraw the chrome (labels) without touching the content.
  useEffect(() => { if (editor && !editor.isDestroyed) editor.view.dispatch(editor.state.tr.setMeta(chromeKey, true).setMeta('addToHistory', false)); }, [editor, p.lang, p.editable, p.typeName, changedKey]);
  useEffect(() => { if (editor && !editor.isDestroyed && p.collab) editor.commands.updateUser?.(p.user); }, [editor, p.collab, p.user]);

  if (!editor) return null;
  return (
    <div className="min-w-0">
      {p.editable && <Toolbar editor={editor} onComment={() => cb.current.onComment(editor)} extra={p.toolbarExtra} />}
      <div className="p-6 lg:p-10 epms-doc-wrap">
        <EditorContent editor={editor} />
      </div>
    </div>
  );
}

type Block = 'clause' | 'paragraph' | 'h2' | 'h3';

/** Callout kinds the content model knows (exports render `callout-{kind}`). */
export const CALLOUT_KINDS = ['info', 'note', 'warning'] as const;

/** Inside a callout: change its kind; elsewhere: insert a callout of that kind (G-M04-6). */
export function calloutCommand(editor: Editor, kind: (typeof CALLOUT_KINDS)[number]) {
  if (editor.isActive('callout')) editor.chain().focus().updateAttributes('callout', { kind }).run();
  else editor.chain().focus().insertContent({ type: 'callout', attrs: { kind }, content: [{ type: 'paragraph' }] }).run();
}

/** Row, column and header-row commands for the table around the cursor (G-M04-3). */
export function tableActions(editor: Editor): { id: string; run: () => void }[] {
  const c = () => editor.chain().focus();
  return [
    { id: 'rowAbove', run: () => c().addRowBefore().run() },
    { id: 'rowBelow', run: () => c().addRowAfter().run() },
    { id: 'deleteRow', run: () => c().deleteRow().run() },
    { id: 'colBefore', run: () => c().addColumnBefore().run() },
    { id: 'colAfter', run: () => c().addColumnAfter().run() },
    { id: 'deleteCol', run: () => c().deleteColumn().run() },
    { id: 'headerRow', run: () => c().toggleHeaderRow().run() },
    { id: 'deleteTable', run: () => c().deleteTable().run() },
  ];
}

function Toolbar({ editor, onComment, extra }: { editor: Editor; onComment: () => void; extra?: React.ReactNode }) {
  const { t } = useTranslation();
  const [linkOpen, setLinkOpen] = useState(false);
  const [href, setHref] = useState('');
  const [noteOpen, setNoteOpen] = useState(false);
  const [note, setNote] = useState('');
  // An uploaded image waits here until its English and Arabic descriptions (alt text) are given (AUT-01, accessibility).
  const [img, setImg] = useState<{ fileId: string; url: string; altEn: string; altAr: string } | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const bar = useRef<HTMLDivElement>(null);
  const mac = typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform);
  const k = (s: string) => s.replace('Mod', mac ? '⌘' : 'Ctrl').replace('Alt', mac ? '⌥' : 'Alt');

  const s = useEditorState({
    editor,
    selector: ({ editor: e }) => ({
      block: (e.isActive('heading', { level: 2 }) ? 'h2' : e.isActive('heading', { level: 3 }) ? 'h3' : e.isActive('paragraph') ? 'paragraph' : 'clause') as Block,
      inSectionHeading: e.isActive('heading', { level: 1 }),
      bold: e.isActive('bold'), italic: e.isActive('italic'), underline: e.isActive('underline'), bullet: e.isActive('bulletList'), ordered: e.isActive('orderedList'),
      quote: e.isActive('blockquote'), sup: e.isActive('superscript'), link: e.isActive('link'), dir: (e.getAttributes('clause').dir as string | undefined) ?? 'auto',
      inClause: e.isActive('clause'), canUndo: e.can().undo(), canRedo: e.can().redo(), hasSelection: !e.state.selection.empty,
      canUp: canMoveClause(e.state, -1), canDown: canMoveClause(e.state, 1), inTable: e.isActive('table'), headerRow: e.isActive('tableHeader'),
      inCallout: e.isActive('callout'), calloutKind: (e.getAttributes('callout').kind as string | undefined) ?? 'info',
    }),
  });

  const setBlock = (b: Block) => {
    const c = editor.chain().focus();
    if (b === 'h2' || b === 'h3') c.setNode('heading', { level: b === 'h2' ? 2 : 3 }).run();
    else c.setNode(b).run();
  };

  const insertImage = async (file: File | undefined) => {
    if (!file) return;
    if (!/^image\/(png|jpeg|gif|webp)$/.test(file.type)) { toast.error(t('aut.ed.imageType')); return; }
    const pending = toast.info(t('aut.file.scanning'));
    void pending;
    try {
      const fileId = await uploadScanned(file, 'aut');
      const url = await imageUrl(fileId);
      setImg({ fileId, url, altEn: file.name.replace(/\.[^.]+$/, '').replace(/[-_]+/g, ' '), altAr: '' });
    } catch (e) { toast.error(e instanceof FileRejectedError ? t('aut.file.rejected') : t('dk.toastErr')); }
  };

  // Roving focus: arrows move between controls, Esc returns to the text.
  const onKeyDown = (e: ReactKeyboardEvent) => {
    const items = [...(bar.current?.querySelectorAll<HTMLElement>('button:not([disabled]), select') ?? [])];
    const i = items.indexOf(document.activeElement as HTMLElement);
    const rtl = document.dir === 'rtl';
    if (e.key === 'Escape') { e.preventDefault(); editor.commands.focus(); return; }
    if (i < 0 || (e.target as HTMLElement).tagName === 'SELECT' && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) return;
    const next = (e.key === 'ArrowRight') !== rtl ? 1 : -1;
    if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') { e.preventDefault(); items[(i + next + items.length) % items.length]?.focus(); }
    if (e.key === 'Home') { e.preventDefault(); items[0]?.focus(); }
    if (e.key === 'End') { e.preventDefault(); items.at(-1)?.focus(); }
  };

  const B = ({ label, keys, on, active, disabled, children, testId }: { label: string; keys?: string; on: () => void; active?: boolean; disabled?: boolean; children: React.ReactNode; testId?: string }) => (
    <button type="button" className={cn('icon-btn', active && 'on')} aria-label={keys ? `${label} (${k(keys)})` : label} title={keys ? `${label} (${k(keys)})` : label}
      aria-pressed={active ?? undefined} disabled={disabled} onMouseDown={(e) => e.preventDefault()} onClick={on} data-testid={testId}>
      <span className="ic" aria-hidden>{children}</span>
    </button>
  );

  return (
    <>
      <div ref={bar} role="toolbar" aria-label={t('aut.ed.toolbar')} aria-controls="editor-content" onKeyDown={onKeyDown} data-testid="editor-toolbar"
        className="flex flex-wrap items-center gap-1 px-3 py-2 border-b border-[var(--border)] sticky top-16 bg-[var(--surface)] z-10 rounded-t-2xl">
        <select className="input input-sm" style={{ width: 'auto' }} aria-label={t('aut.ed.blockType')} value={s.inSectionHeading ? '' : s.block} disabled={s.inSectionHeading}
          onChange={(e) => setBlock(e.target.value as Block)} data-testid="block-type">
          {s.inSectionHeading && <option value="">{t('aut.ed.block.section')}</option>}
          <option value="clause">{t('aut.ed.block.clause')}</option>
          <option value="paragraph">{t('aut.ed.block.paragraph')}</option>
          <option value="h2">{t('aut.ed.block.h2')}</option>
          <option value="h3">{t('aut.ed.block.h3')}</option>
        </select>
        <B label={t('aut.ed.bold')} keys="Mod+B" active={s.bold} on={() => editor.chain().focus().toggleBold().run()}><Bold /></B>
        <B label={t('aut.ed.italic')} keys="Mod+I" active={s.italic} on={() => editor.chain().focus().toggleItalic().run()}><Italic /></B>
        <B label={t('aut.ed.underline')} keys="Mod+U" active={s.underline} on={() => editor.chain().focus().toggleUnderline().run()}><Underline /></B>
        <span className="w-px h-5 bg-[var(--border)] mx-1" aria-hidden />
        <B label={t('aut.ed.bullet')} keys="Mod+Shift+8" active={s.bullet} on={() => editor.chain().focus().toggleBulletList().run()}><List /></B>
        <B label={t('aut.ed.ordered')} keys="Mod+Shift+7" active={s.ordered} on={() => editor.chain().focus().toggleOrderedList().run()}><ListOrdered /></B>
        <B label={t('aut.ed.table')} on={() => editor.chain().focus().insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run()} testId="tb-table"><Table /></B>
        {s.inTable && (
          <DropdownMenu align="start" trigger={<button type="button" className="icon-btn on" aria-label={t('aut.ed.tableMenu')} title={t('aut.ed.tableMenu')} data-testid="tb-table-menu"><span className="ic" aria-hidden><Table /></span></button>}
            sections={[{ label: t('aut.ed.tableMenu'), items: tableActions(editor).map((a) => ({ id: a.id, label: t(`aut.ed.tbl.${a.id}`), onSelect: a.run })) }]} />
        )}
        <B label={t('aut.ed.image')} on={() => fileInput.current?.click()}><ImagePlus /></B>
        <B label={t('aut.ed.link')} active={s.link} on={() => { setHref((editor.getAttributes('link').href as string | undefined) ?? 'https://'); setLinkOpen(true); }}><Link2 /></B>
        <B label={t('aut.ed.quote')} keys="Mod+Shift+B" active={s.quote} on={() => editor.chain().focus().toggleBlockquote().run()}><Quote /></B>
        {/* G-M04-6: callout kind (information, note, warning); inside a callout the menu changes its kind. */}
        <DropdownMenu align="start" trigger={<button type="button" className={cn('icon-btn', s.inCallout && 'on')} aria-label={t('aut.ed.callout')} title={t('aut.ed.callout')} data-testid="tb-callout"><span className="ic" aria-hidden><PanelTop /></span></button>}
          sections={[{ label: t('aut.ed.callout'), items: CALLOUT_KINDS.map((k) => ({ id: k, label: t(`aut.ed.calloutKind.${k}`), checked: s.inCallout ? s.calloutKind === k : undefined,
            onSelect: () => calloutCommand(editor, k) })) }]} />
        <B label={t('aut.ed.footnote')} on={() => { setNote(''); setNoteOpen(true); }} testId="tb-footnote"><Asterisk /></B>
        <B label={t('aut.ed.superscript')} keys="Mod+." active={s.sup} on={() => editor.chain().focus().toggleSuperscript().run()}><Superscript /></B>
        <DropdownMenu align="start" trigger={<button type="button" className="icon-btn" aria-label={t('aut.ed.dir')} title={t('aut.ed.dir')} disabled={!s.inClause}><span className="ic" aria-hidden><Languages /></span></button>}
          sections={[{ label: t('aut.ed.dir'), items: (['auto', 'ltr', 'rtl'] as const).map((d) => ({ id: d, label: t(`aut.ed.dir.${d}`), checked: s.dir === d, onSelect: () => editor.chain().focus().updateAttributes('clause', { dir: d }).run() })) }]} />
        <span className="w-px h-5 bg-[var(--border)] mx-1" aria-hidden />
        <B label={t('aut.ed.moveUp')} keys="Alt+↑" disabled={!s.canUp} on={() => { moveClause(editor.state, -1, (tr) => editor.view.dispatch(tr)); editor.commands.focus(); }} testId="tb-move-up"><ArrowUp /></B>
        <B label={t('aut.ed.moveDown')} keys="Alt+↓" disabled={!s.canDown} on={() => { moveClause(editor.state, 1, (tr) => editor.view.dispatch(tr)); editor.commands.focus(); }} testId="tb-move-down"><ArrowDown /></B>
        <span className="w-px h-5 bg-[var(--border)] mx-1" aria-hidden />
        <B label={t('aut.ed.comment')} keys="Mod+Alt+M" disabled={!s.hasSelection} on={onComment} testId="tb-comment"><MessageSquarePlus /></B>
        <B label={t('aut.ed.undo')} keys="Mod+Z" disabled={!s.canUndo} on={() => editor.chain().focus().undo().run()}><Undo2 /></B>
        <B label={t('aut.ed.redo')} keys="Mod+Shift+Z" disabled={!s.canRedo} on={() => editor.chain().focus().redo().run()}><Redo2 /></B>
        {extra && <><span className="w-px h-5 bg-[var(--border)] mx-1" aria-hidden /><span className="contents" data-testid="toolbar-extra">{extra}</span></>}
        <input ref={fileInput} type="file" accept="image/png,image/jpeg,image/gif,image/webp" className="sr-only" tabIndex={-1} aria-hidden data-testid="image-file" onChange={(e) => { void insertImage(e.target.files?.[0]); e.target.value = ''; }} />
      </div>
      <Modal open={linkOpen} onOpenChange={setLinkOpen} title={t('aut.ed.linkT')} closeLabel={t('common.cancel')}
        footer={<>
          {s.link && <Button variant="ghost" onClick={() => { editor.chain().focus().extendMarkRange('link').unsetLink().run(); setLinkOpen(false); }}>{t('aut.ed.unlink')}</Button>}
          <Button variant="primary" onClick={() => {
            const v = href.trim();
            if (!/^(https?:\/\/|mailto:)/i.test(v)) { toast.error(t('aut.ed.linkInvalid')); return; }
            editor.chain().focus().extendMarkRange('link').setLink({ href: v }).run();
            setLinkOpen(false);
          }}>{t('common.save')}</Button>
        </>}>
        <Field label={t('aut.ed.linkUrl')}>{(id) => <Input id={id} dir="ltr" value={href} onChange={(e) => setHref(e.target.value)} autoFocus />}</Field>
      </Modal>
      <Modal open={noteOpen} onOpenChange={setNoteOpen} title={t('aut.ed.footnoteT')} closeLabel={t('common.cancel')}
        footer={<Button variant="primary" disabled={!note.trim()} onClick={() => {
          editor.chain().focus().insertContent({ type: 'footnote', attrs: { text: note.trim() } }).run();
          setNoteOpen(false);
        }} data-testid="footnote-save">{t('common.save')}</Button>}>
        <Field label={t('aut.ed.footnoteText')}>{(id) => <Input id={id} dir="auto" value={note} onChange={(e) => setNote(e.target.value)} autoFocus data-testid="footnote-text" />}</Field>
      </Modal>
      <Modal open={img !== null} onOpenChange={(o) => { if (!o) setImg(null); }} title={t('aut.ed.imageAltT')} description={t('aut.ed.imageAltD')} closeLabel={t('common.cancel')}
        footer={<Button variant="primary" disabled={!img?.altEn.trim() || !img?.altAr.trim()} onClick={() => {
          if (!img) return;
          editor.chain().focus().setImage({ src: img.url, alt: img.altEn.trim() })
            .updateAttributes('image', { fileId: img.fileId, altEn: img.altEn.trim(), altAr: img.altAr.trim() }).run();
          setImg(null);
        }} data-testid="image-alt-save">{t('aut.ed.imageInsert')}</Button>}>
        <div className="grid gap-3">
          <Field label={t('aut.ed.imageAltEn')} required>{(id) => <Input id={id} dir="ltr" lang="en" value={img?.altEn ?? ''} autoFocus data-testid="image-alt-en"
            onChange={(e) => setImg((v) => (v ? { ...v, altEn: e.target.value } : v))} />}</Field>
          <Field label={t('aut.ed.imageAltAr')} required>{(id) => <Input id={id} dir="rtl" lang="ar" value={img?.altAr ?? ''} data-testid="image-alt-ar"
            onChange={(e) => setImg((v) => (v ? { ...v, altAr: e.target.value } : v))} />}</Field>
        </div>
      </Modal>
    </>
  );
}
