import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { FolderTree, Lock, PenLine, Plus, Power, PowerOff, ShieldCheck, Tag as TagIcon, Tags, Trash2, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, request, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Checkbox, Chip, Drawer, Field, IconButton, Input, Modal, ScreenState, Select, Switch, TableSkeleton, Tabs, Textarea, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { ConfirmModal, NameFields, useErrText, useFmt, useSection } from '../components';
import { DynIcon, ICONS, TONES } from '../icons';
import { etag, fieldErrorsOf } from '../lib';
import type { CategoryDto, ClassificationDto, DocumentTypeDto, MetadataFieldDto, MetadataOption, SaveMetadataFieldRequest, TagDto } from '../types';

const SECTIONS = ['fields', 'categories', 'tags', 'classifications'] as const;
type Section = (typeof SECTIONS)[number];
const TYPES = ['text', 'number', 'date', 'single_select', 'multi_select', 'user', 'org_unit'] as const;
const FLAGS = ['publicUrlAllowed', 'watermark', 'readLogged', 'noEmailContent', 'explicitAssignment'] as const;
type Flag = (typeof FLAGS)[number];

export function MetadataPage() {
  const { t } = useTranslation();
  const [section, go] = useSection<Section>('metadata', SECTIONS);
  return (
    <Page title={t('nav.metadata')} subtitle={t('adm.md.sub')}>
      <Tabs label={t('nav.metadata')} value={section} onChange={(id) => go(id as Section)} items={SECTIONS.map((s) => ({ id: s, label: t(`adm.md.s.${s}`) }))} />
      <div className="mt-4">
        {section === 'fields' && <FieldsSection />}
        {section === 'categories' && <CategoriesSection />}
        {section === 'tags' && <TagsSection />}
        {section === 'classifications' && <ClassificationsSection />}
      </div>
    </Page>
  );
}

function useRefresh() {
  const qc = useQueryClient();
  return () => qc.invalidateQueries({ queryKey: ['adm'] });
}

/* ---------- Fields ---------- */

function FieldsSection() {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const fmt = useFmt();
  const [showInactive, setShowInactive] = useState(false);
  const list = useApiQuery<MetadataFieldDto[]>(['adm', 'metadata-fields', showInactive], `/adm/metadata-fields${showInactive ? '?includeInactive=true' : ''}`);
  const types = useApiQuery<DocumentTypeDto[]>(['adm', 'doc-types', false], '/adm/document-types');
  const [editing, setEditing] = useState<MetadataFieldDto | 'new' | null>(null);
  const [del, setDel] = useState<MetadataFieldDto | null>(null);
  const [busy, setBusy] = useState(false);
  const typeName = (code: string) => { const x = types.data?.find((d) => d.code === code); return x ? L(x.nameEn, x.nameAr) : code; };

  const act = async (fn: () => Promise<unknown>, msg: string) => {
    setBusy(true);
    try { await fn(); toast.success(msg); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); setDel(null); }
  };

  return (
    <Card data-testid="fields-section">
      <CardHeader title={t('adm.md.s.fields')} subtitle={t('adm.md.fieldsSub')} icon={<Tags />} count={list.data?.length}
        actions={<>
          <Checkbox label={t('adm.showInactive')} checked={showInactive} onChange={(e) => setShowInactive(e.target.checked)} />
          <Button size="sm" variant="primary" icon={<Plus />} onClick={() => setEditing('new')} data-testid="field-add">{t('adm.md.addField')}</Button>
        </>} />
      {list.isPending ? <TableSkeleton rows={5} cols={5} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data!.length === 0 ? (
        <ScreenState kind="empty" title={t('adm.md.noFields')} description={t('adm.md.noFieldsD')} />
      ) : (
        <div className="tbl-wrap">
          <table className="tbl" data-testid="fields-table">
            <caption className="sr-only">{t('adm.md.s.fields')}</caption>
            <thead><tr><th>{t('adm.md.label')}</th><th>{t('adm.md.type')}</th><th className="hidden md:table-cell">{t('adm.md.appliesTo')}</th><th>{t('adm.md.required')}</th><th className="hidden lg:table-cell">{t('adm.dt.inUse')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
            <tbody>
              {list.data!.map((f) => (
                <tr key={f.id} className={cn(!f.active && 'opacity-60')}>
                  <td><div className="strong">{L(f.labelEn, f.labelAr)}</div><div className="text-[11.5px] muted" dir="ltr">{f.key}</div></td>
                  <td><Chip tone="slate" dot={false}>{t(`adm.md.t.${f.type}`)}</Chip></td>
                  <td className="hidden md:table-cell !whitespace-normal">{f.appliesToTypeCodes.length === 0 ? t('adm.md.allTypes') : fmt.list(f.appliesToTypeCodes.map(typeName))}</td>
                  <td>{f.required ? t('adm.yes') : t('adm.no')}</td>
                  <td className="hidden lg:table-cell num">{f.inUse}</td>
                  <td className="text-end whitespace-nowrap">
                    <IconButton label={t('adm.md.editT', { name: L(f.labelEn, f.labelAr) })} onClick={() => setEditing(f)}><PenLine /></IconButton>
                    {f.active
                      ? <IconButton label={t('adm.deactivate')} onClick={() => void act(() => request(`/adm/metadata-fields/${f.id}/deactivate`, { method: 'POST', ifMatch: etag(f.version) }), t('adm.deactivated'))}><PowerOff /></IconButton>
                      : <IconButton label={t('adm.activate')} onClick={() => void act(() => request(`/adm/metadata-fields/${f.id}/activate`, { method: 'POST', ifMatch: etag(f.version) }), t('adm.activated'))}><Power /></IconButton>}
                    <IconButton tone="danger" label={f.inUse > 0 ? t('adm.dt.inUseNoDelete', { count: f.inUse }) : t('common.delete')} disabled={f.inUse > 0} onClick={() => setDel(f)}><Trash2 /></IconButton>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <FieldDrawer field={editing} types={types.data ?? []} onClose={() => setEditing(null)} />
      <ConfirmModal open={!!del} danger busy={busy} title={t('adm.deleteT', { name: del ? L(del.labelEn, del.labelAr) : '' })} body={t('adm.deleteD')} confirmLabel={t('common.delete')}
        onClose={() => setDel(null)} onConfirm={() => del && void act(() => request(`/adm/metadata-fields/${del.id}`, { method: 'DELETE', ifMatch: etag(del.version) }), t('adm.deleted'))} />
    </Card>
  );
}

function toForm(f: MetadataFieldDto | null): SaveMetadataFieldRequest {
  return f
    ? { key: f.key, labelEn: f.labelEn, labelAr: f.labelAr, helpEn: f.helpEn, helpAr: f.helpAr, type: f.type, options: f.options, required: f.required, appliesToTypeCodes: f.appliesToTypeCodes }
    : { key: null, labelEn: '', labelAr: '', helpEn: null, helpAr: null, type: 'text', options: [], required: false, appliesToTypeCodes: [] };
}

function FieldDrawer({ field, types, onClose }: { field: MetadataFieldDto | 'new' | null; types: DocumentTypeDto[]; onClose: () => void }) {
  const { t } = useTranslation();
  return (
    <Drawer open={!!field} onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={field === 'new' ? t('adm.md.addField') : t('adm.md.editField')}>
      {field && <FieldForm key={field === 'new' ? 'new' : field.id} field={field === 'new' ? null : field} types={types} onClose={onClose} />}
    </Drawer>
  );
}

function FieldForm({ field, types, onClose }: { field: MetadataFieldDto | null; types: DocumentTypeDto[]; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const err = useErrText();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const [form, setForm] = useState<SaveMetadataFieldRequest>(() => toForm(field));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const isSelect = form.type === 'single_select' || form.type === 'multi_select';
  const options = form.options ?? [];
  const setOpt = (i: number, patch: Partial<MetadataOption>) => setForm({ ...form, options: options.map((o, j) => (j === i ? { ...o, ...patch } : o)) });

  const save = async () => {
    const e: Record<string, string> = {};
    if (!form.labelEn.trim()) e.labelEn = 'required';
    if (!form.labelAr.trim()) e.labelAr = 'required';
    if (form.key && !/^[a-z][a-z0-9_]{1,62}$/.test(form.key)) e.key = 'snake_case';
    if (isSelect && options.filter((o) => o.value.trim()).length < 2) e.options = 'options_min';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    const body: SaveMetadataFieldRequest = {
      ...form, key: form.key?.trim() || null, labelEn: form.labelEn.trim(), labelAr: form.labelAr.trim(), helpEn: form.helpEn?.trim() || null, helpAr: form.helpAr?.trim() || null,
      options: isSelect ? options.filter((o) => o.value.trim()).map((o) => ({ value: o.value.trim(), en: o.en.trim() || o.value.trim(), ar: o.ar.trim() || o.en.trim() || o.value.trim() })) : null,
    };
    try {
      if (field) await api.put(`/adm/metadata-fields/${field.id}`, body, etag(field.version)); else await api.post('/adm/metadata-fields', body);
      toast.success(t('adm.saved'));
      await refresh();
      onClose();
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };

  return (
    <div className="flex flex-col gap-4" data-testid="field-form">
      <NameFields en={form.labelEn} ar={form.labelAr} onEn={(v) => setForm({ ...form, labelEn: v })} onAr={(v) => setForm({ ...form, labelAr: v })}
        labelEn={t('adm.md.labelEn')} labelAr={t('adm.md.labelAr')} errors={{ en: err(errors.labelEn), ar: err(errors.labelAr) }} testId="field-label" />
      <Field label={t('adm.md.key')} optionalLabel={field ? undefined : t('common.optional')} help={field ? t('adm.codeFixed') : t('adm.md.keyHelp')} error={err(errors.key)}>{(id, d) => (
        <Input id={id} aria-describedby={d} dir="ltr" className="font-mono" disabled={!!field} value={form.key ?? ''} invalid={!!errors.key} onChange={(e) => setForm({ ...form, key: e.target.value.toLowerCase() })} />
      )}</Field>
      <Field label={t('adm.md.type')} help={field && field.inUse > 0 ? t('adm.md.typeLocked') : undefined} error={err(errors.type)}>{(id, d) => (
        <Select id={id} aria-describedby={d} value={form.type} disabled={!!field && field.inUse > 0} onChange={(e) => setForm({ ...form, type: e.target.value })} data-testid="field-type"
          options={TYPES.map((x) => ({ value: x, label: t(`adm.md.t.${x}`) }))} />
      )}</Field>
      {isSelect && (
        <fieldset data-testid="field-options">
          <legend className="label mb-2">{t('adm.md.options')}</legend>
          <ul className="flex flex-col gap-2">
            {options.map((o, i) => (
              <li key={i} className="grid grid-cols-[1fr_1fr_1fr_auto] gap-2 items-center">
                <Input inputSize="sm" dir="ltr" aria-label={t('adm.md.optValue', { n: i + 1 })} placeholder={t('adm.md.optValueP')} value={o.value} onChange={(e) => setOpt(i, { value: e.target.value })} />
                <Input inputSize="sm" dir="ltr" aria-label={t('adm.md.optEn', { n: i + 1 })} placeholder={t('adm.md.optEnP')} value={o.en} onChange={(e) => setOpt(i, { en: e.target.value })} />
                <Input inputSize="sm" dir="rtl" lang="ar" aria-label={t('adm.md.optAr', { n: i + 1 })} placeholder={t('adm.md.optArP')} value={o.ar} onChange={(e) => setOpt(i, { ar: e.target.value })} />
                <IconButton tone="danger" label={t('adm.md.optRemove', { n: i + 1 })} onClick={() => setForm({ ...form, options: options.filter((_, j) => j !== i) })}><X /></IconButton>
              </li>
            ))}
          </ul>
          <Button size="sm" variant="secondary" className="mt-2" icon={<Plus />} onClick={() => setForm({ ...form, options: [...options, { value: '', en: '', ar: '' }] })} data-testid="option-add">{t('adm.md.optAdd')}</Button>
          {errors.options && <p className="err mt-1" role="alert">{err(errors.options)}</p>}
        </fieldset>
      )}
      <Field label={t('adm.md.helpEn')} optionalLabel={t('common.optional')}>{(id) => <Textarea id={id} dir="ltr" rows={2} value={form.helpEn ?? ''} onChange={(e) => setForm({ ...form, helpEn: e.target.value })} />}</Field>
      <Field label={t('adm.md.helpAr')} optionalLabel={t('common.optional')}>{(id) => <Textarea id={id} dir="rtl" lang="ar" rows={2} value={form.helpAr ?? ''} onChange={(e) => setForm({ ...form, helpAr: e.target.value })} />}</Field>
      <Switch label={t('adm.md.requiredSw')} checked={form.required} onChange={(e) => setForm({ ...form, required: e.target.checked })} />
      <fieldset>
        <legend className="label mb-2">{t('adm.md.appliesTo')}</legend>
        <div className="flex flex-wrap gap-2">
          {types.map((d) => {
            const on = form.appliesToTypeCodes?.includes(d.code) ?? false;
            return <Checkbox key={d.code} className="tag !h-8 !px-3" label={L(d.nameEn, d.nameAr)} checked={on}
              onChange={(e) => setForm({ ...form, appliesToTypeCodes: e.target.checked ? [...(form.appliesToTypeCodes ?? []), d.code] : (form.appliesToTypeCodes ?? []).filter((x) => x !== d.code) })} />;
          })}
        </div>
        <p className="help mt-1">{t('adm.md.appliesHelp')}</p>
      </fieldset>
      <div className="flex gap-2 justify-end border-t border-[var(--border)] pt-4">
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} onClick={() => void save()} data-testid="field-save">{t('common.save')}</Button>
      </div>
    </div>
  );
}

/* ---------- Categories ---------- */

function CategoriesSection() {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const list = useApiQuery<CategoryDto[]>(['adm', 'categories'], '/adm/categories');
  const [editing, setEditing] = useState<CategoryDto | 'new' | null>(null);
  const [del, setDel] = useState<CategoryDto | null>(null);
  const [busy, setBusy] = useState(false);
  const remove = async () => {
    if (!del) return;
    setBusy(true);
    try { await request(`/adm/categories/${del.id}`, { method: 'DELETE', ifMatch: etag(del.version) }); toast.success(t('adm.deleted')); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); setDel(null); }
  };
  return (
    <Card data-testid="categories-section">
      <CardHeader title={t('adm.md.s.categories')} subtitle={t('adm.md.catSub')} icon={<FolderTree />} count={list.data?.length}
        actions={<Button size="sm" variant="primary" icon={<Plus />} onClick={() => setEditing('new')} data-testid="category-add">{t('adm.md.addCategory')}</Button>} />
      {list.isPending ? <TableSkeleton rows={4} cols={4} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : (
        <ul className="card-b grid sm:grid-cols-2 xl:grid-cols-4 gap-3">
          {list.data!.map((c) => (
            <li key={c.id} className="p-4 rounded-xl border border-[var(--border)] flex items-start gap-3">
              <span className={cn('tile', c.tone)}><DynIcon name={c.icon} /></span>
              <div className="flex-1 min-w-0">
                <div className="font-semibold text-[13.5px] truncate">{L(c.nameEn, c.nameAr)}</div>
                <div className="text-[12px] muted">{t('adm.md.docCount', { count: c.documents })}</div>
              </div>
              <div className="flex flex-col gap-1">
                <IconButton label={t('adm.md.editT', { name: L(c.nameEn, c.nameAr) })} onClick={() => setEditing(c)}><PenLine /></IconButton>
                <IconButton tone="danger" label={c.documents > 0 ? t('adm.dt.inUseNoDelete', { count: c.documents }) : t('common.delete')} disabled={c.documents > 0} onClick={() => setDel(c)}><Trash2 /></IconButton>
              </div>
            </li>
          ))}
        </ul>
      )}
      {editing && <CategoryModal cat={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      <ConfirmModal open={!!del} danger busy={busy} title={t('adm.deleteT', { name: del ? L(del.nameEn, del.nameAr) : '' })} body={t('adm.deleteD')} confirmLabel={t('common.delete')} onClose={() => setDel(null)} onConfirm={() => void remove()} />
    </Card>
  );
}

function CategoryModal({ cat, onClose }: { cat: CategoryDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const err = useErrText();
  const onError = useApiErrorToast();
  const refresh = useRefresh();
  const [form, setForm] = useState({ nameEn: cat?.nameEn ?? '', nameAr: cat?.nameAr ?? '', icon: cat?.icon ?? 'file-text', tone: cat?.tone ?? 't-navy' });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const save = async () => {
    const e: Record<string, string> = {};
    if (!form.nameEn.trim()) e.nameEn = 'required';
    if (!form.nameAr.trim()) e.nameAr = 'required';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    const body = { key: cat?.key ?? null, nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim(), icon: form.icon, tone: form.tone, sort: cat?.sort ?? null };
    try {
      if (cat) await api.put(`/adm/categories/${cat.id}`, body, etag(cat.version)); else await api.post('/adm/categories', body);
      toast.success(t('adm.saved'));
      await refresh();
      onClose();
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={cat ? t('adm.md.editCategory') : t('adm.md.addCategory')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="category-save">{t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <NameFields en={form.nameEn} ar={form.nameAr} onEn={(v) => setForm({ ...form, nameEn: v })} onAr={(v) => setForm({ ...form, nameAr: v })} errors={{ en: err(errors.nameEn), ar: err(errors.nameAr) }} testId="category-name" />
      </div>
      <div className="mt-4">
        <div className="label mb-2" id="cat-icon">{t('adm.icon')}</div>
        <div role="radiogroup" aria-labelledby="cat-icon" className="flex flex-wrap gap-1">
          {Object.keys(ICONS).map((k) => (
            <button key={k} type="button" role="radio" aria-checked={form.icon === k} aria-label={t(`adm.icn.${k}`)} onClick={() => setForm({ ...form, icon: k })}
              className={cn('icon-btn', form.icon === k && '!bg-[var(--feature)] !border-[var(--green-dark)]')}><DynIcon name={k} /></button>
          ))}
        </div>
      </div>
      <div className="mt-4">
        <div className="label mb-2" id="cat-tone">{t('adm.md.tone')}</div>
        <div role="radiogroup" aria-labelledby="cat-tone" className="flex flex-wrap gap-2">
          {TONES.map((k) => (
            <button key={k} type="button" role="radio" aria-checked={form.tone === k} aria-label={t(`adm.tone.${k}`)} onClick={() => setForm({ ...form, tone: k })}
              className={cn('tile sm rounded-lg outline-offset-2', k, form.tone === k && 'outline outline-2 outline-[var(--green-dark)]')}><DynIcon name={form.icon} /></button>
          ))}
        </div>
      </div>
    </Modal>
  );
}

/* ---------- Tags ---------- */

function TagsSection() {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const list = useApiQuery<TagDto[]>(['adm', 'tags'], '/adm/tags');
  const [value, setValue] = useState('');
  const [busy, setBusy] = useState(false);
  const add = async () => {
    if (!value.trim()) return;
    setBusy(true);
    try { await api.post('/adm/tags', { value }); setValue(''); await qc.invalidateQueries({ queryKey: ['adm', 'tags'] }); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const remove = async (tag: TagDto) => {
    try { await api.delete(`/adm/tags/${tag.id}`); toast.success(t('adm.md.tagRemoved', { tag: tag.value })); await qc.invalidateQueries({ queryKey: ['adm', 'tags'] }); } catch (e) { onError(e); }
  };
  return (
    <Card data-testid="tags-section">
      <CardHeader title={t('adm.md.s.tags')} subtitle={t('adm.md.tagsSub')} icon={<TagIcon />} count={list.data?.length} />
      <div className="card-b flex flex-col gap-4">
        <form className="flex gap-2 max-w-md" onSubmit={(e) => { e.preventDefault(); void add(); }}>
          <Input aria-label={t('adm.md.newTag')} placeholder={t('adm.md.newTagP')} dir="ltr" value={value} onChange={(e) => setValue(e.target.value)} data-testid="tag-input" />
          <Button type="submit" icon={<Plus />} loading={busy} disabled={!value.trim()}>{t('adm.add')}</Button>
        </form>
        <p className="help -mt-2">{t('adm.md.tagHelp')}</p>
        {list.isPending ? <TableSkeleton rows={2} cols={6} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data!.length === 0 ? (
          <p className="text-[13px] muted">{t('adm.md.noTags')}</p>
        ) : (
          <ul className="flex flex-wrap gap-2" data-testid="tag-cloud">
            {list.data!.map((tag) => (
              <li key={tag.id} className="tag !h-8 !ps-3 !pe-1 inline-flex items-center gap-1">
                <span dir="ltr">#{tag.value}</span>
                <button type="button" className="icon-btn !w-6 !h-6" aria-label={t('adm.md.removeTag', { tag: tag.value })} onClick={() => void remove(tag)}><X className="w-3.5 h-3.5" aria-hidden /></button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </Card>
  );
}

/* ---------- Classifications ---------- */

function ClassificationsSection() {
  const { t } = useTranslation();
  const list = useApiQuery<ClassificationDto[]>(['adm', 'classifications'], '/adm/classifications');
  if (list.isPending) return <Card><TableSkeleton rows={4} cols={2} /></Card>;
  if (list.error) return <Card><ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /></Card>;
  return (
    <div data-testid="classifications-section">
      <p className="text-[13px] text-2 mb-3">{t('adm.md.clsSub')}</p>
      <div className="grid md:grid-cols-2 gap-4">{list.data!.map((c) => <ClassificationCard key={c.key} cls={c} />)}</div>
    </div>
  );
}

function ClassificationCard({ cls }: { cls: ClassificationDto }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const [flags, setFlags] = useState<Record<Flag, boolean>>(() => Object.fromEntries(FLAGS.map((f) => [f, cls[f]])) as Record<Flag, boolean>);
  const [busy, setBusy] = useState(false);
  const dirty = FLAGS.some((f) => flags[f] !== cls[f]);
  const save = async () => {
    setBusy(true);
    try {
      await api.put(`/adm/classifications/${cls.key}`, { labelEn: cls.labelEn, labelAr: cls.labelAr, descriptionEn: cls.descriptionEn, descriptionAr: cls.descriptionAr, ...flags }, etag(cls.version));
      toast.success(t('adm.saved'));
      await qc.invalidateQueries({ queryKey: ['adm', 'classifications'] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card data-testid={`cls-${cls.key}`}>
      <CardHeader title={L(cls.labelEn, cls.labelAr)} subtitle={L(cls.descriptionEn, cls.descriptionAr)} icon={<ShieldCheck />} count={t('adm.md.docCount', { count: cls.documents })} />
      <div className="card-b flex flex-col gap-3">
        {FLAGS.map((f) => {
          const locked = cls.lockedFlags.includes(f);
          return (
            <div key={f} className="flex items-center gap-2">
              <Switch label={t(`adm.md.flag.${f}`)} checked={flags[f]} disabled={locked} onChange={(e) => setFlags({ ...flags, [f]: e.target.checked })} />
              {locked && <span className="inline-flex items-center gap-1 text-[11.5px] muted"><Lock className="w-3.5 h-3.5" aria-hidden />{t('adm.md.locked')}</span>}
            </div>
          );
        })}
        <div className="flex justify-end"><Button size="sm" variant="primary" disabled={!dirty} loading={busy} onClick={() => void save()}>{t('common.save')}</Button></div>
      </div>
    </Card>
  );
}
