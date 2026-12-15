import { useEffect, useMemo, useState, useRef } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { FileCog, Hash, PenLine, Plus, Power, PowerOff, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, request, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Checkbox, Chip, Field, IconButton, Input, Modal, ScreenState, Select, Switch, TableSkeleton, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { ConfirmModal, NameFields, useErrText } from '../components';
import { docTypeSections } from '../slots';
import { DynIcon, ICONS } from '../icons';
import { etag, fieldErrorsOf } from '../lib';
import type { DocumentTypeDto, MetadataFieldDto, PreviewIdDto, SaveDocumentTypeRequest, TemplateOptionsDto } from '../types';

const PUBLISH_RULES = ['all_translations_current', 'master_only_with_banner'] as const;
const REVIEW_MONTHS = [6, 12, 18, 24, 36, 48, 60] as const;

/** Mirrors the server's ID-pattern rules (Domain.IdPattern) so mistakes show while typing. */
export function patternError(p: string): string | null {
  if (!p.trim()) return 'required';
  if (p.length > 40) return 'pattern_too_long';
  const tokens = [...p.matchAll(/\{([^{}]*)\}/g)].map((m) => m[1] ?? '');
  if (tokens.some((x) => !/^(TYPE|DEPT|YYYY|#{3,6})$/.test(x))) return 'pattern_unknown_token';
  const numbers = tokens.filter((x) => x.startsWith('#')).length;
  if (numbers === 0) return 'pattern_needs_number';
  if (numbers > 1) return 'pattern_one_number';
  if (!/^[A-Z0-9\-_/.]*$/.test(p.replace(/\{[^{}]*\}/g, ''))) return 'pattern_invalid_chars';
  return null;
}

/** An example ID for a pattern: what the next document of this type in IT would be called. */
export function formatPattern(p: string, type: string, dept: string, year: number, n: number) {
  return p.replace(/\{([^{}]*)\}/g, (_, tok: string) =>
    tok === 'TYPE' ? type : tok === 'DEPT' ? dept : tok === 'YYYY' ? String(year) : tok.startsWith('#') ? String(n).padStart(tok.length, '0') : tok);
}

export function DocTypesPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [showInactive, setShowInactive] = useState(false);
  const list = useApiQuery<DocumentTypeDto[]>(['adm', 'doc-types', showInactive], `/adm/document-types${showInactive ? '?includeInactive=true' : ''}`);
  const templates = useApiQuery<TemplateOptionsDto>(['adm', 'template-options'], '/adm/template-options', { staleTime: 600_000 });
  const wfName = useMemo(() => new Map((templates.data?.workflow ?? []).map((w) => [w.id, L(w.nameEn, w.nameAr)])), [templates.data, L]);
  const [editing, setEditing] = useState<DocumentTypeDto | 'new' | null>(null);
  const [del, setDel] = useState<DocumentTypeDto | null>(null);
  const [busy, setBusy] = useState(false);
  const refresh = () => qc.invalidateQueries({ queryKey: ['adm'] });

  const act = async (fn: () => Promise<unknown>, msg: string) => {
    setBusy(true);
    try { await fn(); toast.success(msg); await refresh(); } catch (e) { onError(e); } finally { setBusy(false); setDel(null); }
  };

  return (
    <Page title={t('nav.doc-types')} subtitle={t('adm.dt.sub')} actions={<Button variant="primary" icon={<Plus />} onClick={() => setEditing('new')} data-testid="dt-add">{t('adm.dt.add')}</Button>}>
      <Card>
        <CardHeader title={t('nav.doc-types')} subtitle={t('adm.dt.cardD')} icon={<FileCog />} count={list.data?.length}
          actions={<Checkbox label={t('adm.showInactive')} checked={showInactive} onChange={(e) => setShowInactive(e.target.checked)} />} />
        {list.isPending ? <TableSkeleton rows={5} cols={7} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data!.length === 0 ? (
          <ScreenState kind="empty" title={t('adm.dt.empty')} />
        ) : (
          <div className="tbl-wrap">
            <table className="tbl" data-testid="dt-table">
              <caption className="sr-only">{t('nav.doc-types')}</caption>
              <thead><tr>
                <th>{t('adm.dt.type')}</th><th>{t('adm.dt.pattern')}</th><th className="hidden md:table-cell">{t('adm.dt.wf')}</th><th className="hidden md:table-cell">{t('adm.dt.review')}</th>
                <th className="hidden lg:table-cell">{t('adm.dt.ret')}</th><th className="hidden lg:table-cell">{t('adm.dt.pubRule')}</th><th className="hidden xl:table-cell">{t('adm.dt.inUse')}</th>
                <th><span className="sr-only">{t('common.actions')}</span></th>
              </tr></thead>
              <tbody>
                {list.data!.map((d) => (
                  <tr key={d.code} className={cn(!d.active && 'opacity-60')} data-code={d.code}>
                    {/* Long names wrap instead of pushing the row actions out of the card (FS-M02-2). */}
                    <td className="whitespace-normal min-w-[180px] max-w-[260px]"><div className="flex items-center gap-3"><span className="tile sm t-navy"><DynIcon name={d.icon} /></span><div><div className="strong">{L(d.nameEn, d.nameAr)}</div>
                      <div className="text-[11.5px] muted flex gap-2"><span dir="ltr">{d.code}</span>{!d.active && <span>· {t('adm.inactive')}</span>}</div></div></div></td>
                    <td><code className="font-mono text-[12px]" dir="ltr">{d.idPattern}</code></td>
                    <td className="hidden md:table-cell whitespace-normal max-w-[200px]">{d.workflowTemplateId ? wfName.get(d.workflowTemplateId) ?? d.workflowTemplateId : '—'}</td>
                    <td className="hidden md:table-cell">{t('adm.months', { count: d.reviewMonths })}</td>
                    <td className="hidden lg:table-cell">{t('adm.years', { count: d.retentionYears })}</td>
                    <td className="hidden lg:table-cell"><Chip dot={false} tone={d.publishRule === 'all_translations_current' ? 'navy' : 'slate'}>{t(`adm.dt.rule.${d.publishRule}`)}</Chip></td>
                    <td className="hidden xl:table-cell num">{d.inUse}</td>
                    <td className="text-end whitespace-nowrap">
                      <IconButton label={t('adm.dt.editT', { name: L(d.nameEn, d.nameAr) })} onClick={() => setEditing(d)} data-testid={`dt-edit-${d.code}`}><PenLine /></IconButton>
                      {d.active
                        ? <IconButton label={t('adm.deactivate')} onClick={() => void act(() => request(`/adm/document-types/${d.code}/deactivate`, { method: 'POST', ifMatch: etag(d.version) }), t('adm.deactivated'))}><PowerOff /></IconButton>
                        : <IconButton label={t('adm.activate')} onClick={() => void act(() => request(`/adm/document-types/${d.code}/activate`, { method: 'POST', ifMatch: etag(d.version) }), t('adm.activated'))}><Power /></IconButton>}
                      <IconButton tone="danger" label={d.inUse > 0 ? t('adm.dt.inUseNoDelete', { count: d.inUse }) : t('common.delete')} disabled={d.inUse > 0} onClick={() => setDel(d)}><Trash2 /></IconButton>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
      {editing && <TypeModal type={editing === 'new' ? null : editing} types={list.data ?? []} templates={templates.data} onClose={() => setEditing(null)} onSaved={() => void refresh()} />}
      <ConfirmModal open={!!del} danger busy={busy} title={t('adm.deleteT', { name: del ? L(del.nameEn, del.nameAr) : '' })} body={t('adm.dt.deleteD')} confirmLabel={t('common.delete')}
        onClose={() => setDel(null)} onConfirm={() => del && void act(() => request(`/adm/document-types/${del.code}`, { method: 'DELETE', ifMatch: etag(del.version) }), t('adm.deleted'))} />
    </Page>
  );
}

function blank(): SaveDocumentTypeRequest {
  return {
    code: '', nameEn: '', nameAr: '', icon: 'file-text', idPattern: '{TYPE}-{DEPT}-{####}', parentTypeCodes: [], contentTemplateId: null, workflowTemplateId: null,
    workflowTemplateMinorId: null, reviewMonths: 12, retentionYears: 7, publishRule: 'master_only_with_banner', priorVersionsVisible: true, hrDisciplinaryLink: false,
    attestationDefault: false, metadataFieldKeys: [],
  };
}

function TypeModal({ type, types, templates, onClose, onSaved }: { type: DocumentTypeDto | null; types: DocumentTypeDto[]; templates?: TemplateOptionsDto; onClose: () => void; onSaved: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const err = useErrText();
  const onError = useApiErrorToast();
  const fields = useApiQuery<MetadataFieldDto[]>(['adm', 'metadata-fields', false], '/adm/metadata-fields');
  const [form, setForm] = useState<SaveDocumentTypeRequest>(() => {
    if (!type) return blank();
    const { active: _a, inUse: _i, version: _v, ...rest } = type;
    return rest;
  });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const extraSaves = useRef(new Map<string, () => Promise<void>>());
  const preview = useApiQuery<PreviewIdDto>(['adm', 'preview-id', type?.code], `/adm/document-types/${type?.code}/preview-id?dept=IT`, { enabled: !!type });
  const set = <K extends keyof SaveDocumentTypeRequest>(k: K, v: SaveDocumentTypeRequest[K]) => setForm((f) => ({ ...f, [k]: v }));

  // The next running number comes from the server for a saved type; a new type starts at 1.
  const nextNo = useMemo(() => {
    const m = preview.data && /(\d+)(?!.*\d)/.exec(preview.data.code);
    return m ? Number(m[1]) : 1;
  }, [preview.data]);
  const patternErr = patternError(form.idPattern);
  const example = !patternErr ? formatPattern(form.idPattern, form.code || 'TYPE', 'IT', new Date().getFullYear(), type && form.idPattern === type.idPattern ? nextNo : 1) : null;
  const [announce, setAnnounce] = useState('');
  useEffect(() => { const h = setTimeout(() => setAnnounce(example ?? ''), 600); return () => clearTimeout(h); }, [example]);

  const save = async () => {
    const e: Record<string, string> = {};
    if (!/^[A-Z]{2,4}$/.test(form.code)) e.code = 'type_code';
    if (!form.nameEn.trim()) e.nameEn = 'required';
    if (!form.nameAr.trim()) e.nameAr = 'required';
    if (patternErr) e.idPattern = patternErr;
    if (form.reviewMonths < 1 || form.reviewMonths > 120) e.reviewMonths = '1–120';
    if (form.retentionYears < 1 || form.retentionYears > 100) e.retentionYears = '1–100';
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const body = { ...form, nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() };
      if (type) await api.put(`/adm/document-types/${type.code}`, body, etag(type.version)); else await api.post('/adm/document-types', body);
      for (const step of extraSaves.current.values()) await step();
      toast.success(t('adm.saved'));
      onSaved();
      onClose();
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };

  const tmplOptions = (list: TemplateOptionsDto['workflow'] | undefined) => [{ value: '', label: t('adm.none') }, ...(list ?? []).map((o) => ({ value: o.id, label: L(o.nameEn, o.nameAr) }))];
  const others = types.filter((x) => x.code !== type?.code && x.active);

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" closeLabel={t('hdr.close')} title={type ? t('adm.dt.editT', { name: L(type.nameEn, type.nameAr) }) : t('adm.dt.add')}
      description={type && type.inUse > 0 ? t('adm.dt.newOnly', { count: type.inUse }) : undefined}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button variant="primary" loading={busy} onClick={() => void save()} data-testid="dt-save">{t('common.save')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4">
        <Field label={t('adm.code')} required help={type ? t('adm.codeFixed') : t('adm.dt.codeHelp')} error={err(errors.code)}>{(id, d) => (
          <Input id={id} aria-describedby={d} dir="ltr" maxLength={4} value={form.code} disabled={!!type} invalid={!!errors.code} onChange={(e) => set('code', e.target.value.toUpperCase())} data-testid="dt-code" />
        )}</Field>
        <Field label={t('adm.icon')}>{(id) => (
          <div id={id} role="radiogroup" aria-label={t('adm.icon')} className="flex flex-wrap gap-1">
            {Object.keys(ICONS).slice(0, 12).map((k) => (
              <button key={k} type="button" role="radio" aria-checked={form.icon === k} aria-label={t(`adm.icn.${k}`)} onClick={() => set('icon', k)}
                className={cn('icon-btn', form.icon === k && '!bg-[var(--feature)] !border-[var(--green-dark)]')}><DynIcon name={k} /></button>
            ))}
          </div>
        )}</Field>
        <NameFields en={form.nameEn} ar={form.nameAr} onEn={(v) => set('nameEn', v)} onAr={(v) => set('nameAr', v)} errors={{ en: err(errors.nameEn), ar: err(errors.nameAr) }} testId="dt-name" />
        <div className="sm:col-span-2 grid sm:grid-cols-2 gap-4 items-start">
          <Field label={t('adm.dt.pattern')} required help={t('adm.dt.patternHelp')} error={err(errors.idPattern ?? (form.idPattern ? patternErr ?? undefined : undefined))}>{(id, d) => (
            <Input id={id} aria-describedby={d} dir="ltr" className="font-mono" value={form.idPattern} invalid={!!(errors.idPattern || patternErr)} onChange={(e) => set('idPattern', e.target.value.toUpperCase())} data-testid="dt-pattern" />
          )}</Field>
          <div className="p-3 rounded-xl bg-[var(--surface-2)]" data-testid="dt-preview">
            <div className="text-[11.5px] muted flex items-center gap-1"><Hash className="w-3.5 h-3.5" aria-hidden />{t('adm.dt.nextId')}</div>
            <div className="font-mono font-bold text-[16px] mt-1" dir="ltr">{example ?? '—'}</div>
            <div className="sr-only" aria-live="polite">{announce && t('adm.dt.nextIdIs', { id: announce })}</div>
            {type && form.idPattern !== type.idPattern && <p className="help mt-1">{t('adm.dt.patternChange')}</p>}
          </div>
        </div>
        <Field label={t('adm.dt.wf')} help={t('adm.dt.wfHelp')}>{(id, d) => <Select id={id} aria-describedby={d} value={form.workflowTemplateId ?? ''} onChange={(e) => set('workflowTemplateId', e.target.value || null)} options={tmplOptions(templates?.workflow)} />}</Field>
        <Field label={t('adm.dt.wfMinor')}>{(id) => <Select id={id} value={form.workflowTemplateMinorId ?? ''} onChange={(e) => set('workflowTemplateMinorId', e.target.value || null)} options={tmplOptions(templates?.workflow)} />}</Field>
        <Field label={t('adm.dt.template')} help={templates?.content.length ? undefined : t('adm.dt.templateLater')}>{(id, d) => <Select id={id} aria-describedby={d} value={form.contentTemplateId ?? ''} onChange={(e) => set('contentTemplateId', e.target.value || null)} options={tmplOptions(templates?.content)} />}</Field>
        <Field label={t('adm.dt.pubRule')}>{(id) => <Select id={id} value={form.publishRule} onChange={(e) => set('publishRule', e.target.value)} options={PUBLISH_RULES.map((r) => ({ value: r, label: t(`adm.dt.rule.${r}`) }))} />}</Field>
        <Field label={t('adm.dt.review')} error={err(errors.reviewMonths)}>{(id, d) => (
          <Select id={id} aria-describedby={d} value={String(form.reviewMonths)} onChange={(e) => set('reviewMonths', Number(e.target.value))}
            options={[...new Set([...REVIEW_MONTHS, form.reviewMonths])].sort((a, b) => a - b).map((m) => ({ value: String(m), label: t('adm.months', { count: m }) }))} />
        )}</Field>
        <Field label={t('adm.dt.ret')} error={err(errors.retentionYears)}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={100} value={form.retentionYears} invalid={!!errors.retentionYears} onChange={(e) => set('retentionYears', Number(e.target.value))} />}</Field>
      </div>
      <fieldset className="mt-4">
        <legend className="label mb-2">{t('adm.dt.parents')}</legend>
        <div className="flex flex-wrap gap-2">
          {others.length === 0 && <span className="text-[13px] muted">{t('adm.none')}</span>}
          {others.map((o) => <Checkbox key={o.code} className="tag !h-8 !px-3" label={L(o.nameEn, o.nameAr)} checked={form.parentTypeCodes.includes(o.code)}
            onChange={(e) => set('parentTypeCodes', e.target.checked ? [...form.parentTypeCodes, o.code] : form.parentTypeCodes.filter((x) => x !== o.code))} />)}
        </div>
        <p className="help mt-1">{t('adm.dt.parentsHelp')}</p>
      </fieldset>
      <fieldset className="mt-4">
        <legend className="label mb-2">{t('adm.dt.fields')}</legend>
        <div className="flex flex-wrap gap-2">
          {(fields.data ?? []).map((f) => <Checkbox key={f.key} className="tag !h-8 !px-3" label={L(f.labelEn, f.labelAr)} checked={form.metadataFieldKeys.includes(f.key)}
            onChange={(e) => set('metadataFieldKeys', e.target.checked ? [...form.metadataFieldKeys, f.key] : form.metadataFieldKeys.filter((x) => x !== f.key))} />)}
        </div>
      </fieldset>
      <div className="flex flex-col gap-3 mt-4">
        <Switch label={t('adm.dt.attestSw')} checked={form.attestationDefault} onChange={(e) => set('attestationDefault', e.target.checked)} />
        <Switch label={t('adm.dt.priorSw')} checked={form.priorVersionsVisible} onChange={(e) => set('priorVersionsVisible', e.target.checked)} />
        <Switch label={t('adm.dt.hrSw')} checked={form.hrDisciplinaryLink} onChange={(e) => set('hrDisciplinaryLink', e.target.checked)} />
      </div>
      {type && docTypeSections().map(({ id, component: C }) => (
        <C key={id} typeCode={type.code} hrDisciplinaryLink={form.hrDisciplinaryLink} onRegister={(fn) => extraSaves.current.set(id, fn)} />
      ))}
    </Modal>
  );
}
