import { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Check, CircleCheck, CircleX, FileSpreadsheet, FileText, FileImage, File as FileIcon, MessageSquare, RotateCcw, Trash2, Upload, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Checkbox, Chip, Drawer, Field, IconButton, Input, Select, Skeleton, Textarea, toast, cn } from '@epms/ui';
import { useAgo, useApiErrorToast, useBilingual } from '../../iam/lib';
import { useSession } from '../../../lib/session';
import { FileRejectedError, etag, uploadScanned } from '../../adm/lib';
import { useCatalog, useLabels } from '../../lib/lib';
import type { Classification } from '../../lib/types';
import { PeoplePicker, usePeopleSearch } from '../components';
import { checkLabel, fileSize, mentionParts, withSecondLanguage } from '../lib';
import type { AttachmentDto, EditorView, PersonRef, ThreadDto } from '../types';

// ── Comments (AUT-05) ─────────────────────────────────────────────────────────────────────────────────────────

export interface CommentDraft { pendingId: string; clauseKey: string | null; quote: string }

/** A textarea with @mention suggestions; mentions are sent as @{userId} tokens. */
function MentionInput({ value, onChange, mentions, onMention, placeholder, label, onSubmit, testId, focusKey }: {
  value: string; onChange: (v: string) => void; mentions: Map<string, string>; onMention: (name: string, id: string) => void;
  placeholder: string; label: string; onSubmit: () => void; testId?: string;
  /** When set, the box takes focus each time it changes (a new comment was started from the editor). */
  focusKey?: string;
}) {
  const L = useBilingual();
  const { t } = useTranslation();
  const ref = useRef<HTMLTextAreaElement>(null);
  const [query, setQuery] = useState<string | null>(null);
  const [active, setActive] = useState(0);
  const people = usePeopleSearch();
  const list = query === null ? [] : people.items.slice(0, 6);
  useEffect(() => { if (focusKey) requestAnimationFrame(() => ref.current?.focus()); }, [focusKey]);
  useEffect(() => { if (query !== null) people.setQ(query); }, [query]); // eslint-disable-line react-hooks/exhaustive-deps

  const detect = (text: string, caret: number) => {
    const m = /(^|\s)@([^\s@]{0,30})$/.exec(text.slice(0, caret));
    setQuery(m ? m[2]! : null);
    setActive(0);
  };
  const pick = (u: { id: string; nameEn: string; nameAr: string | null }) => {
    const el = ref.current;
    if (!el) return;
    const caret = el.selectionStart;
    const name = L(u.nameEn, u.nameAr);
    const before = value.slice(0, caret).replace(/@([^\s@]{0,30})$/, `@${name} `);
    onChange(before + value.slice(caret));
    onMention(name, u.id);
    setQuery(null);
    requestAnimationFrame(() => { el.focus(); el.setSelectionRange(before.length, before.length); });
  };
  void mentions;
  return (
    <div className="relative">
      <Textarea ref={ref} value={value} rows={2} placeholder={placeholder} aria-label={label} data-testid={testId}
        aria-autocomplete="list" aria-expanded={list.length > 0} aria-controls={list.length ? 'mention-list' : undefined}
        onChange={(e) => { onChange(e.target.value); detect(e.target.value, e.target.selectionStart); }}
        onKeyDown={(e) => {
          if (list.length) {
            if (e.key === 'ArrowDown') { e.preventDefault(); setActive((a) => (a + 1) % list.length); return; }
            if (e.key === 'ArrowUp') { e.preventDefault(); setActive((a) => (a - 1 + list.length) % list.length); return; }
            if (e.key === 'Enter' || e.key === 'Tab') { e.preventDefault(); pick(list[active]!); return; }
            if (e.key === 'Escape') { e.preventDefault(); setQuery(null); return; }
          }
          if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); onSubmit(); }
        }} />
      {list.length > 0 && (
        <ul id="mention-list" role="listbox" aria-label={t('aut.cm.mentionList')} className="popover absolute z-20 inset-x-0 mt-1 !p-1 max-h-56 overflow-auto">
          {list.map((u, i) => (
            <li key={u.id} role="option" aria-selected={i === active} className={cn('flex items-center gap-2 px-2 py-1.5 rounded-lg cursor-pointer text-[13px]', i === active && 'bg-[var(--surface-2)]')}
              onMouseDown={(e) => { e.preventDefault(); pick(u); }} data-testid="mention-option">
              <Avatar name={L(u.nameEn, u.nameAr)} seed={u.id} size="sm" /><span>{L(u.nameEn, u.nameAr)}</span>
              {u.orgUnitEn && <span className="muted text-[11.5px] ms-auto">{L(u.orgUnitEn, u.orgUnitAr)}</span>}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/** "@Name" → "@{id}" for every mention picked from the list. */
const toBody = (text: string, mentions: Map<string, string>) => {
  let out = text;
  for (const [name, id] of [...mentions].sort((a, b) => b[0].length - a[0].length)) out = out.split(`@${name}`).join(`@{${id}}`);
  return out.trim();
};

function useComposer() {
  const [text, setText] = useState('');
  const [mentions] = useState(() => new Map<string, string>());
  return { text, setText, mentions, onMention: (n: string, id: string) => mentions.set(n, id), body: () => toBody(text, mentions), reset: () => { setText(''); mentions.clear(); } };
}

function Body({ text, people }: { text: string; people: PersonRef[] }) {
  const L = useBilingual();
  return (
    <div className="text-[13px] mt-1 whitespace-pre-wrap break-words" dir="auto">
      {mentionParts(text, people).map((p, i) => ('text' in p ? <span key={i}>{p.text}</span> : <span key={i} className="mention c-brand font-semibold">@{p.person ? L(p.person.nameEn, p.person.nameAr) : '…'}</span>))}
    </div>
  );
}

export function CommentsPanel({ view, draft, onDraftSaved, onDraftCancel, onJump, notifyOthers, refreshKey }: {
  view: EditorView; draft: CommentDraft | null; onDraftSaved: (pendingId: string, threadId: string) => void; onDraftCancel: (pendingId: string) => void;
  onJump: (t: ThreadDto) => void; notifyOthers: () => void; refreshKey: number;
}) {
  const { t } = useTranslation();
  const myId = useSession().me?.userId;
  const L = useBilingual();
  const ago = useAgo();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const key = ['aut', 'threads', view.variant.id];
  const threads = useApiQuery<ThreadDto[]>(key, `/aut/variants/${view.variant.id}/threads`, { refetchInterval: 30_000 });
  useEffect(() => { if (refreshKey) void threads.refetch(); }, [refreshKey]); // eslint-disable-line react-hooks/exhaustive-deps
  const [showResolved, setShowResolved] = useState(false);
  const newC = useComposer();
  const [busy, setBusy] = useState(false);
  const refresh = async () => { await qc.invalidateQueries({ queryKey: key }); notifyOthers(); };

  const create = async () => {
    if (!draft || !newC.text.trim()) return;
    setBusy(true);
    try {
      const th = await api.post<ThreadDto>(`/aut/variants/${view.variant.id}/threads`, { clauseKey: draft.clauseKey, quote: draft.quote, body: newC.body() });
      onDraftSaved(draft.pendingId, th.id);
      newC.reset();
      toast.success(t('aut.cm.added'));
      await refresh();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  const open = (threads.data ?? []).filter((x) => x.status === 'open');
  const resolved = (threads.data ?? []).filter((x) => x.status === 'resolved');
  return (
    <div className="card-b flex flex-col gap-3" data-testid="comments-panel">
      {draft && (
        <div className="p-3 rounded-xl border border-[var(--brand)] bg-[var(--brand-soft)]" data-testid="comment-draft">
          <div className="text-[12px] muted mb-1">{t('aut.cm.on')}</div>
          <blockquote className="text-[12.5px] italic border-s-2 border-[var(--brand)] ps-2 mb-2 line-clamp-3" dir="auto">{draft.quote}</blockquote>
          <MentionInput value={newC.text} onChange={newC.setText} mentions={newC.mentions} onMention={newC.onMention} placeholder={t('aut.cm.placeholder')} label={t('aut.cm.new')}
            onSubmit={() => void create()} testId="comment-input" focusKey={draft.pendingId} />
          <div className="flex justify-end gap-2 mt-2">
            <Button variant="ghost" size="sm" onClick={() => { onDraftCancel(draft.pendingId); newC.reset(); }}>{t('common.cancel')}</Button>
            <Button variant="primary" size="sm" loading={busy} disabled={!newC.text.trim()} onClick={() => void create()} data-testid="comment-post">{t('aut.cm.post')}</Button>
          </div>
        </div>
      )}
      {threads.isPending && <><Skeleton className="h-16" /><Skeleton className="h-16" /></>}
      {!threads.isPending && !open.length && !draft && (
        <div className="text-center py-6 text-[13px] muted"><MessageSquare className="ic block mx-auto mb-2" aria-hidden />{t('aut.cm.empty')}</div>
      )}
      {open.map((th) => <Thread key={th.id} th={th} onJump={onJump} onChanged={refresh} canComment={view.canComment ?? view.canEdit} canResolve={view.canEdit || th.createdBy?.id === myId} L={L} ago={ago} />)}
      {resolved.length > 0 && (
        <button type="button" className="text-[12.5px] c-brand font-semibold text-start" aria-expanded={showResolved} onClick={() => setShowResolved((v) => !v)}>
          {t(showResolved ? 'aut.cm.hideResolved' : 'aut.cm.showResolved', { n: resolved.length })}
        </button>
      )}
      {showResolved && resolved.map((th) => <Thread key={th.id} th={th} onJump={onJump} onChanged={refresh} canComment={view.canComment ?? view.canEdit} canResolve={view.canEdit || th.createdBy?.id === myId} L={L} ago={ago} />)}
      {!draft && (view.canComment ?? view.canEdit) && <p className="text-[12px] muted">{t('aut.cm.howTo')}</p>}
    </div>
  );
}

function Thread({ th, onJump, onChanged, canComment, canResolve, L, ago }: {
  th: ThreadDto; onJump: (t: ThreadDto) => void; onChanged: () => Promise<void>; canComment: boolean;
  /** Editors resolve any thread; a reviewer only the threads they started (G-M04-2). */
  canResolve: boolean;
  L: ReturnType<typeof useBilingual>; ago: ReturnType<typeof useAgo>;
}) {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [replying, setReplying] = useState(false);
  const reply = useComposer();
  const [busy, setBusy] = useState(false);
  const people = useMemo(() => th.comments.flatMap((c) => c.mentions), [th.comments]);
  const send = async () => {
    if (!reply.text.trim()) return;
    setBusy(true);
    try { await api.post(`/aut/threads/${th.id}/comments`, { body: reply.body() }); reply.reset(); setReplying(false); await onChanged(); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const resolve = async (resolved: boolean) => {
    try { await api.put(`/aut/threads/${th.id}/resolved`, { resolved }); toast.success(t(resolved ? 'aut.cm.resolved' : 'aut.cm.reopened')); await onChanged(); } catch (e) { onError(e); }
  };
  const del = async (id: string) => { try { await api.delete(`/aut/comments/${id}`); await onChanged(); } catch (e) { onError(e); } };
  return (
    <article className={cn('rounded-xl border border-[var(--border)] p-2.5', th.status === 'resolved' && 'opacity-70')} data-thread-card={th.id} aria-label={t('aut.cm.thread')}>
      <button type="button" className="flex items-center gap-1.5 text-[12px] mb-1 w-full text-start" onClick={() => onJump(th)} title={t('aut.cm.jump')}>
        {th.clauseNumber && <span className="tag font-mono" dir="ltr">§{th.clauseNumber}</span>}
        {th.detached && <Chip tone="amber">{t('aut.cm.detached')}</Chip>}
        {th.quote && <span className="muted truncate italic" dir="auto">“{th.quote}”</span>}
      </button>
      <ol className="flex flex-col gap-2">
        {th.comments.map((c) => (
          <li key={c.id} className="flex gap-2">
            {c.author && <Avatar name={L(c.author.nameEn, c.author.nameAr)} seed={c.author.id} size="sm" />}
            <div className="flex-1 min-w-0 p-2 rounded-xl bg-[var(--surface-2)]">
              <div className="text-[12px] flex items-center gap-1.5">
                <b>{c.author ? L(c.author.nameEn, c.author.nameAr) : t('aut.cm.someone')}</b>
                <time className="muted" dateTime={c.createdAt} title={new Date(c.createdAt).toLocaleString()}>{ago(c.createdAt)}</time>
                {c.editedAt && <span className="muted">· {t('aut.cm.edited')}</span>}
                {c.canDelete && <IconButton label={t('aut.cm.delete')} tone="danger" className="ms-auto !w-6 !h-6" onClick={() => void del(c.id)}><Trash2 /></IconButton>}
              </div>
              <Body text={c.body} people={people.length ? people : c.mentions} />
            </div>
          </li>
        ))}
      </ol>
      {th.status === 'resolved' && th.resolvedBy && <p className="text-[11.5px] muted mt-1.5">{t('aut.cm.resolvedBy', { name: L(th.resolvedBy.nameEn, th.resolvedBy.nameAr) })}</p>}
      {canComment && (
        <div className="mt-2">
          {replying ? (
            <>
              <MentionInput value={reply.text} onChange={reply.setText} mentions={reply.mentions} onMention={reply.onMention} placeholder={t('aut.cm.placeholder')} label={t('aut.cm.reply')} onSubmit={() => void send()} />
              <div className="flex justify-end gap-2 mt-1.5">
                <Button variant="ghost" size="sm" onClick={() => { setReplying(false); reply.reset(); }}>{t('common.cancel')}</Button>
                <Button variant="primary" size="sm" loading={busy} disabled={!reply.text.trim()} onClick={() => void send()}>{t('aut.cm.post')}</Button>
              </div>
            </>
          ) : (
            <div className="flex gap-1">
              {th.status === 'open' && <Button variant="ghost" size="sm" onClick={() => setReplying(true)}>{t('aut.cm.reply')}</Button>}
              {canResolve && (th.status === 'open'
                ? <Button variant="ghost" size="sm" icon={<Check />} onClick={() => void resolve(true)} data-testid="resolve">{t('aut.cm.resolve')}</Button>
                : <Button variant="ghost" size="sm" icon={<RotateCcw />} onClick={() => void resolve(false)}>{t('aut.cm.reopen')}</Button>)}
            </div>
          )}
        </div>
      )}
    </article>
  );
}

// ── Files (AUT-06) ────────────────────────────────────────────────────────────────────────────────────────────

const iconFor = (name: string) => (/\.(xlsx?|csv)$/i.test(name) ? [FileSpreadsheet, 't-green'] : /\.pdf$/i.test(name) ? [FileText, 't-red'] : /\.(png|jpe?g|gif|webp)$/i.test(name) ? [FileImage, 't-violet'] : /\.docx?$/i.test(name) ? [FileText, 't-sky'] : [FileIcon, 't-slate']) as [typeof FileIcon, string];

export function FilesPanel({ view }: { view: EditorView }) {
  const { t, i18n } = useTranslation();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const key = ['aut', 'attachments', view.version.id];
  const list = useApiQuery<AttachmentDto[]>(key, `/aut/versions/${view.version.id}/attachments`);
  const [uploading, setUploading] = useState<{ name: string; size: number }[]>([]);
  const [drag, setDrag] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const max = view.maxAttachmentMb;

  const add = async (files: FileList | null) => {
    for (const file of [...(files ?? [])]) {
      if (file.size > max * 1024 * 1024) { toast.error(t('aut.file.tooLarge', { name: file.name, n: max })); continue; }
      const row = { name: file.name, size: file.size };
      setUploading((u) => [...u, row]);
      try {
        const fileId = await uploadScanned(file, 'aut');
        await api.post(`/aut/versions/${view.version.id}/attachments`, { fileId });
        toast.success(t('aut.file.added', { name: file.name }));
      } catch (e) {
        if (e instanceof FileRejectedError) toast.error(t('aut.file.rejectedName', { name: file.name }));
        else onError(e);
      } finally {
        setUploading((u) => u.filter((x) => x !== row));
        await qc.invalidateQueries({ queryKey: key });
      }
    }
  };
  const remove = async (a: AttachmentDto) => {
    try { await api.delete(`/aut/attachments/${a.id}`); toast.success(t('aut.file.removed', { name: a.name })); await qc.invalidateQueries({ queryKey: key }); } catch (e) { onError(e); }
  };

  const statusChip = (s: AttachmentDto['status'] | 'scanning') => s === 'clean' ? <span className="c-success">{t('aut.file.clean')}</span>
    : s === 'rejected' ? <span className="c-danger">{t('aut.file.rejectedShort')}</span> : <span className="c-warning">{t('aut.file.scanning')}</span>;

  return (
    <div className="card-b flex flex-col gap-2" data-testid="files-panel">
      {list.isPending && <Skeleton className="h-14" />}
      <ul className="flex flex-col gap-2" aria-live="polite">
        {(list.data ?? []).map((a) => {
          const [Icon, tone] = iconFor(a.name);
          return (
            <li key={a.id} className="flex items-center gap-3 p-2.5 rounded-xl border border-[var(--border)]" data-attachment={a.name}>
              <span className={cn('tile sm', tone)} aria-hidden><Icon /></span>
              <div className="flex-1 min-w-0">
                {a.downloadUrl ? <a href={a.downloadUrl} className="text-[13px] font-semibold truncate block hover:underline" dir="auto">{a.name}</a> : <div className="text-[13px] font-semibold truncate" dir="auto">{a.name}</div>}
                <div className="text-[11.5px] muted">{fileSize(a.size, i18n.language)} · {statusChip(a.status)}</div>
              </div>
              {view.canEdit && <IconButton label={t('aut.file.remove', { name: a.name })} tone="danger" onClick={() => void remove(a)}><Trash2 /></IconButton>}
            </li>
          );
        })}
        {uploading.map((u, i) => {
          const [Icon, tone] = iconFor(u.name);
          return (
            <li key={`up-${i}`} className="flex items-center gap-3 p-2.5 rounded-xl border border-dashed border-[var(--border-strong)]" data-uploading={u.name}>
              <span className={cn('tile sm', tone)} aria-hidden><Icon /></span>
              <div className="flex-1 min-w-0"><div className="text-[13px] font-semibold truncate" dir="auto">{u.name}</div><div className="text-[11.5px] muted">{fileSize(u.size, i18n.language)} · {statusChip('scanning')}</div></div>
            </li>
          );
        })}
      </ul>
      {!list.isPending && !list.data?.length && !uploading.length && <p className="text-[12.5px] muted text-center py-2">{t('aut.file.none')}</p>}
      {view.canEdit && (
        <label className={cn('border-2 border-dashed rounded-xl p-4 text-center text-[12.5px] muted cursor-pointer', drag ? 'border-[var(--brand)] bg-[var(--brand-soft)]' : 'border-[var(--border-strong)]')}
          onDragOver={(e) => { e.preventDefault(); setDrag(true); }} onDragLeave={() => setDrag(false)} onDrop={(e) => { e.preventDefault(); setDrag(false); void add(e.dataTransfer.files); }}
          data-testid="attachment-drop">
          <Upload className="ic mx-auto mb-1" aria-hidden />
          {t('aut.file.drop', { n: max })}
          <input ref={input} type="file" multiple className="sr-only" onChange={(e) => { void add(e.target.files); e.target.value = ''; }} data-testid="attachment-input" />
        </label>
      )}
    </div>
  );
}

// ── Details ───────────────────────────────────────────────────────────────────────────────────────────────────

/** The Details audience row (G-M04-8): the people holding the version in force, or "set when publishing" before the first publication. */
export function audienceText(t: (k: string, o?: Record<string, unknown>) => string, current: { versionLabel: string; audience: number } | null) {
  return current ? t('aut.det.audienceNow', { n: current.audience.toLocaleString(), v: current.versionLabel }) : t('aut.det.audienceLater');
}

export function DetailsPanel({ view, onChanged }: { view: EditorView; onChanged: () => void }) {
  const { t } = useTranslation();
  const lbl = useLabels();
  const catalog = useCatalog();
  const onError = useApiErrorToast();
  const d = view.document;
  const [editing, setEditing] = useState(false);
  const category = catalog.data?.categories.find((c) => c.id === d.categoryId);
  // G-M04-8: M09 exists, so the audience of the version in force is shown (publishing sets it for a new version).
  const pub = useApiQuery<{ current: { versionLabel: string; audience: number } | null }>(['pub', 'status', d.id], `/pub/documents/${d.id}/status`, { retry: false });
  const rows: [string, string][] = [
    [t('aut.det.type'), lbl.type(d.typeCode)],
    [t('aut.det.owner'), d.owner ? lbl.L(d.owner.nameEn, d.owner.nameAr) : '—'],
    [t('aut.det.department'), lbl.dept(d.departmentCode)],
    [t('aut.det.category'), category ? lbl.L(category.nameEn, category.nameAr) : '—'],
    [t('aut.det.classification'), t(`lib.cls.${d.classification}`)],
    [t('aut.det.master'), t(`lib.lang.${d.masterLanguage}`, { defaultValue: d.masterLanguage })],
    [t('aut.det.review'), d.reviewFrequencyMonths ? t('aut.new.reviewEvery', { n: d.reviewFrequencyMonths }) : '—'],
    [t('aut.det.audience'), audienceText(t, pub.data?.current ?? null)],
  ];

  const setCoAuthors = async (ids: string[]) => {
    try { await api.put(`/aut/versions/${view.version.id}/coauthors`, { userIds: ids }); toast.success(t('aut.det.coauthorsSaved')); onChanged(); } catch (e) { onError(e); }
  };

  return (
    <div className="card-b flex flex-col gap-4 text-[13px]" data-testid="details-panel">
      <dl className="flex flex-col">
        {rows.map(([k, v]) => <div key={k} className="flex justify-between gap-3 py-1.5 border-b border-[var(--border)] last:border-0"><dt className="muted">{k}</dt><dd className="font-semibold text-end">{v}</dd></div>)}
      </dl>
      {view.canManage && <Button variant="secondary" size="sm" onClick={() => setEditing(true)} data-testid="edit-details">{t('aut.det.edit')}</Button>}

      <section aria-labelledby="coauthors-h">
        <h3 id="coauthors-h" className="text-[12px] font-bold muted uppercase tracking-wide mb-2">{t('aut.det.coauthors')}</h3>
        <ul className="flex flex-wrap gap-1.5">
          {view.version.coAuthors.map((p) => (
            <li key={p.id} className="tag !h-8 !ps-1">
              <Avatar name={lbl.L(p.nameEn, p.nameAr)} seed={p.id} size="sm" />{lbl.L(p.nameEn, p.nameAr)}
              {view.canManage && <button type="button" className="ms-1 muted hover:text-[var(--danger)]" aria-label={t('aut.det.removeCoauthor', { name: lbl.L(p.nameEn, p.nameAr) })}
                onClick={() => void setCoAuthors(view.version.coAuthors.filter((x) => x.id !== p.id).map((x) => x.id))}><X className="ic" aria-hidden /></button>}
            </li>
          ))}
          {!view.version.coAuthors.length && <li className="muted">{t('aut.det.noCoauthors')}</li>}
        </ul>
        {view.canManage && (
          <div className="mt-2"><PeoplePicker value={null} onChange={(id) => { if (!view.version.coAuthors.some((x) => x.id === id) && id !== view.version.author?.id) void setCoAuthors([...view.version.coAuthors.map((x) => x.id), id]); }} /></div>
        )}
      </section>

      <section aria-labelledby="checks-h">
        <h3 id="checks-h" className="text-[12px] font-bold muted uppercase tracking-wide mb-2">{t('aut.det.checks')}</h3>
        <ul className="flex flex-col gap-1" data-testid="submit-checks">
          {view.submitChecks.map((c) => (
            <li key={c.key} className="flex items-center gap-2">{c.ok ? <CircleCheck className="ic c-success" aria-hidden /> : <CircleX className="ic c-danger" aria-hidden />}<span>{checkLabel(t, c.key, view.clauses)}</span>
              <span className="sr-only">{t(c.ok ? 'aut.check.ok' : 'aut.check.notOk')}</span></li>
          ))}
        </ul>
      </section>
      {editing && <EditDetails view={view} onClose={() => setEditing(false)} onSaved={() => { setEditing(false); onChanged(); }} />}
    </div>
  );
}

function EditDetails({ view, onClose, onSaved }: { view: EditorView; onClose: () => void; onSaved: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const catalog = useCatalog();
  const onError = useApiErrorToast();
  const d = view.document;
  const other = d.masterLanguage === 'en' ? 'ar' : 'en';
  const [f, setF] = useState({ titleEn: d.titleEn ?? '', titleAr: d.titleAr ?? '', categoryId: d.categoryId, classification: d.classification, review: d.reviewFrequencyMonths ? String(d.reviewFrequencyMonths) : '', ownerId: d.owner?.id ?? null, ownerLabel: d.owner ? L(d.owner.nameEn, d.owner.nameAr) : '',
    second: (d.languages ?? []).includes(other) });
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true);
    try {
      await api.patch(`/lib/documents/${d.id}`, {
        titleEn: f.titleEn.trim() || null, titleAr: f.titleAr.trim() || null, categoryId: f.categoryId, classification: f.classification,
        reviewFrequencyMonths: f.review ? Number(f.review) : null, ownerId: f.ownerId, languages: withSecondLanguage(d.masterLanguage, f.second),
      }, etag(d.version));
      toast.success(t('aut.det.saved'));
      onSaved();
    } catch (e) {
      if (e instanceof ApiError && e.status === 412) { toast.error(t('aut.det.stale')); onSaved(); } else onError(e);
    } finally { setBusy(false); }
  };
  return (
    <Drawer open onOpenChange={(o) => !o && onClose()} title={t('aut.det.editT')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()}>{t('common.save')}</Button></>}>
      <div className="flex flex-col gap-4">
        <Field label={t('aut.new.titleEn')}>{(id) => <Input id={id} dir="ltr" value={f.titleEn} onChange={(e) => setF({ ...f, titleEn: e.target.value })} />}</Field>
        <Field label={t('aut.new.titleAr')}>{(id) => <Input id={id} dir="rtl" value={f.titleAr} onChange={(e) => setF({ ...f, titleAr: e.target.value })} />}</Field>
        <Field label={t('aut.new.category')}>{(id) => <Select id={id} value={f.categoryId} onChange={(e) => setF({ ...f, categoryId: e.target.value })} options={(catalog.data?.categories ?? []).map((c) => ({ value: c.id, label: L(c.nameEn, c.nameAr) }))} />}</Field>
        <Field label={t('aut.new.owner')}>{(id) => <PeoplePicker id={id} value={f.ownerId} valueLabel={f.ownerLabel} onChange={(v, label) => setF({ ...f, ownerId: v, ownerLabel: label })} />}</Field>
        <Field label={t('aut.new.classification')}>{(id) => <Select id={id} value={f.classification} onChange={(e) => setF({ ...f, classification: e.target.value as Classification })} options={(['public', 'internal', 'confidential', 'restricted'] as const).map((c) => ({ value: c, label: t(`lib.cls.${c}`) }))} />}</Field>
        <Checkbox label={t('aut.det.secondLanguage', { lang: t(`loc.lang.${other}`) })} checked={f.second} onChange={(e) => setF({ ...f, second: e.target.checked })} data-testid="det-second-language" />
        <Field label={t('aut.new.reviewFreq')}>{(id) => <Select id={id} value={f.review} onChange={(e) => setF({ ...f, review: e.target.value })} options={[{ value: '', label: t('aut.det.typeDefault') }, ...[6, 12, 24, 36].map((n) => ({ value: String(n), label: t('aut.new.reviewEvery', { n }) }))]} />}</Field>
      </div>
    </Drawer>
  );
}
