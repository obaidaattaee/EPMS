import { useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { FileText, GitBranch, GitCompare, RotateCcw } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Modal, PillTabs, ScreenState, Select, Skeleton, Switch, toast } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { useLabels } from '../../lib/lib';
import type { DocumentDetail } from '../../lib/types';
import { ClassChip, DiffSummaryChips, HashLock, VersionCompare, VersionIcon, VersionStatusChip, WhatChanged } from '../components';
import { defaultPair, isFrozen, LONG_DOCUMENT_CLAUSES, shortLabel, useCompare, useVersions, versionDate } from '../lib';
import type { VersionInfo, VersionItem } from '../types';

/** Version history and compare (M05 §7.1, mockup versions.html). Invisible documents and versions answer 404 like the document page. */
export function VersionsPage() {
  const { t, i18n } = useTranslation();
  const { code } = useParams({ from: '/documents/$code/versions' });
  const detail = useApiQuery<DocumentDetail>(['lib', 'doc', code], `/lib/documents/${encodeURIComponent(code)}`, { retry: (n, e) => e.status !== 404 && n < 2 });
  const list = useVersions(detail.data?.document.id);
  const lbl = useLabels();
  const [a, setA] = useState<string>();
  const [b, setB] = useState<string>();
  const [view, setView] = useState<'redline' | 'side'>('redline');
  const [lang, setLang] = useState<'en' | 'ar'>(i18n.language === 'ar' ? 'ar' : 'en');
  const [changesOnly, setChangesOnly] = useState<boolean | null>(null);
  const [restoring, setRestoring] = useState<VersionInfo | null>(null);

  useEffect(() => {
    if (list.data && a === undefined && b === undefined) { const [x, y] = defaultPair(list.data.items); setA(x); setB(y); }
  }, [list.data, a, b]);
  const cmp = useCompare(a, b, lang);

  if (detail.isPending || (detail.data && list.isPending)) return <Page><PageSkeleton /></Page>;
  if (detail.error || list.error) {
    const e = detail.error ?? list.error!;
    return (
      <Page><Card className="mt-6 max-w-xl mx-auto">
        {e.status === 404
          ? <ScreenState kind="notFound" title={t('lib.doc.notFound.t')} description={t('lib.doc.notFound.d')} action={<Link to="/$page" params={{ page: 'library' }} className="btn btn-primary">{t('lib.doc.backToLibrary')}</Link>} />
          : <ScreenState kind="error" traceId={e.traceId} onRetry={() => { void detail.refetch(); void list.refetch(); }} />}
      </Card></Page>
    );
  }
  const doc = detail.data!.document;
  const items = list.data!.items;
  const byId = new Map(items.map((i) => [i.version.id, i.version]));
  const va = a ? byId.get(a) : undefined;
  const vb = b ? byId.get(b) : undefined;
  const longDoc = (cmp.data?.clauses.length ?? 0) > LONG_DOCUMENT_CLAUSES;
  const only = changesOnly ?? longDoc;

  // A and B are never the same version: picking the other side's version swaps them.
  const pick = (side: 'a' | 'b', id: string) => {
    if (side === 'a') { if (id === b) setB(a); setA(id); } else { if (id === a) setA(b); setB(id); }
  };
  const options = items.map((i) => ({ value: i.version.id, label: i.version.displayLabel }));

  return (
    <Page title={lbl.title(doc)} subtitle={t('ver.sub', { code: doc.code })}
      actions={<Link to="/documents/$code" params={{ code: doc.code }} className="btn btn-secondary"><FileText className="ic" aria-hidden />{t('ver.openDoc')}</Link>}>

      <div className="grid grid-cols-1 lg:grid-cols-[380px_1fr] gap-4">
        <Card className="h-fit">
          <CardHeader icon={<GitBranch />} title={t('ver.timeline')} subtitle={t('ver.timelineD')} />
          <div className="card-b">
            <div className="md:hidden grid grid-cols-2 gap-2 mb-3" role="group" aria-label={t('ver.mobilePick')}>
              <Select aria-label={t('ver.sideA')} value={a ?? ''} options={options} onChange={(e) => pick('a', e.target.value)} />
              <Select aria-label={t('ver.sideB')} value={b ?? ''} options={options} onChange={(e) => pick('b', e.target.value)} />
            </div>
            {items.length === 0
              ? <ScreenState kind="empty" title={t('ver.empty')} />
              : (
                <ol className="timeline" data-testid="versions-timeline">
                  {items.map((item) => <TimelineItem key={item.version.id} item={item} a={a} b={b} onPick={pick} canRestore={list.data!.canRestore} onRestore={setRestoring} byId={byId} />)}
                </ol>
              )}
          </div>
        </Card>

        <Card className="min-w-0">
          <div className="card-h flex-wrap gap-3">
            <span className="tile sm t-navy" aria-hidden><GitCompare className="ic" /></span>
            <div className="flex-1 min-w-[180px]">
              <h2 className="card-title">{t('ver.compare')} {va && vb && <span className="tag ltr" data-testid="compare-ab">{t('ver.compareAB', { a: shortLabel(va), b: shortLabel(vb) })}</span>}</h2>
              <div className="card-sub">{t('ver.compareD')}</div>
            </div>
            <PillTabs label={t('ver.view')} value={view} onChange={(v) => setView(v as 'redline' | 'side')} items={[{ id: 'redline', label: t('ver.redline') }, { id: 'side', label: t('ver.side') }]} />
            <PillTabs label={t('ver.lang')} value={lang} onChange={(v) => setLang(v as 'en' | 'ar')} items={[{ id: 'en', label: 'EN' }, { id: 'ar', label: 'ع' }]} />
            <Switch label={t('ver.changesOnly')} checked={only} onChange={(e) => setChangesOnly(e.target.checked)} data-testid="changes-only" />
          </div>
          {vb && <div className="px-4 pt-4"><WhatChanged v={vb} lang={lang} /></div>}
          {cmp.data && <div className="px-4 pt-3"><DiffSummaryChips summary={cmp.data.summary} /></div>}
          <div className="card-b lg:!p-7">
            <VersionCompare a={a} b={b} lang={lang} view={view} changesOnly={only} labels={{ a: va?.displayLabel ?? 'A', b: vb?.displayLabel ?? 'B' }} />
          </div>
        </Card>
      </div>
      {restoring && <RestoreModal v={restoring} code={doc.code} onClose={() => setRestoring(null)} />}
    </Page>
  );
}

function TimelineItem({ item, a, b, onPick, canRestore, onRestore, byId }: {
  item: VersionItem; a?: string; b?: string; onPick: (side: 'a' | 'b', id: string) => void; canRestore: boolean; onRestore: (v: VersionInfo) => void;
  byId: Map<string, VersionInfo>;
}) {
  const { t, i18n } = useTranslation();
  const fmt = useFmt();
  const lbl = useLabels();
  const v = item.version;
  const ar = i18n.language === 'ar';
  const summary = ar ? v.changeSummaryAr ?? v.changeSummaryEn : v.changeSummaryEn ?? v.changeSummaryAr;
  const restoredFrom = v.restoredFromVersionId ? byId.get(v.restoredFromVersionId) : undefined;
  const pill = (side: 'a' | 'b') => {
    const on = (side === 'a' ? a : b) === v.id;
    const label = side === 'a' ? 'A' : 'B';
    return (
      <button type="button" aria-pressed={on} aria-label={t(side === 'a' ? 'ver.pickA' : 'ver.pickB', { v: shortLabel(v) })} data-testid={`pick-${side}`}
        className={`btn btn-ghost btn-sm !h-7 !px-2.5 ${on ? '!bg-[var(--text)] !text-[var(--surface)] !border-[var(--text)]' : ''}`} onClick={() => onPick(side, v.id)}>{label}</button>
    );
  };
  return (
    <li className="tl-item" data-version={v.displayLabel} data-status={v.status}>
      <VersionIcon v={v} />
      <div className="flex-1 min-w-0 pb-1">
        <div className="flex items-center gap-2 flex-wrap">
          <b className="ltr">{v.displayLabel}</b><VersionStatusChip status={v.status} /><ClassChip value={v.changeClass} />
          {isFrozen(v) && v.contentHash && <span className="ms-auto"><HashLock hash={v.contentHash} /></span>}
        </div>
        <div className="text-[12px] muted mt-0.5">{fmt.day(versionDate(v))}{item.author ? ` · ${lbl.L(item.author.nameEn, item.author.nameAr)}` : ''}</div>
        {summary && <div className="text-[12.5px] text-2 mt-1" dir="auto">{summary}</div>}
        {restoredFrom && <div className="text-[12px] muted mt-0.5">{t('ver.restoredFrom', { v: shortLabel(restoredFrom) })}</div>}
        <div className="flex gap-1 mt-1.5 items-center">
          {pill('a')}{pill('b')}
          {canRestore && ['superseded', 'retired', 'archived'].includes(v.status) &&
            <Button variant="ghost" size="sm" className="!h-7" onClick={() => onRestore(v)} data-testid="restore"><RotateCcw className="ic" aria-hidden />{t('ver.restore')}</Button>}
        </div>
      </div>
    </li>
  );
}

function RestoreModal({ v, code, onClose }: { v: VersionInfo; code: string; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [busy, setBusy] = useState(false);
  const run = async () => {
    setBusy(true);
    try {
      await api.post(`/ver/versions/${v.id}/restore`, {});
      toast.success(t('ver.restored'));
      await qc.invalidateQueries({ queryKey: ['ver'] });
      await qc.invalidateQueries({ queryKey: ['lib', 'doc', code] });
      void navigate({ to: '/documents/$code/edit', params: { code } });
    } catch (e) {
      onError(e);
      setBusy(false);
    }
  };
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t('ver.restoreT', { v: shortLabel(v) })} description={t('ver.restoreD', { v: shortLabel(v) })} closeLabel={t('hdr.close')}
      footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button><Button onClick={() => void run()} disabled={busy} data-testid="restore-confirm"><RotateCcw className="ic" aria-hidden />{t('ver.restore')}</Button></>}>
      <span />
    </Modal>
  );
}

function PageSkeleton() {
  return (
    <div className="grid grid-cols-1 lg:grid-cols-[380px_1fr] gap-4 mt-14" data-testid="versions-loading">
      <Card className="p-5 flex flex-col gap-4">{[0, 1, 2, 3].map((i) => <Skeleton key={i} className="h-12 w-full" />)}</Card>
      <Card className="p-5 flex flex-col gap-3"><Skeleton className="h-6 w-1/3" />{[0, 1, 2, 3, 4].map((i) => <Skeleton key={i} className="h-5 w-full" />)}</Card>
    </div>
  );
}
