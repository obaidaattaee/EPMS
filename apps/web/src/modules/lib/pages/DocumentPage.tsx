import { attachmentBadge, emitAttachmentOpened, setReadingLanguage } from '../reading';
import { useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import { Link, useNavigate, useParams, useRouterState, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Archive, Building2, CalendarClock, CalendarDays, Eye, FileText, GitCommitHorizontal, Link2, Network, Paperclip, Plus, Trash2, Download } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiQuery } from '@epms/api-client';
import {
  Avatar, Button, Callout, Card, CardHeader, Chip, Field, IconButton, Input, Modal, OverdueFlag, PillTabs, ScreenState, Select, Skeleton, StatusChip, Tabs, Tag, toast,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast } from '../../iam/lib';
import { useFmt, Stat } from '../../adm/components';
import { CategoryTile, ClassificationChip, DocLink, FavouriteButton, useLabels } from '../lib';
import { allDocumentPanels, outdatedClauseLink, subscribePanels, useReaderLanguageSlot, type DocumentPanel, type ReaderLanguageState } from '../slots';
import { ClauseRenderer } from '../../../lib/ClauseRenderer';
import type { DocumentDetail, DocumentLink, PublishedContent } from '../types';
import type { DocumentSearch } from '../routes';

const KINDS = ['implements', 'supports', 'references', 'supersedes'] as const;

/** Visible panels of an area: registered, flag on, permission held. */
function usePanels(area: DocumentPanel['area']) {
  const { can, flags } = useSession();
  const all = useSyncExternalStore(subscribePanels, allDocumentPanels);
  return useMemo(() => all.filter((p) => p.area === area && (!p.flag || flags[p.flag]) && (!p.permission || can(p.permission))), [all, area, can, flags]);
}

/** Document page frame (M03 §7.3). Unknown and invisible documents look the same (404, never 403). */
export function DocumentPage() {
  const { t, i18n } = useTranslation();
  const { code } = useParams({ from: '/documents/$code' });
  const detail = useApiQuery<DocumentDetail>(['lib', 'doc', code], `/lib/documents/${encodeURIComponent(code)}`, { retry: (n, e) => e.status !== 404 && n < 2 });

  if (detail.isPending) return <Page><Card className="p-6"><Skeleton className="h-6 w-1/3" /><Skeleton className="h-8 w-2/3 mt-4" /><Skeleton className="h-4 w-1/2 mt-4" /></Card><Card className="mt-4 p-6"><Skeleton className="h-40 w-full" /></Card></Page>;
  if (detail.error) {
    return (
      <Page><Card className="mt-6 max-w-xl mx-auto">
        {detail.error.status === 404
          ? <ScreenState kind="notFound" title={t('lib.doc.notFound.t')} description={t('lib.doc.notFound.d')} action={<Link to="/$page" params={{ page: 'library' }} className="btn btn-primary">{t('lib.doc.backToLibrary')}</Link>} />
          : <ScreenState kind="error" traceId={detail.error.traceId} onRetry={() => void detail.refetch()} />}
      </Card></Page>
    );
  }
  return <DocumentLoaded d={detail.data} uiLang={i18n.language === 'ar' ? 'ar' : 'en'} />;
}

/**
 * The loaded document. The reading language comes from the reader-language provider (M06, LOC-05) when one is registered: the user's
 * preferred language by default, the master with notice A when there's no translation, banner B when the translation lags.
 */
function DocumentLoaded({ d, uiLang }: { d: DocumentDetail; uiLang: 'en' | 'ar' }) {
  const { t } = useTranslation();
  // G-M12-2 / G-M12-3: tab and content language live in the URL (?tab=, ?lang=) so links and reloads keep them.
  const search = useSearch({ from: '/documents/$code' }) as DocumentSearch;
  const navigate = useNavigate();
  const requested = search.lang ?? null;
  const setRequested = (l: 'en' | 'ar' | null) => void navigate({ to: '/documents/$code', params: { code: d.document.code }, search: { ...search, lang: l ?? undefined }, replace: true });
  const reader = useReaderLanguageSlot(d, requested);
  const lang = reader?.lang ?? requested ?? uiLang;
  const tabs = usePanels('tab');
  const known = ['content', 'related', 'attachments', ...tabs.map((p) => p.id)];
  const tab = search.tab && known.includes(search.tab) ? search.tab : 'content';
  const setTab = (v: string) => void navigate({ to: '/documents/$code', params: { code: d.document.code }, search: { ...search, tab: v === 'content' ? undefined : v }, replace: true });
  const side = usePanels('side');
  const doc = d.document;
  const tabItems = [
    { id: 'content', label: t('lib.doc.tab.content') },
    { id: 'related', label: t('lib.doc.tab.related'), count: d.related.length + d.children.length + (d.parent ? 1 : 0) },
    { id: 'attachments', label: t('lib.doc.tab.attachments') },
    ...tabs.map((p) => ({ id: p.id, label: t(p.labelKey) })),
  ];
  const Extra = tabs.find((p) => p.id === tab)?.component;
  useEffect(() => setReadingLanguage(doc.code, lang), [doc.code, lang]);

  return (
    <Page>
      <DocumentHeader d={d} lang={lang} onLang={setRequested} reader={reader} />
      {doc.status === 'retired' && <Callout icon={<Archive />} className="mt-3"><span data-testid="retired-banner">{t('lib.doc.retiredBanner')}</span></Callout>}
      {/* Under revision: a published version stays in force while the next one is prepared (FS-M09-1). */}
      {doc.status === 'under_revision'
        ? <Callout icon={<FileText />} className="mt-3"><span data-testid="revision-banner">{t('lib.doc.revisionBanner', { v: doc.versionLabel ?? '' })}</span></Callout>
        : !['published', 'retired'].includes(doc.status) && <Callout icon={<FileText />} className="mt-3">{t('lib.doc.draftBanner')}</Callout>}

      <div className="grid xl:grid-cols-[1fr_320px] gap-4 mt-4">
        <Card className="min-w-0">
          <div className="px-4 pt-2 border-b border-[var(--border)] overflow-x-auto"><Tabs label={t('lib.doc.tabs')} value={tab} onChange={setTab} items={tabItems} /></div>
          <div role="tabpanel" aria-label={tabItems.find((x) => x.id === tab)?.label as string} data-testid={`tab-${tab}`}>
            {tab === 'content' && <ContentTab code={doc.code} lang={lang} reader={reader} />}
            {tab === 'related' && <RelatedTab d={d} />}
            {tab === 'attachments' && <AttachmentsTab code={doc.code} documentId={doc.id} />}
            {Extra && <Extra detail={d} />}
          </div>
        </Card>
        <aside className="flex flex-col gap-4 min-w-0" aria-label={t('lib.doc.metadata')}>
          {side.filter((p) => p.bare).map((p) => { const C = p.component; return <C key={p.id} detail={d} />; })}
          <DetailsCard d={d} />
          {side.filter((p) => !p.bare).map((p) => { const C = p.component; return <Card key={p.id} data-panel={p.id}><CardHeader title={t(p.labelKey)} /><div className="card-b"><C detail={d} /></div></Card>; })}
        </aside>
      </div>
    </Page>
  );
}

function DocumentHeader({ d, lang, onLang, reader }: { d: DocumentDetail; lang: 'en' | 'ar'; onLang: (l: 'en' | 'ar') => void; reader: ReaderLanguageState | null }) {
  const { t } = useTranslation();
  const actions = usePanels('action');
  const flags = usePanels('flag');
  const fmt = useFmt();
  const lbl = useLabels();
  const doc = d.document;
  const title = lang === 'ar' ? doc.titleAr ?? doc.titleEn : doc.titleEn ?? doc.titleAr;
  const fallback = lang === 'ar' ? !doc.titleAr : !doc.titleEn;
  const copy = async () => {
    try { await navigator.clipboard.writeText(window.location.href.split('#')[0]!); toast.success(t('lib.doc.linkCopied')); } catch { toast.error(t('dk.toastErr')); }
  };
  return (
    <>
      <Card className="p-5" data-testid="doc-header">
        <div className="flex flex-wrap gap-4 items-start">
          <CategoryTile category={doc.category} />
          <div className="flex-1 min-w-[240px]">
            <div className="flex flex-wrap items-center gap-1.5">
              <Tag className="font-mono">{doc.code}</Tag>
              <StatusChip status={doc.status} />
              <ClassificationChip value={doc.classification} />
              <Tag>{lbl.type(doc.typeCode)}</Tag>
              {doc.versionLabel && <Tag><GitCommitHorizontal className="ic" aria-hidden />{t('lib.versionN', { v: doc.versionLabel })}</Tag>}
              {doc.overdue && <OverdueFlag />}
              {flags.map((p) => { const F = p.component; return <F key={p.id} detail={d} />; })}
            </div>
            <h2 className="text-[22px] font-bold mt-2 leading-snug" lang={fallback ? (lang === 'ar' ? 'en' : 'ar') : lang} dir="auto">{title}</h2>
            <div className="flex flex-wrap items-center gap-x-4 gap-y-1.5 mt-2 text-[12.5px] text-2">
              {doc.owner && <span className="flex items-center gap-1.5"><Avatar name={lbl.L(doc.owner.nameEn, doc.owner.nameAr)} seed={doc.owner.id} size="sm" />{lbl.L(doc.owner.nameEn, doc.owner.nameAr)}{!doc.owner.active && <Chip tone="amber">{t('lib.ownerInactive')}</Chip>}</span>}
              <span className="flex items-center gap-1.5"><Building2 className="ic" aria-hidden />{lbl.dept(doc.departmentCode)}</span>
              {doc.effectiveDate && <span className="flex items-center gap-1.5"><CalendarDays className="ic" aria-hidden />{t('lib.col.effective')}: {fmt.day(doc.effectiveDate)}</span>}
              {doc.nextReviewDate && <span className="flex items-center gap-1.5"><CalendarClock className="ic" aria-hidden />{t('lib.col.nextReview')}: {fmt.day(doc.nextReviewDate)}</span>}
              <span className="flex items-center gap-1.5"><Eye className="ic" aria-hidden />{t('lib.doc.views', { n: d.views })}</span>
            </div>
          </div>
          <div className="flex flex-col items-end gap-2 max-w-full">
            <PillTabs label={t('lib.doc.reading')} value={lang} onChange={(v) => onLang(v as 'en' | 'ar')} items={(['en', 'ar'] as const).map((l) => {
              const off = !!reader && !reader.available.includes(l);
              return { id: l, label: l === 'en' ? 'EN' : 'العربية', disabled: off, hint: off ? t(l === 'ar' ? 'lib.doc.notInAr' : 'lib.doc.notInEn') : undefined, testId: `read-${l}` };
            })} />
            <div className="flex flex-wrap justify-end gap-2">
              {actions.map((p) => { const A = p.component; return <A key={p.id} detail={d} />; })}
              <FavouriteButton id={doc.id} title={lbl.title(doc)} on={doc.favourite} />
              <Button variant="secondary" size="sm" icon={<Link2 />} onClick={() => void copy()} data-testid="copy-link">{t('lib.doc.copyLink')}</Button>
            </div>
          </div>
        </div>
      </Card>
      {reader ? reader.notice : fallback && <Callout icon={<FileText />} className="mt-3"><span data-testid="fallback-banner">{t(lang === 'ar' ? 'lib.doc.fallback' : 'lib.doc.fallbackEn')}</span></Callout>}
    </>
  );
}

function ContentTab({ code, lang, reader }: { code: string; lang: 'en' | 'ar'; reader: ReaderLanguageState | null }) {
  const { t } = useTranslation();
  const content = useApiQuery<PublishedContent>(['lib', 'content', code], `/lib/documents/${encodeURIComponent(code)}/content`);
  const hash = useRouterState({ select: (s) => s.location.hash });
  const [flash, setFlash] = useState<string | null>(null);
  useEffect(() => {
    if (!content.data || !hash) return;
    const el = document.getElementById(hash.replace(/^#/, ''));
    if (!el) return;
    el.scrollIntoView({ behavior: 'smooth', block: 'start' });
    setFlash(el.id);
    const h = setTimeout(() => setFlash(null), 2400);
    return () => clearTimeout(h);
  }, [content.data, hash]);

  if (content.isPending) return <div className="p-6"><Skeleton className="h-40 w-full" /></div>;
  if (content.error) return <ScreenState kind="error" traceId={content.error.traceId} onRetry={() => void content.refetch()} />;
  const clauses = content.data.clauses;
  if (!clauses.length) return <ScreenState kind="empty" title={t('lib.doc.noContent.t')} description={t('lib.doc.noContent.d')} />;
  return (
    <div className="p-6 max-w-[820px]">
      <ClauseRenderer testId="doc-content" highlight={flash} rows={clauses.map((c) => ({
        key: c.stableKey, number: c.number, heading: c.heading,
        text: (lang === 'ar' ? c.textAr ?? c.textEn : c.textEn ?? c.textAr) ?? '',
        lang: lang === 'ar' ? (c.textAr ? 'ar' : 'en') : (c.textEn ? 'en' : 'ar'),
      }))} aside={reader && reader.outdatedKeys.size > 0 && lang !== reader.masterLanguage ? (row) => {
        const master = clauses.find((c) => c.stableKey === row.key);
        const masterText = reader.masterLanguage === 'ar' ? master?.textAr : master?.textEn;
        return reader.outdatedKeys.has(row.key) && masterText ? <OutdatedClause masterText={masterText} master={reader.masterLanguage} /> : null;
      } : undefined} />
      <p className="muted text-[12px] mt-8 border-t border-[var(--border)] pt-4">{t('lib.doc.endNote')}</p>
    </div>
  );
}

/** The "Updated in {master} — view" link a reader-language provider supplies (rendered only when registered). */
function OutdatedClause({ masterText, master }: { masterText: string; master: 'en' | 'ar' }) {
  const C = outdatedClauseLink();
  return C ? <C masterText={masterText} master={master} /> : null;
}

function LinkRow({ doc, label, action }: { doc: DocumentLink; label?: React.ReactNode; action?: React.ReactNode }) {
  const lbl = useLabels();
  return (
    <li className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]" data-code={doc.code}>
      <CategoryTile category={doc.category} size="sm" />
      <div className="min-w-0 flex-1">
        <DocLink doc={doc} className="strong truncate block hover:underline">{lbl.title(doc)}</DocLink>
        <div className="flex flex-wrap items-center gap-2 mt-1">
          <span className="id whitespace-nowrap">{doc.code}</span>
          <StatusChip status={doc.status} />
          {label}
        </div>
      </div>
      {action}
    </li>
  );
}

function RelatedTab({ d }: { d: DocumentDetail }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [open, setOpen] = useState(false);
  const [target, setTarget] = useState('');
  const [kind, setKind] = useState<string>('references');
  const [err, setErr] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  const refresh = () => qc.invalidateQueries({ queryKey: ['lib', 'doc'] });

  const add = async () => {
    if (!target.trim()) { setErr(t('adm.err.required')); return; }
    setBusy(true); setErr(undefined);
    try {
      await api.post(`/lib/documents/${d.document.id}/relations`, { target: target.trim().toUpperCase(), kind });
      toast.success(t('lib.doc.relationAdded'));
      setOpen(false); setTarget('');
      await refresh();
    } catch (e) {
      if (e instanceof ApiError && (e.status === 404 || e.status === 409 || e.status === 422)) setErr(e.message); else onError(e);
    } finally { setBusy(false); }
  };
  const remove = async (relId: string) => {
    try { await api.delete(`/lib/relations/${relId}`); toast.success(t('lib.doc.relationRemoved')); await refresh(); } catch (e) { onError(e); }
  };

  const empty = !d.parent && !d.children.length && !d.related.length;
  return (
    <div className="p-4 flex flex-col gap-5">
      {d.canManageRelations && <div><Button variant="secondary" size="sm" icon={<Plus />} onClick={() => setOpen(true)} data-testid="add-relation">{t('lib.doc.addRelation')}</Button></div>}
      {empty && <ScreenState kind="empty" title={t('lib.doc.noRelated')} />}
      {d.related.length > 0 && (
        <ul className="grid md:grid-cols-2 gap-2" data-testid="related-list">
          {d.related.map((r) => (
            <LinkRow key={r.relationId} doc={r.document}
              label={<Chip tone={r.direction === 'out' ? 'navy' : 'outline'} data-rel={r.label}>{t(`lib.rel.${r.label}`, { defaultValue: r.label })}</Chip>}
              action={r.canRemove && <IconButton label={t('lib.doc.removeRelation', { code: r.document.code })} tone="danger" onClick={() => void remove(r.relationId)}><Trash2 /></IconButton>} />
          ))}
        </ul>
      )}
      {d.parent && <section><h3 className="font-semibold text-[13px] mb-2 flex items-center gap-1.5"><Network className="ic" aria-hidden />{t('lib.doc.parent')}</h3><ul><LinkRow doc={d.parent} /></ul></section>}
      {d.children.length > 0 && (
        <section><h3 className="font-semibold text-[13px] mb-2 flex items-center gap-1.5"><Network className="ic" aria-hidden />{t('lib.doc.children')}</h3>
          <ul className="grid md:grid-cols-2 gap-2" data-testid="children-list">{d.children.map((c) => <LinkRow key={c.id} doc={c} />)}</ul></section>
      )}
      <Modal open={open} onOpenChange={setOpen} title={t('lib.doc.addRelation')} closeLabel={t('hdr.close')}
        footer={<><Button variant="ghost" onClick={() => setOpen(false)}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void add()} data-testid="add-relation-confirm">{t('common.save')}</Button></>}>
        <div className="flex flex-col gap-4">
          <Field label={t('lib.doc.relKind')}>{(id) => <Select id={id} value={kind} onChange={(e) => setKind(e.target.value)} options={KINDS.map((k) => ({ value: k, label: t(`lib.rel.${k}`) }))} />}</Field>
          <Field label={t('lib.doc.relTarget')} required error={err}>
            {(id, desc) => <Input id={id} aria-describedby={desc} value={target} invalid={!!err} placeholder={t('lib.doc.relTargetPh')} onChange={(e) => setTarget(e.target.value)} className="font-mono" />}
          </Field>
        </div>
      </Modal>
    </div>
  );
}

function AttachmentsTab({ code, documentId }: { code: string; documentId: string }) {
  const Badge = attachmentBadge();
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const content = useApiQuery<PublishedContent>(['lib', 'content', code], `/lib/documents/${encodeURIComponent(code)}/content`);
  const get = async (fileId: string) => {
    try {
      const f = await api.get<{ downloadUrl: string | null }>(`/lib/documents/${encodeURIComponent(code)}/attachments/${fileId}`);
      emitAttachmentOpened(code, fileId);
      if (f.downloadUrl) window.location.assign(f.downloadUrl);
    } catch (e) { onError(e); }
  };
  if (content.isPending) return <div className="p-6"><Skeleton className="h-16 w-full" /></div>;
  if (content.error) return <ScreenState kind="error" traceId={content.error.traceId} onRetry={() => void content.refetch()} />;
  const list = content.data.attachments;
  if (!list.length) return <ScreenState kind="empty" title={t('lib.doc.noAttachments')} />;
  return (
    <ul className="p-4 flex flex-col gap-2" data-testid="attachments">
      {list.map((a) => (
        <li key={a.fileId} className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]">
          <span className="tile sm t-sky" aria-hidden><Paperclip className="ic" /></span>
          <span className="strong flex-1 min-w-0 truncate">{a.name}</span>
          {Badge && <Badge documentId={documentId} fileId={a.fileId} />}
          <IconButton label={t('lib.doc.download', { name: a.name })} onClick={() => void get(a.fileId)}><Download /></IconButton>
        </li>
      ))}
    </ul>
  );
}

function DetailsCard({ d }: { d: DocumentDetail }) {
  const { t } = useTranslation();
  const lbl = useLabels();
  const doc = d.document;
  const summary = lbl.L(doc.summaryEn, doc.summaryAr);
  return (
    <Card data-testid="details-card">
      <CardHeader title={t('lib.doc.metadata')} />
      <div className="card-b flex flex-col gap-3">
        {summary && <p className="text-[13px] text-2">{summary}</p>}
        <div className="grid grid-cols-2 gap-2">
          <Stat label={t('lib.doc.master')}>{t(`lib.lang.${d.masterLanguage}`, { defaultValue: d.masterLanguage })}</Stat>
          <Stat label={t('lib.col.translation')}>{t(`lib.tr.${doc.translationStatus}`, { defaultValue: doc.translationStatus })}</Stat>
          {d.reviewFrequencyMonths && <Stat label={t('lib.col.nextReview')}>{t('lib.doc.reviewEvery', { n: d.reviewFrequencyMonths })}</Stat>}
          <Stat label={t('lib.col.attestation')}>{t(doc.attestationRequired ? 'lib.attest.required' : 'lib.attest.none')}</Stat>
        </div>
        {d.custom.filter((c) => c.displayEn || c.displayAr).map((c) => (
          <div key={c.key}><div className="text-[11.5px] muted">{lbl.L(c.labelEn, c.labelAr)}</div><div className="text-[13px]">{lbl.L(c.displayEn, c.displayAr)}</div></div>
        ))}
        {d.tags.length > 0 && <div><div className="text-[11.5px] muted mb-1">{t('lib.doc.tags')}</div><div className="flex flex-wrap gap-1">{d.tags.map((x) => <Tag key={x}>{x}</Tag>)}</div></div>}
        {d.assignment && doc.classification === 'restricted' && (
          <div data-testid="assignment">
            <div className="text-[11.5px] muted">{t('lib.doc.assignment')}</div>
            <p className="text-[12px] muted">{t('lib.doc.assignmentD')}</p>
            <div className="flex flex-wrap gap-1 mt-1">{d.assignment.users.map((u) => <Tag key={u.id}>{lbl.L(u.nameEn, u.nameAr)}</Tag>)}{d.assignment.groupIds.length > 0 && <Tag>{t('lib.doc.groupsN', { n: d.assignment.groupIds.length })}</Tag>}</div>
          </div>
        )}
      </div>
    </Card>
  );
}
