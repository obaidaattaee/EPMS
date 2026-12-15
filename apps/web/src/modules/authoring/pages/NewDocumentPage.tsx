import { useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { ArrowLeft, ArrowRight, Check, Copy, FilePlus2, FileUp, Hash, Landmark, Lock, Sparkles, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiQuery } from '@epms/api-client';
import { AiLabel, Button, Card, Checkbox, Combobox, Field, IconButton, Input, Select, Skeleton, Stepper, Textarea, Tooltip, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useSession } from '../../../lib/session';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { DynIcon } from '../../adm/icons';
import { FileRejectedError, fieldErrorsOf, uploadScanned } from '../../adm/lib';
import type { DocumentTypeDto, MetadataFieldDto, PreviewIdDto } from '../../adm/types';
import { useCatalog } from '../../lib/lib';
import type { Classification, Suggestion } from '../../lib/types';
import { PeoplePicker } from '../components';
import { fileSize, store } from '../lib';
import type { AutSettings, CreateDraftRequest, DraftCreated, FrameworkTemplateDto, StartMode, TemplateInfo } from '../types';
import type { FrameworkRef } from '../../lib/types';

const KEY = 'aut.wizard';
const CLASSES: Classification[] = ['public', 'internal', 'confidential', 'restricted'];

interface WizardState {
  step: number;
  type: string;
  titleEn: string; titleAr: string; categoryId: string; departmentCode: string; ownerId: string | null; ownerLabel: string;
  classification: Classification; master: 'en' | 'ar'; reviewMonths: string; frameworkIds: string[]; custom: Record<string, unknown>;
  start: StartMode; file: { id: string; name: string; size: number } | null; cloneId: string | null; cloneLabel: string; copyAttachments: boolean; aiPrompt: string;
  frameworkKey?: string; frameworkDomain?: string;
}

const initial = (ownerId: string | null, ownerLabel: string, dept: string): WizardState => ({
  step: 0, type: 'POL', titleEn: '', titleAr: '', categoryId: '', departmentCode: dept, ownerId, ownerLabel, classification: 'internal', master: 'en',
  reviewMonths: '', frameworkIds: [], custom: {}, start: 'template', file: null, cloneId: null, cloneLabel: '', copyAttachments: false, aiPrompt: '',
});

/** New document wizard (M04 §7.1). The document is created only on the last step; input survives a refresh (sessionStorage). */
export function NewDocumentPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const { me } = useSession();
  const catalog = useCatalog();
  const types = useApiQuery<DocumentTypeDto[]>(['adm', 'doc-types'], '/adm/document-types');
  const fields = useApiQuery<MetadataFieldDto[]>(['adm', 'metadata-fields'], '/adm/metadata-fields');
  const settings = useApiQuery<AutSettings>(['aut', 'settings'], '/aut/settings', { retry: false });
  const [f, setF] = useState<WizardState>(() => store.get<WizardState>(KEY)
    ?? initial(me?.userId ?? null, L(me?.user?.nameEn ?? me?.displayName, me?.user?.nameAr ?? me?.displayNameAr), me?.user?.unit?.code ?? ''));
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const set = (patch: Partial<WizardState>) => setF((x) => ({ ...x, ...patch }));
  useEffect(() => { store.set(KEY, f); }, [f]);

  const activeTypes = useMemo(() => (types.data ?? []).filter((x) => x.active), [types.data]);
  const type = activeTypes.find((x) => x.code === f.type);
  const template = useApiQuery<TemplateInfo | undefined>(['aut', 'template', f.type], `/aut/templates/active/${f.type}`, { enabled: !!f.type });
  const preview = useApiQuery<PreviewIdDto>(['adm', 'preview-id', f.type, f.departmentCode], `/adm/document-types/${f.type}/preview-id?dept=${encodeURIComponent(f.departmentCode || 'XX')}`, { enabled: !!f.type });
  const typeFields = useMemo(() => (fields.data ?? []).filter((x) => x.active && (type?.metadataFieldKeys.includes(x.key) || x.appliesToTypeCodes.includes(f.type))), [fields.data, type, f.type]);

  // Step 2 errors, shown after the first "Next".
  const errors = useMemo(() => {
    const e: Record<string, string> = {};
    if (f.master === 'en' && !f.titleEn.trim()) e.titleEn = t('aut.new.err.title');
    if (f.master === 'ar' && !f.titleAr.trim()) e.titleAr = t('aut.new.err.title');
    if (!f.categoryId) e.categoryId = t('aut.new.err.required');
    if (!f.departmentCode) e.departmentCode = t('aut.new.err.required');
    if (!f.ownerId) e.ownerId = t('aut.new.err.required');
    for (const x of typeFields) {
      const v = f.custom[x.key];
      if (x.required && (v === undefined || v === null || v === '' || (Array.isArray(v) && v.length === 0))) e[`custom.${x.key}`] = t('aut.new.err.required');
    }
    return { ...e, ...serverErrors };
  }, [f, typeFields, t, serverErrors]);
  const startError = f.start === 'upload' && !f.file ? t('aut.new.err.file') : f.start === 'clone' && !f.cloneId ? t('aut.new.err.clone')
    : f.start === 'framework' && !f.frameworkKey ? t('aut.new.err.framework') : null;

  const focusFirstInvalid = () => setTimeout(() => (document.querySelector('[aria-invalid="true"]') as HTMLElement | null)?.focus(), 0);

  const next = async () => {
    if (f.step === 1 && Object.keys(errors).length) { setTried(true); focusFirstInvalid(); return; }
    if (f.step < 2) { setTried(false); set({ step: f.step + 1 }); return; }
    if (startError) { setTried(true); return; }
    await create();
  };

  const create = async () => {
    setBusy(true);
    const body: CreateDraftRequest = {
      typeCode: f.type, start: f.start,
      meta: {
        titleEn: f.titleEn.trim() || null, titleAr: f.titleAr.trim() || null, categoryId: f.categoryId || null, departmentCode: f.departmentCode || null,
        ownerId: f.ownerId, classification: f.classification, masterLanguage: f.master, reviewFrequencyMonths: f.reviewMonths ? Number(f.reviewMonths) : null,
        frameworkIds: f.frameworkIds, custom: f.custom,
      },
      sourceFileId: f.start === 'upload' ? f.file?.id ?? null : null,
      cloneOfDocumentId: f.start === 'clone' ? f.cloneId : null, copyAttachments: f.start === 'clone' && f.copyAttachments,
      frameworkTemplateId: f.start === 'framework' && f.frameworkKey ? (f.frameworkDomain ? `${f.frameworkKey}/${f.frameworkDomain}` : f.frameworkKey) : null,
    };
    try {
      const r = await api.post<DraftCreated>('/aut/drafts', body);
      store.remove(KEY);
      toast.success(t('aut.new.created', { code: r.code }));
      await navigate({ to: '/documents/$code/edit', params: { code: r.code } });
    } catch (e) {
      const fe = fieldErrorsOf(e);
      if (fe) {
        const mapped = Object.fromEntries(Object.entries(fe).map(([k, v]) => [k.replace(/^meta\./, ''), t(`aut.new.err.${v}`, { defaultValue: t('aut.new.err.invalid') })]));
        setServerErrors(mapped);
        if (Object.keys(mapped).some((k) => !['sourceFileId', 'cloneOfDocumentId', 'start', 'frameworkTemplateId'].includes(k))) { set({ step: 1 }); setTried(true); focusFirstInvalid(); }
        else onError(e);
      } else if (e instanceof ApiError && e.status === 409) {
        toast.error(e.message || t('dk.toastErr'), { undo: { label: t('aut.retry'), onUndo: () => void create() } });
      } else onError(e);
    } finally { setBusy(false); }
  };

  const steps = [t('aut.new.s1'), t('aut.new.s2'), t('aut.new.s3')];
  const back = () => (f.step > 0 ? set({ step: f.step - 1 }) : void navigate({ to: '/$page', params: { page: 'documents' } }));
  const cancel = () => { store.remove(KEY); void navigate({ to: '/$page', params: { page: 'documents' } }); };

  return (
    <Page>
      <div className="max-w-[1100px] mx-auto">
        <Card data-testid="wizard">
          <div className="flex items-center gap-2 pe-3">
            <div className="flex-1 min-w-0"><Stepper steps={steps} current={f.step} label={t('aut.new.steps')} /></div>
            <IconButton label={t('aut.new.discard')} onClick={cancel} data-testid="wizard-discard"><X /></IconButton>
          </div>
          {f.step === 0 && (
            <div className="card-b !p-6" data-testid="step-type">
              <h2 className="font-bold text-[17px]">{t('aut.new.pickType')}</h2>
              <p className="muted text-[13px] mb-4">{t('aut.new.pickTypeD')}</p>
              {types.isPending ? <div className="grid sm:grid-cols-2 lg:grid-cols-3 gap-3">{[0, 1, 2].map((i) => <Skeleton key={i} className="h-28" />)}</div> : (
                <div className="grid sm:grid-cols-2 lg:grid-cols-3 gap-3" role="radiogroup" aria-label={t('aut.new.pickType')}>
                  {activeTypes.map((ty) => (
                    <button key={ty.code} type="button" role="radio" aria-checked={f.type === ty.code} className={cn('option-card text-start', f.type === ty.code && 'on')}
                      onClick={() => set({ type: ty.code, reviewMonths: '', custom: {} })} data-type={ty.code}>
                      <span className="flex items-center gap-3">
                        <span className="tile t-navy" aria-hidden><DynIcon name={ty.icon} /></span>
                        <span><span className="block font-bold">{L(ty.nameEn, ty.nameAr)}</span><span className="block text-[12px] muted font-mono" dir="ltr">{ty.idPattern}</span></span>
                      </span>
                      <span className="flex flex-wrap gap-1.5 mt-3 text-[11.5px]">
                        <span className="tag">{t('aut.new.review', { n: ty.reviewMonths })}</span>
                        <span className="tag">{t('aut.new.retention', { n: ty.retentionYears })}</span>
                        <span className="tag">{t('aut.new.inUse', { n: ty.inUse })}</span>
                      </span>
                    </button>
                  ))}
                </div>
              )}
              <div className="mt-5 p-4 rounded-2xl bg-[var(--surface-2)]" data-testid="template-sections">
                <div className="text-[12px] font-bold muted uppercase tracking-wide mb-2">{t('aut.new.templateSecs')}</div>
                {template.data?.sections.length ? (
                  <ul className="flex flex-wrap gap-2">
                    {template.data.sections.map((s) => (
                      <li key={s.key} className="tag">
                        {s.mandatory ? <Check className="ic c-success" aria-hidden /> : null}
                        <span>{L(s.titleEn, s.titleAr)}</span>
                        {!s.mandatory && <span className="muted">({t('aut.new.optional')})</span>}
                      </li>
                    ))}
                  </ul>
                ) : <p className="text-[12.5px] muted">{template.isPending ? '…' : t('aut.new.noTemplate')}</p>}
              </div>
            </div>
          )}

          {f.step === 1 && (
            <div className="card-b !p-6 flex flex-col gap-5" data-testid="step-details">
              <div className="flex flex-wrap items-center gap-3 p-3 rounded-2xl bg-[var(--brand-soft)]" aria-live="polite">
                <Hash className="ic c-brand" aria-hidden />
                <span className="text-[13px]">{t('aut.new.idPreview')}</span>
                <span className="font-mono font-bold c-brand" dir="ltr" data-testid="id-preview">{preview.data?.code ?? '…'}</span>
                <span className="text-[11.5px] muted ms-auto">{t('aut.new.neverReused')}</span>
              </div>
              <div className="grid sm:grid-cols-2 gap-4">
                <Field label={t('aut.new.titleEn')} required={f.master === 'en'} error={tried ? errors.titleEn : undefined}>
                  {(id, d) => <Input id={id} aria-describedby={d} dir="ltr" lang="en" value={f.titleEn} invalid={tried && !!errors.titleEn} placeholder={t('aut.new.titleEnPh')}
                    onChange={(e) => { set({ titleEn: e.target.value }); setServerErrors({}); }} data-testid="title-en" />}
                </Field>
                <Field label={t('aut.new.titleAr')} required={f.master === 'ar'} error={tried ? errors.titleAr : undefined}>
                  {(id, d) => <Input id={id} aria-describedby={d} dir="rtl" lang="ar" value={f.titleAr} invalid={tried && !!errors.titleAr} placeholder={t('aut.new.titleArPh')}
                    onChange={(e) => { set({ titleAr: e.target.value }); setServerErrors({}); }} data-testid="title-ar" />}
                </Field>
                <Field label={t('aut.new.category')} required error={tried ? errors.categoryId : undefined}>
                  {(id, d) => <Select id={id} aria-describedby={d} value={f.categoryId} invalid={tried && !!errors.categoryId} onChange={(e) => set({ categoryId: e.target.value })}
                    options={[{ value: '', label: t('aut.new.select') }, ...(catalog.data?.categories ?? []).map((c) => ({ value: c.id, label: L(c.nameEn, c.nameAr) }))]} data-testid="category" />}
                </Field>
                <Field label={t('aut.new.department')} required error={tried ? errors.departmentCode : undefined}>
                  {(id, d) => <Select id={id} aria-describedby={d} value={f.departmentCode} invalid={tried && !!errors.departmentCode} onChange={(e) => set({ departmentCode: e.target.value })}
                    options={[{ value: '', label: t('aut.new.select') }, ...(catalog.data?.departments ?? []).map((x) => ({ value: x.code, label: L(x.nameEn, x.nameAr) }))]} data-testid="department" />}
                </Field>
                <Field label={t('aut.new.owner')} required error={tried ? errors.ownerId : undefined}>
                  {(id, d) => <PeoplePicker id={id} describedBy={d} value={f.ownerId} valueLabel={f.ownerLabel} invalid={tried && !!errors.ownerId} onChange={(v, label) => set({ ownerId: v, ownerLabel: label })} />}
                </Field>
                <Field label={t('aut.new.classification')} required>
                  {() => (
                    <div className="seg w-full" role="radiogroup" aria-label={t('aut.new.classification')}>
                      {CLASSES.map((c) => <button key={c} type="button" role="radio" aria-checked={f.classification === c} className={cn('flex-1', f.classification === c && 'on')} onClick={() => set({ classification: c })}>{t(`lib.cls.${c}`)}</button>)}
                    </div>
                  )}
                </Field>
                <Field label={t('aut.new.master')}>
                  {() => (
                    <div className="seg w-full" role="radiogroup" aria-label={t('aut.new.master')}>
                      {(['en', 'ar'] as const).map((l) => <button key={l} type="button" role="radio" aria-checked={f.master === l} lang={l} className={cn('flex-1', f.master === l && 'on')} onClick={() => set({ master: l })} data-testid={`master-${l}`}>{l === 'en' ? 'English' : 'العربية'}</button>)}
                    </div>
                  )}
                </Field>
                <Field label={t('aut.new.reviewFreq')} help={t('aut.new.reviewHelp')}>
                  {(id, d) => <Select id={id} aria-describedby={d} value={f.reviewMonths} onChange={(e) => set({ reviewMonths: e.target.value })}
                    options={[{ value: '', label: t('aut.new.reviewDefault', { n: type?.reviewMonths ?? 12 }) }, ...[6, 12, 24, 36].filter((n) => n !== type?.reviewMonths).map((n) => ({ value: String(n), label: t('aut.new.reviewEvery', { n }) }))]} />}
                </Field>
              </div>
              {!!catalog.data?.frameworks.length && (
                <fieldset className="field">
                  <legend className="label">{t('aut.new.frameworks')}</legend>
                  <div className="flex flex-wrap gap-2">
                    {catalog.data.frameworks.map((fx) => (
                      <Checkbox key={fx.id} label={L(fx.nameEn, fx.nameAr)} checked={f.frameworkIds.includes(fx.id)}
                        onChange={(e) => set({ frameworkIds: e.target.checked ? [...f.frameworkIds, fx.id] : f.frameworkIds.filter((x) => x !== fx.id) })} />
                    ))}
                  </div>
                </fieldset>
              )}
              {typeFields.length > 0 && (
                <div className="grid sm:grid-cols-2 gap-4" data-testid="custom-fields">
                  {typeFields.map((x) => <CustomField key={x.key} field={x} value={f.custom[x.key]} error={tried ? errors[`custom.${x.key}`] : undefined}
                    onChange={(v) => set({ custom: { ...f.custom, [x.key]: v } })} />)}
                </div>
              )}
            </div>
          )}

          {f.step === 2 && (
            <StartStep f={f} set={set} maxMb={settings.data?.maxAttachmentMb ?? 50} error={tried ? startError : null} frameworks={catalog.data?.frameworks ?? []} />
          )}

          <div className="sticky-bar">
            <Button variant="ghost" icon={<ArrowLeft className="flip-rtl" />} onClick={back} data-testid="wizard-back">{f.step > 0 ? t('aut.new.back') : t('common.cancel')}</Button>
            <div className="flex gap-2 items-center">
              <span className="text-[12px] muted hidden sm:inline">{t('aut.new.autosave')}</span>
              <Button variant="primary" loading={busy} iconEnd={<ArrowRight />} onClick={() => void next()} data-testid="wizard-next">{f.step === 2 ? t('aut.new.create') : t('aut.new.next')}</Button>
            </div>
          </div>
        </Card>
      </div>
    </Page>
  );
}

function CustomField({ field, value, onChange, error }: { field: MetadataFieldDto; value: unknown; onChange: (v: unknown) => void; error?: string }) {
  const L = useBilingual();
  const { t } = useTranslation();
  const label = L(field.labelEn, field.labelAr);
  const help = L(field.helpEn, field.helpAr) || undefined;
  const catalog = useCatalog();
  if (field.type === 'multi_select') {
    const list = Array.isArray(value) ? (value as string[]) : [];
    return (
      <fieldset className="field" aria-invalid={!!error || undefined}>
        <legend className="label">{label}{field.required && <span className="req" aria-hidden>*</span>}</legend>
        <div className="flex flex-wrap gap-2">{field.options.map((o) => <Checkbox key={o.value} label={L(o.en, o.ar)} checked={list.includes(o.value)} onChange={(e) => onChange(e.target.checked ? [...list, o.value] : list.filter((v) => v !== o.value))} />)}</div>
        {error ? <span className="err" role="alert">{error}</span> : help ? <span className="help">{help}</span> : null}
      </fieldset>
    );
  }
  return (
    <Field label={label} required={field.required} help={help} error={error}>
      {(id, d) => {
        const common = { id, 'aria-describedby': d, 'aria-required': field.required || undefined, invalid: !!error, 'data-field': field.key };
        if (field.type === 'single_select') return <Select {...common} value={(value as string) ?? ''} onChange={(e) => onChange(e.target.value)} options={[{ value: '', label: t('aut.new.select') }, ...field.options.map((o) => ({ value: o.value, label: L(o.en, o.ar) }))]} />;
        if (field.type === 'org_unit') return <Select {...common} value={(value as string) ?? ''} onChange={(e) => onChange(e.target.value)} options={[{ value: '', label: t('aut.new.select') }, ...(catalog.data?.departments ?? []).map((x) => ({ value: x.code, label: L(x.nameEn, x.nameAr) }))]} />;
        if (field.type === 'user') return <PeoplePicker id={id} describedBy={d} value={(value as string) ?? null} invalid={!!error} onChange={(v) => onChange(v)} />;
        if (field.type === 'number') return <Input {...common} type="number" inputMode="decimal" dir="ltr" value={(value as string | number | undefined) ?? ''} onChange={(e) => onChange(e.target.value === '' ? null : Number(e.target.value))} />;
        if (field.type === 'date') return <Input {...common} type="date" dir="ltr" value={(value as string) ?? ''} onChange={(e) => onChange(e.target.value || null)} />;
        return <Input {...common} dir="auto" value={(value as string) ?? ''} onChange={(e) => onChange(e.target.value)} />;
      }}
    </Field>
  );
}

const SOURCES: { k: StartMode; icon: React.ReactNode; tone: string; disabled?: 'm22' }[] = [
  { k: 'template', icon: <FilePlus2 />, tone: 't-navy' },
  { k: 'upload', icon: <FileUp />, tone: 't-sky' },
  { k: 'clone', icon: <Copy />, tone: 't-teal' },
  { k: 'framework', icon: <Landmark />, tone: 't-gold' },
  { k: 'ai', icon: <Sparkles />, tone: 't-violet', disabled: 'm22' },
];

function StartStep({ f, set, maxMb, error, frameworks }: {
  f: WizardState; set: (p: Partial<WizardState>) => void; maxMb: number; error: string | null; frameworks: FrameworkRef[];
}) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const [uploading, setUploading] = useState(false);
  const [drag, setDrag] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const [q, setQ] = useState('');
  const docs = useApiQuery<Suggestion[]>(['lib', 'suggest', q], `/lib/search/suggest?q=${encodeURIComponent(q)}`, { enabled: f.start === 'clone' && q.trim().length > 0 });
  const outline = useApiQuery<FrameworkTemplateDto>(['aut', 'framework-template', f.frameworkKey], `/aut/framework-templates/${encodeURIComponent(f.frameworkKey ?? '')}`,
    { enabled: f.start === 'framework' && !!f.frameworkKey });
  const tooLarge = !!outline.data && !f.frameworkDomain && outline.data.controls > outline.data.maxControls;

  const upload = async (file: File | undefined) => {
    if (!file) return;
    if (!/\.(docx|pdf)$/i.test(file.name)) { toast.error(t('aut.new.err.fileType')); return; }
    if (file.size > maxMb * 1024 * 1024) { toast.error(t('aut.new.err.fileSize', { n: maxMb })); return; }
    setUploading(true);
    try {
      const id = await uploadScanned(file, 'aut');
      set({ file: { id, name: file.name, size: file.size } });
    } catch (e) {
      toast.error(e instanceof FileRejectedError ? t('aut.file.rejected') : t('dk.toastErr'));
    } finally { setUploading(false); }
  };

  return (
    <div className="card-b !p-6" data-testid="step-start">
      <h2 className="font-bold text-[17px]">{t('aut.new.source')}</h2>
      <p className="muted text-[13px] mb-4">{t('aut.new.sourceD')}</p>
      <div className="grid sm:grid-cols-2 lg:grid-cols-3 gap-3" role="radiogroup" aria-label={t('aut.new.source')}>
        {SOURCES.map((s) => {
          // M15 enabled: the framework option needs at least one framework to start from.
          const disabled = s.k === 'framework' ? (frameworks.length ? undefined : 'noFrameworks') : s.disabled;
          const card = (
            <button key={s.k} type="button" role="radio" aria-checked={f.start === s.k} disabled={!!disabled} aria-disabled={!!disabled || undefined}
              className={cn('option-card text-start w-full', f.start === s.k && 'on', disabled && 'opacity-60 cursor-not-allowed')} onClick={() => !disabled && set({ start: s.k })} data-start={s.k}>
              <span className={cn('tile', s.tone)} aria-hidden>{s.icon}</span>
              <span className="block font-bold mt-3">{t(`aut.new.src.${s.k}`)}</span>
              <span className="block text-[12.5px] muted mt-1">{t(`aut.new.src.${s.k}D`)}</span>
              {s.k === 'ai' && <span className="mt-2 inline-flex"><AiLabel>{t('aut.ai.generated')}</AiLabel></span>}
            </button>
          );
          return disabled ? <Tooltip key={s.k} content={t(`aut.new.soon.${disabled}`)}><span className="block">{card}</span></Tooltip> : card;
        })}
      </div>

      {f.start === 'upload' && (
        <div className="mt-4">
          {f.file ? (
            <div className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]" data-testid="source-file">
              <span className="tile sm t-sky" aria-hidden><FileUp /></span>
              <div className="flex-1 min-w-0"><div className="font-semibold truncate" dir="auto">{f.file.name}</div><div className="text-[12px] muted">{fileSize(f.file.size, i18n.language)} · <span className="c-success">{t('aut.file.clean')}</span></div></div>
              <IconButton label={t('aut.new.removeFile')} onClick={() => set({ file: null })}><X /></IconButton>
            </div>
          ) : (
            <label className={cn('block border-2 border-dashed rounded-2xl p-8 text-center cursor-pointer', drag ? 'border-[var(--brand)] bg-[var(--brand-soft)]' : 'border-[var(--border-strong)]', error && 'border-[var(--danger)]')}
              onDragOver={(e) => { e.preventDefault(); setDrag(true); }} onDragLeave={() => setDrag(false)}
              onDrop={(e) => { e.preventDefault(); setDrag(false); void upload(e.dataTransfer.files[0]); }} data-testid="source-drop">
              <FileUp className="ic mx-auto c-brand" style={{ width: 28, height: 28 }} aria-hidden />
              <span className="block font-semibold mt-2">{uploading ? t('aut.file.scanning') : t('aut.new.drop')}</span>
              <span className="block text-[12.5px] muted">{t('aut.new.dropD', { n: maxMb })}</span>
              <input ref={input} type="file" className="sr-only" accept=".docx,.pdf,application/pdf,application/vnd.openxmlformats-officedocument.wordprocessingml.document"
                onChange={(e) => void upload(e.target.files?.[0])} disabled={uploading} data-testid="source-input" />
            </label>
          )}
        </div>
      )}

      {f.start === 'clone' && (
        <div className="mt-4 grid sm:grid-cols-2 gap-4 items-end">
          <Field label={t('aut.new.cloneOf')} required error={error ?? undefined}>
            {(id, d) => <Combobox id={id} aria-describedby={d} invalid={!!error} value={f.cloneId} selectedLabel={f.cloneLabel} onQueryChange={setQ}
              options={(docs.data ?? []).map((x) => ({ value: x.id, label: `${x.code} · ${L(x.titleEn, x.titleAr)}` }))}
              onChange={(v) => { const x = docs.data?.find((d2) => d2.id === v); set({ cloneId: v, cloneLabel: x ? `${x.code} · ${L(x.titleEn, x.titleAr)}` : '' }); }}
              placeholder={t('aut.new.clonePick')} searchPlaceholder={t('aut.new.cloneSearch')} emptyText={q ? t('aut.new.cloneNone') : t('aut.new.cloneType')} />}
          </Field>
          <Checkbox label={t('aut.new.copyAttachments')} checked={f.copyAttachments} onChange={(e) => set({ copyAttachments: e.target.checked })} />
        </div>
      )}

      {f.start === 'framework' && (
        <div className="mt-4 grid sm:grid-cols-2 gap-4 items-start" data-testid="framework-template">
          <Field label={t('aut.new.frameworkPick')} required error={error ?? undefined}>
            {(id, d) => <Select id={id} aria-describedby={d} value={f.frameworkKey ?? ''} invalid={!!error} data-testid="framework-pick"
              onChange={(e) => set({ frameworkKey: e.target.value, frameworkDomain: '' })}
              options={[{ value: '', label: t('aut.new.frameworkChoose') }, ...frameworks.map((x) => ({ value: x.id, label: `${x.code} · ${L(x.nameEn, x.nameAr)}` }))]} />}
          </Field>
          {outline.data && (
            <Field label={t('aut.new.frameworkDomain')} error={tooLarge ? t('aut.new.err.frameworkLarge', { n: outline.data.maxControls }) : undefined}>
              {(id, d) => <Select id={id} aria-describedby={d} value={f.frameworkDomain ?? ''} invalid={tooLarge} data-testid="framework-domain"
                onChange={(e) => set({ frameworkDomain: e.target.value })}
                options={[{ value: '', label: t('aut.new.frameworkAll', { n: outline.data!.controls }) },
                  ...outline.data!.domains.map((x) => ({ value: x.code, label: t('aut.new.frameworkDomainOpt', { name: L(x.nameEn, x.nameAr) || x.code, n: x.controls }) }))]} />}
            </Field>
          )}
          <p className="text-[12.5px] muted sm:col-span-2">{t('aut.new.frameworkHelp')}</p>
        </div>
      )}

      {f.start === 'ai' && (
        <div className="mt-4">
          <Field label={t('aut.new.prompt')} help={t('aut.new.aiHelp')}>
            {(id, d) => <Textarea id={id} aria-describedby={d} value={f.aiPrompt} onChange={(e) => set({ aiPrompt: e.target.value })} placeholder={t('aut.new.promptPh')} />}
          </Field>
        </div>
      )}
      {error && f.start === 'upload' && <p className="err mt-2" role="alert">{error}</p>}
      <p className="text-[12px] muted mt-4 flex items-center gap-1.5"><Lock className="ic" aria-hidden />{t('aut.new.createdOnlyNow')}</p>
    </div>
  );
}
