import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowRight, Check, Download, FileJson, FileSpreadsheet, Upload } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Chip, Field, Input, RadioCards, ScreenState, Select, Stepper, toast } from '@epms/ui';
import { download, uploadScanned } from '../../adm/lib';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useNum } from '../../pub/lib';
import { CMP_KEY } from '../lib';
import type { FrameworkList, ImportFormat, ImportJob, ImportMode } from '../types';

type ImportSearch = { target?: string; mode?: string };
const FIELDS = ['code', 'domain', 'domain_ar', 'title_en', 'title_ar', 'text_en', 'text_ar'] as const;
const REQUIRED = new Set(['code', 'domain']);
const ROW_TONE: Record<string, 'green' | 'amber' | 'grey' | 'red'> = { ok: 'green', update: 'amber', no_arabic: 'grey', error: 'red' };
const ACCEPT: Record<ImportFormat, string> = { xlsx: '.xlsx', csv: '.csv,text/csv', oscal: '.json,.xml,application/json,application/xml,text/xml' };

/**
 * Framework import wizard (M15 §7.1, CMP-02/04): upload (template XLSX, CSV or OSCAL) → map columns → validate & preview → done.
 * A new framework, more controls into an existing one, or a new version of one (with the change log and impacted documents).
 */
export function FrameworkImportPage() {
  const { t } = useTranslation();
  const bi = useBilingual();
  const num = useNum();
  const qc = useQueryClient();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const search = useSearch({ strict: false }) as ImportSearch;
  const frameworks = useApiQuery<FrameworkList>([...CMP_KEY, 'frameworks'], '/frameworks');
  const [fmt, setFmt] = useState<ImportFormat>('xlsx');
  const [mode, setMode] = useState<ImportMode>(search.mode === 'update' || search.mode === 'version' ? search.mode : 'new');
  const [target, setTarget] = useState(search.target ?? '');
  const [job, setJob] = useState<ImportJob | null>(null);
  const [map, setMap] = useState<Record<string, string>>({});
  const [meta, setMeta] = useState({ nameEn: '', nameAr: '', version: '', authorityEn: '' });
  const [busy, setBusy] = useState(false);
  const [step, setStep] = useState(0);
  const fileRef = useRef<HTMLInputElement>(null);

  useEffect(() => { if (!target && mode !== 'new' && frameworks.data?.items[0]) setTarget(frameworks.data.items[0].id); }, [frameworks.data, mode, target]);

  const run = async (work: () => Promise<void>) => { setBusy(true); try { await work(); } catch (e) { onError(e); } finally { setBusy(false); } };

  const onFile = (file: File) => run(async () => {
    const fileId = await uploadScanned(file, 'cmp');
    const j = await api.post<ImportJob>('/frameworks/imports', { fileId, format: fmt, mode, targetFrameworkId: mode === 'new' ? null : target || null });
    setJob(j);
    setMap(Object.fromEntries(FIELDS.map((f) => [f, j.columnMap?.[f] ?? j.suggested?.[f] ?? ''])));
    setMeta((m) => ({ ...m, nameEn: j.suggestedName ?? m.nameEn, version: j.suggestedVersion ?? m.version }));
    if (j.format === 'oscal') {
      const v = await api.post<ImportJob>(`/frameworks/imports/${j.id}/validate`);
      setJob(v);
      setStep(2);
    } else setStep(1);
  });

  const validate = () => run(async () => {
    if (!job) return;
    await api.put(`/frameworks/imports/${job.id}/columns`, Object.fromEntries(FIELDS.map((f) => [f, map[f] || null])));
    setJob(await api.post<ImportJob>(`/frameworks/imports/${job.id}/validate`));
    setStep(2);
  });

  const save = () => run(async () => {
    if (!job) return;
    const j = await api.post<ImportJob>(`/frameworks/imports/${job.id}/save`, {
      nameEn: meta.nameEn.trim() || null, nameAr: meta.nameAr.trim() || null, version: meta.version.trim() || null, authorityEn: meta.authorityEn.trim() || null,
    });
    setJob(j);
    await qc.invalidateQueries({ queryKey: CMP_KEY });
    toast.success(t('cmp.imp.saved'));
    setStep(3);
  });

  const report = job?.report;
  const missingRequired = FIELDS.some((f) => REQUIRED.has(f) && !map[f]) || (!map.title_en && !map.title_ar);
  const needsMeta = job && job.mode !== 'update' && (!meta.version.trim() || (job.mode === 'new' && !meta.nameEn.trim() && !meta.nameAr.trim()));
  const steps = [t('cmp.imp.s1'), t('cmp.imp.s2'), t('cmp.imp.s3'), t('cmp.imp.s4')];

  return (
    <div className="page max-w-[1100px]" data-testid="cmp-import-page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.framework-import')}</h2><p className="page-sub">{t('cmp.imp.sub')}</p></div></div>
      <section className="card">
        <div className="px-5 pt-5"><Stepper steps={steps} current={step} label={t('cmp.imp.steps')} /></div>

        {step === 0 && (
          <div className="card-b !p-6 flex flex-col gap-5" data-testid="cmp-imp-upload">
            <RadioCards name="mode" label={t('cmp.imp.mode')} value={mode} onChange={(v) => setMode(v as ImportMode)} columns={3}
              options={(['new', 'update', 'version'] as const).map((m) => ({ value: m, title: t(`cmp.imp.mode.${m}`), description: t(`cmp.imp.mode.${m}D`) }))} />
            {mode !== 'new' && (
              <Field label={t('cmp.imp.target')} required>
                {(id) => <Select id={id} value={target} onChange={(e) => setTarget(e.target.value)} data-testid="cmp-imp-target"
                  options={(frameworks.data?.items ?? []).map((f) => ({ value: f.id, label: `${bi(f.nameEn, f.nameAr)} · ${t('cmp.vLabel', { v: f.version })}` }))} />}
              </Field>
            )}
            <RadioCards name="format" label={t('cmp.imp.format')} value={fmt} onChange={(v) => setFmt(v as ImportFormat)} columns={3}
              options={(['xlsx', 'csv', 'oscal'] as const).map((f) => ({
                value: f, title: f.toUpperCase(), description: t(`cmp.imp.f.${f}`),
                icon: f === 'oscal' ? <FileJson className="ic c-brand" aria-hidden /> : <FileSpreadsheet className="ic c-brand" aria-hidden />,
              }))} />
            <div className="border-2 border-dashed border-[var(--border-strong)] rounded-2xl p-8 text-center"
              onDragOver={(e) => e.preventDefault()} onDrop={(e) => { e.preventDefault(); const f = e.dataTransfer.files[0]; if (f) void onFile(f); }}>
              <Upload className="ic mx-auto c-brand" style={{ width: 28, height: 28 }} aria-hidden />
              <div className="font-semibold mt-2">{t('cmp.imp.drop')}</div>
              <div className="text-[12.5px] muted mt-1">{t('cmp.imp.dropD')}</div>
              <input ref={fileRef} type="file" className="sr-only" accept={ACCEPT[fmt]} aria-label={t('cmp.imp.choose')} data-testid="cmp-imp-file"
                onChange={(e) => { const f = e.target.files?.[0]; if (f) void onFile(f); e.target.value = ''; }} />
              <div className="flex flex-wrap justify-center gap-2 mt-4">
                <Button variant="primary" size="sm" loading={busy} disabled={mode !== 'new' && !target} onClick={() => fileRef.current?.click()}>{t('cmp.imp.choose')}</Button>
                {fmt !== 'oscal' && (['en', 'ar'] as const).map((l) => (
                  <Button key={l} variant="ghost" size="sm" icon={<Download />} data-testid={`cmp-imp-template-${l}`}
                    onClick={() => void download(`/frameworks/import-template.xlsx?lang=${l}`, `framework-template-${l}.xlsx`).catch(onError)}>{t(`cmp.imp.template.${l}`)}</Button>
                ))}
              </div>
            </div>
          </div>
        )}

        {step === 1 && job && (
          <div className="card-b !p-6" data-testid="cmp-imp-map">
            <p className="text-[13px] muted mb-1">{t('cmp.imp.mapD')}</p>
            <p className="text-[12.5px] mb-4"><span className="tag" dir="ltr">{job.fileName}</span> <span className="muted">· {t('cmp.imp.rows', { count: job.rows })}</span></p>
            <div className="grid gap-2">
              {FIELDS.map((f) => (
                <div key={f} className="grid grid-cols-[1fr_auto_1fr] items-center gap-3">
                  <Select aria-label={t(`cmp.imp.fd.${f}`)} value={map[f] ?? ''} onChange={(e) => setMap((m) => ({ ...m, [f]: e.target.value }))} data-testid={`cmp-imp-col-${f}`}
                    options={[{ value: '', label: t('cmp.imp.skip') }, ...job.headers.map((h) => ({ value: h, label: h }))]} />
                  <ArrowRight className="ic muted flip-rtl" aria-hidden />
                  <div className="text-[13px] font-semibold">{t(`cmp.imp.fd.${f}`)}{REQUIRED.has(f) && <span className="req"> *</span>}</div>
                </div>
              ))}
            </div>
            {missingRequired && <p className="help c-danger mt-3" role="alert">{t('cmp.imp.needCols')}</p>}
          </div>
        )}

        {step === 2 && job && report && (
          <div className="card-b !p-6" data-testid="cmp-imp-validate">
            <div className="grid sm:grid-cols-3 gap-3">
              <div className="p-4 rounded-2xl bg-[var(--success-soft)]"><div className="text-[26px] font-bold c-success num" data-testid="cmp-imp-valid">{num(report.valid)}</div><div className="text-[12.5px]">{t('cmp.imp.valid')}</div></div>
              <div className="p-4 rounded-2xl bg-[var(--warning-soft)]"><div className="text-[26px] font-bold c-warning num" data-testid="cmp-imp-dupes">{num(report.duplicates)}</div><div className="text-[12.5px]">{t('cmp.imp.dupes')}</div></div>
              <div className="p-4 rounded-2xl bg-[var(--warning-soft)]"><div className="text-[26px] font-bold c-warning num" data-testid="cmp-imp-noar">{num(report.missingArabic)}</div><div className="text-[12.5px]">{t('cmp.imp.noAr')}</div></div>
            </div>
            {report.errors > 0 && <Callout className="mt-4 text-[13px]"><span className="c-danger font-semibold" data-testid="cmp-imp-errors">{t('cmp.imp.errors', { count: report.errors })}</span></Callout>}
            {job.changes && <Callout className="mt-4 text-[13px]"><span data-testid="cmp-imp-changes">{t('cmp.imp.changes', { from: job.changes.fromVersion ?? '—', a: job.changes.added, c: job.changes.changed, r: job.changes.removed })}</span></Callout>}
            {report.issues.some((i) => i.blocking) && (
              <ul className="mt-4 text-[12.5px] flex flex-col gap-1" data-testid="cmp-imp-issues">
                {report.issues.filter((i) => i.blocking).slice(0, 20).map((i) => <li key={`${i.rowNo}-${i.code}`}><span className="num">{t('cmp.imp.row', { n: i.rowNo })}</span>: {t(`cmp.imp.err.${i.code}`)}</li>)}
              </ul>
            )}
            <div className="tbl-wrap mt-4 border border-[var(--border)] rounded-xl"><table className="tbl">
              <thead><tr><th>{t('cmp.code')}</th><th>{t('cmp.domain')}</th><th>{t('cmp.imp.titleEn')}</th><th>{t('cmp.imp.titleAr')}</th><th><span className="sr-only">{t('cmp.imp.rowStatus')}</span></th></tr></thead>
              <tbody>{report.preview.map((r) => (
                <tr key={r.rowNo} data-testid="cmp-imp-row">
                  <td><span className="id">{r.code ?? '—'}</span></td><td>{r.domain}</td>
                  <td className="max-w-[220px] truncate" dir="auto">{r.titleEn}</td><td className="max-w-[220px] truncate" dir="rtl">{r.titleAr}</td>
                  <td><Chip tone={ROW_TONE[r.status] ?? 'grey'} data-status={r.status}>{t(`cmp.imp.rs.${r.status}`)}</Chip></td>
                </tr>
              ))}</tbody>
            </table></div>
            {job.mode !== 'update' && report.canSave && (
              <div className="grid sm:grid-cols-2 gap-4 mt-5" data-testid="cmp-imp-meta">
                {job.mode === 'new' && <Field label={t('cmp.f.nameEn')} required>{(id) => <Input id={id} dir="ltr" value={meta.nameEn} onChange={(e) => setMeta((m) => ({ ...m, nameEn: e.target.value }))} data-testid="cmp-imp-name" />}</Field>}
                {job.mode === 'new' && <Field label={t('cmp.f.nameAr')}>{(id) => <Input id={id} dir="rtl" value={meta.nameAr} onChange={(e) => setMeta((m) => ({ ...m, nameAr: e.target.value }))} />}</Field>}
                {job.mode === 'new' && <Field label={t('cmp.f.authority')}>{(id) => <Input id={id} value={meta.authorityEn} onChange={(e) => setMeta((m) => ({ ...m, authorityEn: e.target.value }))} />}</Field>}
                <Field label={t('cmp.f.version')} required>{(id) => <Input id={id} dir="ltr" value={meta.version} onChange={(e) => setMeta((m) => ({ ...m, version: e.target.value }))} data-testid="cmp-imp-version" />}</Field>
              </div>
            )}
          </div>
        )}

        {step === 3 && job && (
          <div className="card-b !p-10 text-center" data-testid="cmp-imp-done">
            <span className="tile lg t-green mx-auto"><Check className="ic" aria-hidden /></span>
            <h3 className="text-[22px] font-bold mt-3">{t('cmp.imp.done')}</h3>
            <p className="muted mt-1">{t('cmp.imp.doneD', { c: num(job.savedControls ?? 0), d: num(job.savedDomains ?? 0) })}</p>
            <div className="flex justify-center gap-2 mt-5">
              {job.resultFrameworkId && <Link to="/frameworks/$id" params={{ id: job.resultFrameworkId }} className="btn btn-primary" data-testid="cmp-imp-open">{t('cmp.fw.open')}</Link>}
              <Link to="/$page" params={{ page: 'coverage' }} className="btn btn-secondary">{t('nav.coverage')}</Link>
            </div>
          </div>
        )}

        {step < 3 && (
          <div className="sticky-bar">
            <Button variant="ghost" onClick={() => (step > 0 ? setStep(step === 2 && job?.format === 'oscal' ? 0 : step - 1) : void navigate({ to: '/$page', params: { page: 'frameworks' } }))}>{step > 0 ? t('cmp.back') : t('common.cancel')}</Button>
            {step === 1 && <Button variant="primary" loading={busy} disabled={missingRequired} onClick={() => void validate()} data-testid="cmp-imp-next">{t('common.next')}</Button>}
            {step === 2 && <Button variant="primary" loading={busy} disabled={!report?.canSave || !!needsMeta} onClick={() => void save()} data-testid="cmp-imp-save">{t('cmp.imp.save')}</Button>}
          </div>
        )}
      </section>
      {step === 0 && frameworks.error && <ScreenState kind="error" traceId={frameworks.error.traceId} onRetry={() => void frameworks.refetch()} />}
    </div>
  );
}
