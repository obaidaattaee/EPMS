import { useMemo, useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Copy, Info, PenLine, Plus, Search, Workflow } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, Chip, Field, IconButton, Input, Modal, ScreenState, TableSkeleton, Tag, toast } from '@epms/ui';
import { useBilingual, useApiErrorToast } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { Glyphs } from '../components';
import { WF_KEY, selectorTags } from '../lib';
import type { TemplateDraft, TemplateRow } from '../types';

/** Workflows list (M08 §7.1): applies-to tags, step glyphs, version, in flight; new and clone open the designer. */
export function WorkflowsPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const list = useApiQuery<TemplateRow[]>([...WF_KEY, 'templates'], '/wf/templates');
  const [q, setQ] = useState('');
  const [creating, setCreating] = useState(false);
  const rows = useMemo(() => {
    const n = q.trim().toLowerCase();
    return (list.data ?? []).filter((r) => !n || r.nameEn.toLowerCase().includes(n) || r.nameAr.includes(n) || r.key.includes(n));
  }, [list.data, q]);
  const open = (id: string) => void navigate({ to: '/workflows/$id', params: { id } });
  const clone = async (r: TemplateRow) => {
    try {
      const d = await api.post<TemplateDraft>(`/wf/templates/${r.id}/clone`);
      toast.success(t('wf.list.cloned'));
      await qc.invalidateQueries({ queryKey: [...WF_KEY, 'templates'] });
      open(d.id);
    } catch (e) { onError(e); }
  };
  const tagText = (x: { key: string; value?: string }) => (x.value !== undefined ? t(x.key, { value: x.value }) : t(x.key));

  return (
    <div className="page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.workflows')}</h2><p className="page-sub">{t('wf.list.sub')}</p></div></div>
      <Card>
        <div className="card-h">
          <span className="tile t-violet" aria-hidden><Workflow className="ic" /></span>
          <div className="flex-1"><div className="card-title">{t('nav.workflows')} {list.data && <span className="muted font-normal">({list.data.length})</span>}</div><div className="card-sub">{t('wf.list.cardSub')}</div></div>
        </div>
        <div className="toolbar px-4 py-3 border-y border-[var(--border)] flex flex-wrap gap-3 items-center">
          <div className="relative max-w-sm w-full flex-1">
            <Search className="ic absolute top-1/2 -translate-y-1/2 start-3 muted pointer-events-none" aria-hidden />
            <Input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('wf.list.search')} aria-label={t('wf.list.search')} className="ps-9" />
          </div>
          <Button variant="primary" icon={<Plus />} onClick={() => setCreating(true)} data-testid="wf-new">{t('wf.list.new')}</Button>
        </div>
        {list.isPending ? <TableSkeleton rows={5} cols={6} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : rows.length === 0 ? (
          q ? <ScreenState kind="empty" title={t('wf.list.noMatch')} />
            : <ScreenState kind="empty" title={t('wf.list.empty')} action={<Button variant="primary" icon={<Plus />} onClick={() => setCreating(true)}>{t('wf.list.new')}</Button>} />
        ) : (
          <div className="tbl-wrap">
            <table className="tbl" data-testid="wf-templates">
              <thead><tr>
                <th>{t('wf.list.name')}</th><th className="hidden md:table-cell">{t('wf.list.appliesTo')}</th><th>{t('wf.list.steps')}</th>
                <th className="hidden md:table-cell">{t('wf.list.version')}</th><th className="hidden lg:table-cell">{t('wf.list.inFlight')}</th>
                <th className="hidden lg:table-cell">{t('wf.list.updated')}</th><th><span className="sr-only">{t('common.actions')}</span></th>
              </tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.id} className="cursor-pointer" onClick={() => open(r.id)} data-testid="wf-template" data-key={r.key}>
                    <td><div className="strong">{L(r.nameEn, r.nameAr)}</div>
                      <div className="flex gap-1.5 mt-0.5">{r.subjectKind !== 'document_version' && <Chip tone="sky" dot={false}>{t(`wf.subject.${r.subjectKind}`)}</Chip>}
                        {r.status === 'draft' && <Chip tone="grey">{t('wf.status.draft')}</Chip>}{r.draftDirty && r.status !== 'draft' && <Chip tone="amber">{t('wf.list.unpublished')}</Chip>}</div></td>
                    <td className="hidden md:table-cell"><div className="flex flex-wrap gap-1">{selectorTags(r.selector).map((x, i) => <Tag key={i}>{tagText(x)}</Tag>)}{selectorTags(r.selector).length === 0 && <span className="muted">{t('wf.list.any')}</span>}</div></td>
                    <td><Glyphs glyphs={r.glyphs} /></td>
                    <td className="hidden md:table-cell">{r.version > 0 ? <Tag>{t('wf.list.v', { v: r.version })}</Tag> : <span className="muted">—</span>}</td>
                    <td className="hidden lg:table-cell num">{r.inFlight}</td>
                    <td className="hidden lg:table-cell muted">{fmt.dateTime(r.updatedAt)}</td>
                    <td className="text-end whitespace-nowrap" onClick={(e) => e.stopPropagation()}>
                      <IconButton label={t('wf.list.edit')} onClick={() => open(r.id)}><PenLine className="ic" /></IconButton>
                      <IconButton label={t('wf.list.clone')} onClick={() => void clone(r)} data-testid="wf-clone"><Copy className="ic" /></IconButton>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
      <Callout icon={<Info />} className="mt-4">{t('wf.list.callout')}</Callout>
      {creating && <CreateModal onClose={() => setCreating(false)} onCreated={(id) => { setCreating(false); open(id); }} />}
    </div>
  );
}

function CreateModal({ onClose, onCreated }: { onClose: () => void; onCreated: (id: string) => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [en, setEn] = useState('');
  const [ar, setAr] = useState('');
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true);
    try {
      const d = await api.post<TemplateDraft>('/wf/templates', { nameEn: en.trim(), nameAr: ar.trim() });
      await qc.invalidateQueries({ queryKey: [...WF_KEY, 'templates'] });
      onCreated(d.id);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} title={t('wf.list.new')} description={t('wf.list.newD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" disabled={!en.trim() || !ar.trim()} loading={busy} onClick={() => void save()} data-testid="wf-create">{t('wf.list.create')}</Button></>}>
      <div className="flex flex-col gap-4">
        <Field label={t('wf.nameEn')} required>{(id) => <Input id={id} value={en} onChange={(e) => setEn(e.target.value)} dir="ltr" />}</Field>
        <Field label={t('wf.nameAr')} required>{(id) => <Input id={id} value={ar} onChange={(e) => setAr(e.target.value)} dir="rtl" lang="ar" />}</Field>
      </div>
    </Modal>
  );
}
