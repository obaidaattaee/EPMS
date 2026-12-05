import { useRef, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, Building2, CheckCircle2, Download, FileSpreadsheet, FileUp, FolderTree, History, MapPin, ShieldAlert, Upload, Users, UsersRound, Briefcase } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, CardHeader, Chip, ProgressBar, ScreenState, Select, Stepper, TableSkeleton, cn, type ChipTone } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../components';
import { download, FileRejectedError, uploadScanned } from '../lib';
import type { ImporterInfo, ImportJob, RowError } from '../types';

/** Importers with their own richer wizard (role rules for people). */
const DEDICATED: Record<string, string> = { 'iam.users': 'user-import' };
const ICON: Record<string, typeof Users> = { 'iam.users': Users, 'adm.org_units': Building2, 'adm.locations': MapPin, 'adm.job_titles': Briefcase, 'adm.groups': UsersRound, 'adm.taxonomy': FolderTree };
const STATUS_TONE: Record<string, ChipTone> = { done: 'green', failed: 'red', cancelled: 'slate', committing: 'sky', dry_run_done: 'amber', uploaded: 'grey' };
const DOT = { green: 'bg-[var(--success)]', sky: 'bg-[var(--info)]', slate: 'bg-[var(--text-2)]', red: 'bg-[var(--danger)]' } as const;
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

export function ImportCenterPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const onError = useApiErrorToast();
  const importers = useApiQuery<ImporterInfo[]>(['kernel', 'importers'], '/kernel/importers', { staleTime: 600_000 });
  const history = useApiQuery<ImportJob[]>(['kernel', 'imports', 'history'], '/kernel/imports');
  const [active, setActive] = useState<ImporterInfo | null>(null);
  const label = (key: string) => { const i = importers.data?.find((x) => x.key === key); return i ? L(i.labelEn, i.labelAr) : key; };

  if (active) return <ImportWizard importer={active} onBack={() => setActive(null)} />;

  return (
    <Page title={t('nav.import-center')} subtitle={t('adm.imp.sub')}>
      {importers.isPending ? <Card><TableSkeleton rows={3} cols={3} /></Card> : importers.error ? <Card><ScreenState kind="error" traceId={importers.error.traceId} onRetry={() => void importers.refetch()} /></Card> : importers.data!.length === 0 ? (
        <Card><ScreenState kind="empty" title={t('adm.imp.none')} description={t('adm.imp.noneD')} /></Card>
      ) : (
        <div className="grid sm:grid-cols-2 xl:grid-cols-3 gap-4" data-testid="importers">
          {importers.data!.map((imp) => {
            const Icon = ICON[imp.key] ?? FileSpreadsheet;
            const dedicated = DEDICATED[imp.key];
            return (
              <Card key={imp.key} className="flex flex-col" data-importer={imp.key}>
                <div className="card-b flex-1">
                  <div className="flex items-center gap-3">
                    <span className="tile t-navy" aria-hidden><Icon className="ic" /></span>
                    <div className="min-w-0"><h3 className="font-semibold">{L(imp.labelEn, imp.labelAr)}</h3><p className="text-[12px] muted">{t('adm.imp.fields', { count: imp.fields.length })}</p></div>
                  </div>
                  <p className="text-[12.5px] text-2 mt-3">{t('adm.imp.columns', { list: fmt.list(imp.fields.slice(0, 5).map((f) => L(f.labelEn, f.labelAr))) + (imp.fields.length > 5 ? '…' : '') })}</p>
                </div>
                <div className="px-4 pb-4 flex gap-2 flex-wrap">
                  {dedicated
                    ? <Link to="/$page" params={{ page: dedicated }} className="btn btn-primary btn-sm"><Upload className="ic" aria-hidden />{t('adm.imp.start')}</Link>
                    : <Button size="sm" variant="primary" icon={<Upload />} onClick={() => setActive(imp)} data-testid={`start-${imp.key}`}>{t('adm.imp.start')}</Button>}
                  <Button size="sm" variant="ghost" icon={<Download />} onClick={() => void download(`/kernel/importers/${imp.key}/template`, `${imp.key}-template.xlsx`).catch(onError)}
                    aria-label={t('adm.imp.templateFor', { name: L(imp.labelEn, imp.labelAr) })}>{t('uimp.template')}</Button>
                </div>
              </Card>
            );
          })}
        </div>
      )}

      <Card className="mt-4">
        <CardHeader title={t('adm.imp.history')} subtitle={t('adm.imp.historySub')} icon={<History />} count={history.data?.length} />
        {history.isPending ? <TableSkeleton rows={4} cols={5} /> : history.error ? <ScreenState kind="error" traceId={history.error.traceId} onRetry={() => void history.refetch()} /> : history.data!.length === 0 ? (
          <ScreenState kind="empty" title={t('adm.imp.noHistory')} />
        ) : (
          <div className="tbl-wrap">
            <table className="tbl" data-testid="import-history">
              <caption className="sr-only">{t('adm.imp.history')}</caption>
              <thead><tr><th>{t('adm.imp.when')}</th><th>{t('adm.imp.what')}</th><th>{t('adm.imp.status')}</th><th>{t('adm.imp.result')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
              <tbody>
                {history.data!.map((j) => (
                  <tr key={j.id}>
                    <td>{fmt.dateTime(j.startedAt)}</td>
                    <td className="strong">{label(j.importerKey)}</td>
                    <td><Chip tone={STATUS_TONE[j.status] ?? 'grey'}>{t(`adm.imp.st.${j.status}`, { defaultValue: j.status })}</Chip></td>
                    <td className="text-[12.5px]">{j.counts ? t('adm.imp.counts', { create: j.counts.create, update: j.counts.update, error: j.counts.error }) : '—'}</td>
                    <td className="text-end">{j.counts && j.counts.error > 0 && (
                      <Button size="sm" variant="ghost" icon={<Download />} onClick={() => void download(`/kernel/imports/${j.id}/errors.xlsx`, 'import-errors.xlsx').catch(onError)}>{t('uimp.dry.errorFile')}</Button>
                    )}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </Page>
  );
}

/** Upload → map columns → dry run → import, for any importer without its own wizard (SDC-24). */
function ImportWizard({ importer, onBack }: { importer: ImporterInfo; onBack: () => void }) {
  const { t, i18n } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const inputRef = useRef<HTMLInputElement>(null);
  const [step, setStep] = useState(0);
  const [fileName, setFileName] = useState<string | null>(null);
  const [uploading, setUploading] = useState(false);
  const [rejected, setRejected] = useState<string | null>(null);
  const [job, setJob] = useState<ImportJob | null>(null);
  const [mapping, setMapping] = useState<Record<string, string | null>>({});
  const [errors, setErrors] = useState<RowError[]>([]);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<{ done: number; total: number } | null>(null);
  const [result, setResult] = useState<'done' | 'failed' | null>(null);
  const name = L(importer.labelEn, importer.labelAr);
  const missing = importer.fields.filter((f) => f.required && !mapping[f.key]);
  const steps = [t('adm.imp.s1'), t('adm.imp.s2'), t('adm.imp.s3'), t('adm.imp.s4')];

  const upload = async (file: File) => {
    setUploading(true); setRejected(null); setJob(null); setFileName(file.name);
    try {
      const fileId = await uploadScanned(file, 'kernel');
      const j = await api.post<ImportJob>('/kernel/imports', { importerKey: importer.key, fileId });
      setJob(j);
      setMapping(j.mapping ?? {});
    } catch (e) {
      if (e instanceof FileRejectedError) setRejected(e.reason); else onError(e);
      setFileName(null);
    } finally { setUploading(false); }
  };

  const dryRun = async () => {
    if (!job) return;
    setBusy(true);
    try {
      await api.put(`/kernel/imports/${job.id}/mapping`, mapping);
      const j = await api.post<ImportJob>(`/kernel/imports/${job.id}/dry-run`);
      setJob(j);
      setErrors(j.counts?.error ? await api.get<RowError[]>(`/kernel/imports/${job.id}/errors`) : []);
      setStep(2);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  const commit = async () => {
    if (!job?.counts) return;
    setBusy(true);
    const total = job.counts.create + job.counts.update + job.counts.unchanged;
    setProgress({ done: 0, total });
    try {
      await api.post(`/kernel/imports/${job.id}/commit`);
      let misses = 0;
      for (let i = 0; i < 600; i++) {
        let j: ImportJob;
        try { j = await api.get<ImportJob>(`/kernel/imports/${job.id}`); misses = 0; } catch (e) {
          if (++misses > 10) throw e;
          await sleep(2000);
          continue;
        }
        setJob(j);
        setProgress({ done: j.committedRows, total });
        if (j.status === 'done' || j.status === 'failed' || j.status === 'cancelled') { setResult(j.status === 'done' ? 'done' : 'failed'); break; }
        await sleep(1000);
      }
      await qc.invalidateQueries({ queryKey: ['adm'] });
      await qc.invalidateQueries({ queryKey: ['kernel', 'imports'] });
    } catch (e) { onError(e); setResult('failed'); } finally { setBusy(false); }
  };

  const facts = Object.entries(job?.counts?.facts ?? {});

  return (
    <Page title={t('adm.imp.wizardT', { name })} subtitle={t('adm.imp.wizardSub')} actions={<Button variant="ghost" icon={<ArrowLeft className="flip-rtl" />} onClick={onBack}>{t('adm.imp.back')}</Button>}>
      <Card className="max-w-[1100px]">
        <div className="p-4 border-b border-[var(--border)]"><Stepper steps={steps} current={step} label={t('uimp.steps')} /></div>
        <div className="p-6" data-testid={`imp-step-${step}`}>
          {step === 0 && (
            <div className="flex flex-col gap-4">
              <div className="border-2 border-dashed border-[var(--border-strong)] rounded-xl p-10 text-center">
                <FileUp className="mx-auto c-brand w-8 h-8" aria-hidden />
                <div className="font-semibold mt-2">{t('uimp.choose')}</div>
                <div className="text-[12.5px] muted">{t('uimp.drop')}</div>
                <input ref={inputRef} type="file" accept=".xlsx,.csv" className="sr-only" aria-label={t('uimp.choose')} data-testid="imp-file"
                  onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f); e.target.value = ''; }} />
                <div className="flex justify-center gap-2 mt-4 flex-wrap">
                  <Button variant="primary" icon={<FileUp />} loading={uploading} onClick={() => inputRef.current?.click()}>{t('uimp.choose')}</Button>
                  <Button variant="ghost" icon={<Download />} onClick={() => void download(`/kernel/importers/${importer.key}/template`, `${importer.key}-template.xlsx`).catch(onError)}>{t('uimp.template')}</Button>
                </div>
              </div>
              {uploading && <p className="muted text-[13px]" role="status">{t('uimp.uploading')}</p>}
              {job && fileName && <Callout icon={<CheckCircle2 />}><span data-testid="imp-ready">{t('uimp.fileReady', { name: fileName })}</span></Callout>}
              {rejected && <Callout icon={<ShieldAlert />}><span role="alert">{t('uimp.fileRejected', { reason: rejected })}</span></Callout>}
            </div>
          )}

          {step === 1 && (
            <div className="flex flex-col gap-4">
              <div className="tbl-wrap">
                <table className="tbl">
                  <caption className="sr-only">{t('adm.imp.s2')}</caption>
                  <thead><tr><th>{t('uimp.map.field')}</th><th>{t('uimp.map.col')}</th></tr></thead>
                  <tbody>
                    {importer.fields.map((f) => (
                      <tr key={f.key}>
                        <td className="strong">{L(f.labelEn, f.labelAr)}{f.required && <span className="req" aria-hidden>{' *'}</span>}</td>
                        <td><Select aria-label={L(f.labelEn, f.labelAr)} value={mapping[f.key] ?? ''} onChange={(e) => setMapping({ ...mapping, [f.key]: e.target.value || null })}
                          options={[{ value: '', label: t('uimp.map.ignore') }, ...(job?.columns ?? []).map((c) => ({ value: c, label: c }))]} /></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              {missing.length > 0 && <Callout icon={<ShieldAlert />}><span role="alert">{t('uimp.map.required', { fields: new Intl.ListFormat(i18n.language).format(missing.map((f) => L(f.labelEn, f.labelAr))) })}</span></Callout>}
            </div>
          )}

          {step === 2 && job?.counts && (
            <div className="flex flex-col gap-4">
              <div className="grid grid-cols-2 md:grid-cols-4 gap-3" data-testid="imp-counts">
                {([['create', 'green'], ['update', 'sky'], ['unchanged', 'slate'], ['error', 'red']] as const).map(([k, tone]) => (
                  <div key={k} className="card card-b !p-4">
                    <div className="text-[12.5px] muted">{t(k === 'error' ? 'uimp.dry.errors' : `uimp.dry.${k}`)}</div>
                    <div className="flex items-center gap-2 mt-1"><span className={cn('w-2.5 h-2.5 rounded-full', DOT[tone])} aria-hidden /><span className="text-[24px] font-bold">{job.counts![k]}</span></div>
                  </div>
                ))}
              </div>
              {facts.length > 0 && (
                <ul className="flex flex-wrap gap-2" data-testid="imp-facts">
                  {facts.map(([k, v]) => <li key={k} className="tag">{t(`adm.imp.fact.${k}`, { v, defaultValue: `${k}: ${v}` })}</li>)}
                </ul>
              )}
              {errors.length === 0 ? <Callout icon={<CheckCircle2 />}>{t('uimp.dry.clean')}</Callout> : (
                <>
                  <div className="flex justify-between items-center gap-2 flex-wrap">
                    <p className="text-[13px] text-2">{t('adm.imp.errorsNote')}</p>
                    <Button size="sm" icon={<Download />} onClick={() => void download(`/kernel/imports/${job.id}/errors.xlsx`, 'import-errors.xlsx').catch(onError)}>{t('uimp.dry.errorFile')}</Button>
                  </div>
                  <div className="tbl-wrap max-h-[360px] overflow-y-auto">
                    <table className="tbl" data-testid="imp-errors">
                      <caption className="sr-only">{t('uimp.dry.errors')}</caption>
                      <thead><tr><th>{t('uimp.dry.row')}</th><th>{t('uimp.dry.column')}</th><th>{t('uimp.dry.message')}</th></tr></thead>
                      <tbody>{errors.slice(0, 200).map((e, i) => <tr key={i}><td>{e.rowNo}</td><td>{e.column ?? ''}</td><td className="!whitespace-normal">{e.message}</td></tr>)}</tbody>
                    </table>
                  </div>
                </>
              )}
            </div>
          )}

          {step === 3 && job?.counts && (
            <div className="flex flex-col gap-4 max-w-xl">
              {!result && <p>{t('uimp.confirm.summary', { create: job.counts.create, update: job.counts.update, unchanged: job.counts.unchanged })}</p>}
              {!result && job.counts.error > 0 && <Callout icon={<ShieldAlert />}>{t('adm.imp.skipErrors', { count: job.counts.error })}</Callout>}
              {progress && !result && (
                <div role="status">
                  <ProgressBar value={progress.total ? Math.round((100 * progress.done) / progress.total) : 0} label={t('uimp.progress', progress)} />
                  <p className="muted text-[13px] mt-2">{t('uimp.progress', progress)}</p>
                </div>
              )}
              {result === 'done' && (
                <ScreenState kind="success" title={t('uimp.done', { created: job.counts.create, updated: job.counts.update, unchanged: job.counts.unchanged })}
                  action={<Button variant="primary" onClick={onBack}>{t('adm.imp.back')}</Button>} />
              )}
              {result === 'failed' && <Callout icon={<ShieldAlert />}><span role="alert">{t('uimp.failed')}</span></Callout>}
            </div>
          )}
        </div>
        {!result && (
          <div className="modal-f !rounded-none border-t border-[var(--border)]">
            {step > 0 && <Button variant="ghost" disabled={busy} onClick={() => setStep(step - 1)}>{t('uimp.prev')}</Button>}
            {step === 0 && <Button variant="primary" disabled={!job} onClick={() => setStep(1)} data-testid="imp-next">{t('uimp.next')}</Button>}
            {step === 1 && <Button variant="primary" disabled={missing.length > 0} loading={busy} onClick={() => void dryRun()} data-testid="imp-next">{t('adm.imp.check')}</Button>}
            {step === 2 && <Button variant="primary" disabled={!job?.counts || job.counts.create + job.counts.update === 0} onClick={() => setStep(3)} data-testid="imp-next">{t('uimp.next')}</Button>}
            {step === 3 && <Button variant="primary" loading={busy} disabled={!!progress} onClick={() => void commit()} data-testid="imp-commit">{t('uimp.importBtn')}</Button>}
          </div>
        )}
      </Card>
    </Page>
  );
}
