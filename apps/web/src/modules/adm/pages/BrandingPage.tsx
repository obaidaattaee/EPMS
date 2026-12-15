import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Check, FileText, Globe, ImageUp, Palette, ShieldAlert, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, CardHeader, Field, Input, ScreenState, Select, TableSkeleton, toast, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast } from '../../iam/lib';
import { useErrText } from '../components';
import { etag, fieldErrorsOf, FileRejectedError, uploadScanned } from '../lib';
import type { BrandingDto } from '../types';
import { BRANDING_QUERY_KEY } from '../../../shell/branding';

/** WCAG relative luminance of a #RRGGBB colour. */
function luminance(hex: string) {
  const c = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((v) => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
  return 0.2126 * c[0]! + 0.7152 * c[1]! + 0.0722 * c[2]!;
}
/** Contrast ratio of white text on the colour. */
export const contrastOnWhite = (hex: string) => (/^#[0-9a-fA-F]{6}$/.test(hex) ? 1.05 / (luminance(hex) + 0.05) : 0);

interface Form {
  logoFileId: string | null; primaryColor: string; fontLatin: string; fontArabic: string; watermarkTextEn: string; watermarkTextAr: string; exportFooterEn: string; exportFooterAr: string;
  /** External-portal override (G-M09-2): '' / null = same as the tenant. */
  externalLogoFileId: string | null; externalPrimaryColor: string;
}

export function BrandingPage() {
  const { t } = useTranslation();
  const err = useErrText();
  const onError = useApiErrorToast();
  const qc = useQueryClient();
  const brand = useApiQuery<BrandingDto>(['adm', 'branding'], '/adm/branding');
  const b = brand.data;
  const [form, setForm] = useState<Form | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [logoPreview, setLogoPreview] = useState<string | null>(null);
  const [extPreview, setExtPreview] = useState<string | null>(null);
  const [rejected, setRejected] = useState<string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const extFileRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (b) setForm({ logoFileId: b.logoFileId, primaryColor: b.primaryColor, fontLatin: b.fontLatin, fontArabic: b.fontArabic,
      watermarkTextEn: b.watermarkTextEn ?? '', watermarkTextAr: b.watermarkTextAr ?? '', exportFooterEn: b.exportFooterEn ?? '', exportFooterAr: b.exportFooterAr ?? '',
      externalLogoFileId: b.externalLogoFileId ?? null, externalPrimaryColor: b.externalPrimaryColor ?? '' });
  }, [b]);
  useEffect(() => () => { if (logoPreview) URL.revokeObjectURL(logoPreview); }, [logoPreview]);
  useEffect(() => () => { if (extPreview) URL.revokeObjectURL(extPreview); }, [extPreview]);

  if (brand.isPending || (b && !form)) return <Page title={t('nav.branding')}><Card><TableSkeleton rows={6} cols={3} /></Card></Page>;
  if (brand.error || !b || !form) return <Page title={t('nav.branding')}><Card><ScreenState kind="error" traceId={brand.error?.traceId} onRetry={() => void brand.refetch()} /></Card></Page>;

  const ratio = contrastOnWhite(form.primaryColor);
  const colorOk = ratio >= 4.5;
  const extColorOk = !form.externalPrimaryColor.trim() || contrastOnWhite(form.externalPrimaryColor) >= 4.5;
  const extDirty = (form.externalLogoFileId ?? null) !== (b.externalLogoFileId ?? null) || form.externalPrimaryColor.toUpperCase() !== (b.externalPrimaryColor ?? '').toUpperCase();
  const dirty = extDirty || form.logoFileId !== b.logoFileId || form.primaryColor.toUpperCase() !== b.primaryColor.toUpperCase() || form.fontLatin !== b.fontLatin || form.fontArabic !== b.fontArabic
    || form.watermarkTextEn !== (b.watermarkTextEn ?? '') || form.watermarkTextAr !== (b.watermarkTextAr ?? '') || form.exportFooterEn !== (b.exportFooterEn ?? '') || form.exportFooterAr !== (b.exportFooterAr ?? '');
  const logo = logoPreview ?? (form.logoFileId === b.logoFileId ? b.logoUrl : null);
  const extLogo = extPreview ?? (form.externalLogoFileId && form.externalLogoFileId === b.externalLogoFileId ? b.externalLogoUrl ?? null : null);

  const upload = async (file: File, external = false) => {
    setRejected(null);
    if (!['image/png', 'image/svg+xml'].includes(file.type) || file.size > 1_048_576) { setRejected(t('adm.br.logoRule')); return; }
    setUploading(true);
    try {
      const id = await uploadScanned(file, 'adm');
      if (external) { setExtPreview(URL.createObjectURL(file)); setForm({ ...form, externalLogoFileId: id }); }
      else { setLogoPreview(URL.createObjectURL(file)); setForm({ ...form, logoFileId: id }); }
    } catch (e) { if (e instanceof FileRejectedError) setRejected(t('adm.br.logoRejected', { reason: e.reason })); else onError(e); } finally { setUploading(false); }
  };

  const save = async () => {
    if (!colorOk) { setErrors({ primaryColor: 'contrast' }); return; }
    if (!extColorOk) { setErrors({ externalPrimaryColor: 'contrast' }); return; }
    setBusy(true);
    const opt = (s: string) => s.trim() || null;
    try {
      await api.put('/adm/branding', { logoFileId: form.logoFileId, primaryColor: form.primaryColor.toUpperCase(), fontLatin: form.fontLatin, fontArabic: form.fontArabic,
        watermarkTextEn: opt(form.watermarkTextEn), watermarkTextAr: opt(form.watermarkTextAr), exportFooterEn: opt(form.exportFooterEn), exportFooterAr: opt(form.exportFooterAr),
        externalLogoFileId: form.externalLogoFileId, externalPrimaryColor: opt(form.externalPrimaryColor.toUpperCase()) }, etag(b.version));
      setErrors({});
      setLogoPreview(null);
      setExtPreview(null);
      toast.success(t('adm.br.saved'));
      await qc.invalidateQueries({ queryKey: ['adm', 'branding'] });
      await qc.invalidateQueries({ queryKey: [...BRANDING_QUERY_KEY] }); // the shell picks up the new look at once
    } catch (ex) { const fe = fieldErrorsOf(ex); if (fe) setErrors(fe); else onError(ex); } finally { setBusy(false); }
  };

  return (
    <Page title={t('nav.branding')} subtitle={t('adm.br.sub')} actions={<>
      <Button variant="ghost" disabled={!dirty || busy} onClick={() => { setForm(null); setLogoPreview(null); setExtPreview(null); void brand.refetch(); }}>{t('adm.discard')}</Button>
      <Button variant="primary" disabled={!dirty} loading={busy} onClick={() => void save()} data-testid="branding-save">{t('common.save')}</Button>
    </>}>
      <div className="grid xl:grid-cols-[1fr_420px] gap-4">
        <div className="flex flex-col gap-4 min-w-0">
          <Card>
            <CardHeader title={t('adm.br.logo')} subtitle={t('adm.br.logoSub')} icon={<ImageUp />} />
            <div className="card-b flex items-center gap-4 flex-wrap">
              <div className="w-40 h-20 rounded-xl border border-dashed border-[var(--border-strong)] grid place-items-center bg-[var(--surface-2)] overflow-hidden">
                {logo ? <img src={logo} alt={t('adm.br.logoAlt')} className="max-w-full max-h-full object-contain" /> : <span className="text-[12px] muted">{t('adm.br.noLogo')}</span>}
              </div>
              <div className="flex flex-col gap-2">
                <input ref={fileRef} type="file" accept="image/png,image/svg+xml" className="sr-only" aria-label={t('adm.br.upload')} data-testid="logo-file"
                  onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f); e.target.value = ''; }} />
                <div className="flex gap-2">
                  <Button icon={<ImageUp />} loading={uploading} onClick={() => fileRef.current?.click()}>{t('adm.br.upload')}</Button>
                  {form.logoFileId && <Button variant="ghost" icon={<Trash2 />} onClick={() => { setForm({ ...form, logoFileId: null }); setLogoPreview(null); }}>{t('adm.br.removeLogo')}</Button>}
                </div>
                <p className="help">{t('adm.br.logoRule')}</p>
                {b.logoStatus && b.logoStatus !== 'clean' && form.logoFileId === b.logoFileId && <p className="help">{t('adm.br.logoScanning')}</p>}
              </div>
              {rejected && <Callout icon={<ShieldAlert />} className="w-full"><span role="alert">{rejected}</span></Callout>}
            </div>
          </Card>

          <Card>
            <CardHeader title={t('adm.br.color')} subtitle={t('adm.br.colorSub')} icon={<Palette />} />
            <div className="card-b flex flex-col gap-4">
              <div role="radiogroup" aria-label={t('adm.br.palette')} className="flex flex-wrap gap-3" data-testid="swatches">
                {b.palette.map((hex) => {
                  const on = form.primaryColor.toUpperCase() === hex.toUpperCase();
                  return (
                    <button key={hex} type="button" role="radio" aria-checked={on} aria-label={t('adm.br.swatch', { hex })} onClick={() => { setForm({ ...form, primaryColor: hex }); setErrors({}); }}
                      className={cn('w-10 h-10 rounded-xl grid place-items-center outline-offset-2', on && 'outline outline-2 outline-[var(--text)]')} style={{ background: hex }}>
                      {on && <Check className="w-5 h-5 text-white" aria-hidden />}
                    </button>
                  );
                })}
              </div>
              <div className="grid sm:grid-cols-2 gap-4 items-start">
                <Field label={t('adm.br.custom')} help={t('adm.br.contrastIs', { ratio: ratio.toFixed(1) })} error={err(errors.primaryColor) ?? (!colorOk ? t('adm.err.contrast') : undefined)}>{(id, d) => (
                  <div className="flex gap-2 items-center">
                    <input type="color" aria-label={t('adm.br.picker')} className="w-10 h-10 rounded-lg border border-[var(--border)] bg-transparent" value={/^#[0-9a-fA-F]{6}$/.test(form.primaryColor) ? form.primaryColor : '#000000'}
                      onChange={(e) => setForm({ ...form, primaryColor: e.target.value.toUpperCase() })} />
                    <Input id={id} aria-describedby={d} dir="ltr" className="font-mono" maxLength={7} value={form.primaryColor} invalid={!colorOk} onChange={(e) => setForm({ ...form, primaryColor: e.target.value })} data-testid="color-input" />
                  </div>
                )}</Field>
                <div className="flex gap-2 items-center pt-6">
                  <span className="chip nodot" style={{ background: form.primaryColor, color: '#fff' }}>{t('adm.br.sample')}</span>
                  <span className="chip nodot" style={{ background: b.primaryColorDark, color: contrastOnWhite(b.primaryColorDark) >= 4.5 ? '#fff' : '#0B1220' }}>{t('adm.br.darkSample')}</span>
                </div>
              </div>
            </div>
          </Card>

          <Card>
            <CardHeader title={t('adm.br.fonts')} subtitle={t('adm.br.fontsSub')} icon={<FileText />} />
            <div className="card-b grid sm:grid-cols-2 gap-4">
              <Field label={t('adm.br.fontLatin')}>{(id) => <Select id={id} value={form.fontLatin} onChange={(e) => setForm({ ...form, fontLatin: e.target.value })} options={b.latinFonts.map((f) => ({ value: f, label: f }))} />}</Field>
              <Field label={t('adm.br.fontArabic')}>{(id) => <Select id={id} value={form.fontArabic} onChange={(e) => setForm({ ...form, fontArabic: e.target.value })} options={b.arabicFonts.map((f) => ({ value: f, label: f }))} />}</Field>
              <Field label={t('adm.br.wmEn')} optionalLabel={t('common.optional')} error={err(errors.watermarkTextEn)}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={form.watermarkTextEn} onChange={(e) => setForm({ ...form, watermarkTextEn: e.target.value })} />}</Field>
              <Field label={t('adm.br.wmAr')} optionalLabel={t('common.optional')} error={err(errors.watermarkTextAr)}>{(id, d) => <Input id={id} aria-describedby={d} dir="rtl" lang="ar" value={form.watermarkTextAr} onChange={(e) => setForm({ ...form, watermarkTextAr: e.target.value })} />}</Field>
              <Field label={t('adm.br.footerEn')} optionalLabel={t('common.optional')} error={err(errors.exportFooterEn)}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" value={form.exportFooterEn} onChange={(e) => setForm({ ...form, exportFooterEn: e.target.value })} />}</Field>
              <Field label={t('adm.br.footerAr')} optionalLabel={t('common.optional')} error={err(errors.exportFooterAr)}>{(id, d) => <Input id={id} aria-describedby={d} dir="rtl" lang="ar" value={form.exportFooterAr} onChange={(e) => setForm({ ...form, exportFooterAr: e.target.value })} />}</Field>
            </div>
          </Card>

          {/* G-M09-2: external people (auditors, contractors) can see the partner portal with its own logo and accent colour. */}
          <Card data-testid="external-branding">
            <CardHeader title={t('adm.br.ext')} subtitle={t('adm.br.extSub')} icon={<Globe />} />
            <div className="card-b flex flex-col gap-4">
              <div className="flex items-center gap-4 flex-wrap">
                <div className="w-40 h-20 rounded-xl border border-dashed border-[var(--border-strong)] grid place-items-center bg-[var(--surface-2)] overflow-hidden">
                  {extLogo ? <img src={extLogo} alt={t('adm.br.extLogoAlt')} className="max-w-full max-h-full object-contain" /> : <span className="text-[12px] muted text-center px-2">{t('adm.br.extSame')}</span>}
                </div>
                <div className="flex flex-col gap-2">
                  <input ref={extFileRef} type="file" accept="image/png,image/svg+xml" className="sr-only" aria-label={t('adm.br.extUpload')} data-testid="ext-logo-file"
                    onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f, true); e.target.value = ''; }} />
                  <div className="flex gap-2">
                    <Button icon={<ImageUp />} loading={uploading} onClick={() => extFileRef.current?.click()}>{t('adm.br.extUpload')}</Button>
                    {form.externalLogoFileId && <Button variant="ghost" icon={<Trash2 />} onClick={() => { setForm({ ...form, externalLogoFileId: null }); setExtPreview(null); }}>{t('adm.br.removeLogo')}</Button>}
                  </div>
                  {b.externalLogoStatus && b.externalLogoStatus !== 'clean' && form.externalLogoFileId === b.externalLogoFileId && <p className="help">{t('adm.br.logoScanning')}</p>}
                </div>
              </div>
              <div className="grid sm:grid-cols-2 gap-4 items-start">
                <Field label={t('adm.br.extColor')} optionalLabel={t('common.optional')} help={t('adm.br.extColorHelp')}
                  error={err(errors.externalPrimaryColor) ?? (!extColorOk ? t('adm.err.contrast') : undefined)}>{(id, d) => (
                  <div className="flex gap-2 items-center">
                    <input type="color" aria-label={t('adm.br.picker')} className="w-10 h-10 rounded-lg border border-[var(--border)] bg-transparent"
                      value={/^#[0-9a-fA-F]{6}$/.test(form.externalPrimaryColor) ? form.externalPrimaryColor : form.primaryColor}
                      onChange={(e) => setForm({ ...form, externalPrimaryColor: e.target.value.toUpperCase() })} />
                    <Input id={id} aria-describedby={d} dir="ltr" className="font-mono" maxLength={7} value={form.externalPrimaryColor} placeholder={form.primaryColor} invalid={!extColorOk}
                      onChange={(e) => setForm({ ...form, externalPrimaryColor: e.target.value })} data-testid="ext-color-input" />
                    {form.externalPrimaryColor && <Button variant="ghost" size="sm" onClick={() => setForm({ ...form, externalPrimaryColor: '' })}>{t('adm.br.extReset')}</Button>}
                  </div>
                )}</Field>
                <div className="flex gap-2 items-center pt-6">
                  <span className="chip nodot" style={{ background: form.externalPrimaryColor && extColorOk ? form.externalPrimaryColor : form.primaryColor, color: '#fff' }}>{t('adm.br.sample')}</span>
                </div>
              </div>
            </div>
          </Card>
        </div>

        <div className="flex flex-col gap-4">
          <Card data-testid="app-preview">
            <CardHeader title={t('adm.br.appPreview')} subtitle={b.subdomain} />
            <div className="card-b">
              <div className="rounded-xl border border-[var(--border)] overflow-hidden" aria-hidden>
                <div className="h-10 flex items-center gap-2 px-3" style={{ background: form.primaryColor }}>
                  {logo ? <img src={logo} alt="" className="h-6 max-w-24 object-contain bg-white rounded px-1" /> : <span className="w-6 h-6 rounded bg-white/30" />}
                  <span className="text-white text-[12px] font-semibold" style={{ fontFamily: form.fontLatin }}>{t('adm.br.sampleApp')}</span>
                </div>
                <div className="p-4 bg-[var(--surface)]">
                  <div className="font-bold text-[14px]" style={{ fontFamily: form.fontLatin }}>{t('adm.br.sampleDoc', { lng: 'en' })}</div>
                  <div className="font-bold text-[14px] mt-1" dir="rtl" lang="ar" style={{ fontFamily: form.fontArabic }}>{t('adm.br.sampleDoc', { lng: 'ar' })}</div>
                  <span className="inline-flex mt-3 h-8 px-3 items-center rounded-full text-white text-[12px] font-semibold" style={{ background: form.primaryColor }}>{t('adm.br.sampleBtn')}</span>
                </div>
              </div>
            </div>
          </Card>
          <Card data-testid="pdf-preview">
            <CardHeader title={t('adm.br.pdfPreview')} subtitle={t('adm.br.pdfPreviewSub')} />
            <div className="card-b">
              <div className="relative aspect-[1/1.3] rounded-lg border border-[var(--border)] bg-white text-[#001E2B] p-5 overflow-hidden" aria-hidden>
                <div className="flex items-center justify-between border-b pb-2" style={{ borderColor: form.primaryColor }}>
                  {logo ? <img src={logo} alt="" className="h-6 max-w-24 object-contain" /> : <span className="w-16 h-4 rounded bg-[#E8EDEB]" />}
                  <span className="text-[10px] font-mono" dir="ltr">{t('adm.br.sampleId')}</span>
                </div>
                <div className="mt-3 font-bold text-[12px]" style={{ fontFamily: form.fontLatin, color: form.primaryColor }}>{t('adm.br.sampleDoc')}</div>
                {[90, 75, 82, 60, 88, 70].map((w, i) => <div key={i} className="h-1.5 rounded bg-[#E8EDEB] mt-2" style={{ width: `${w}%` }} />)}
                {(form.watermarkTextEn || form.watermarkTextAr) && (
                  <svg className="absolute inset-0 w-full h-full pointer-events-none" aria-hidden="true" focusable="false">
                    <g className="-rotate-[30deg] origin-center" opacity={0.1} fontSize={22} fontWeight={700} textAnchor="middle" fill="currentColor">
                      {[form.watermarkTextEn, form.watermarkTextAr].filter(Boolean).map((line, i, all) => <text key={i} x="50%" y="50%" dy={`${(i - (all.length - 1) / 2) * 1.2 + 0.35}em`}>{line}</text>)}
                    </g>
                  </svg>
                )}
                <div className="absolute bottom-3 inset-x-5 flex justify-between text-[8.5px] text-[#5C6C75] border-t border-[#E8EDEB] pt-1">
                  <span>{form.exportFooterEn}</span><span dir="rtl">{form.exportFooterAr}</span>
                </div>
              </div>
            </div>
          </Card>
        </div>
      </div>
    </Page>
  );
}
