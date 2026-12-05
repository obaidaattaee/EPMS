import { useRef, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ArrowLeft, CheckCircle2, Cloud, Download, FileSpreadsheet, FileUp, KeyRound, Network, ShieldAlert } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, headersFor, request, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, ProgressBar, ScreenState, Select, Stepper, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast, useBilingual } from '../lib';

const IMPORTER = 'iam.users';
const SOURCES = [
  { key: 'file', icon: FileSpreadsheet, live: true },
  { key: 'ldap', icon: Network, live: false },
  { key: 'entra', icon: Cloud, live: false },
  { key: 'okta', icon: KeyRound, live: false },
  { key: 'google', icon: Cloud, live: false },
] as const;

interface ImportField { key: string; labelEn: string; labelAr: string; required: boolean }
interface ImporterInfo { key: string; labelEn: string; labelAr: string; fields: ImportField[] }
interface ImportCounts { create: number; update: number; unchanged: number; error: number }
interface ImportJob { id: string; status: string; mapping: Record<string, string | null> | null; counts: ImportCounts | null; committedRows: number; columns: string[] }
interface RowError { rowNo: number; column: string | null; code: string; message: string }
interface FileInfo { status: 'pending' | 'quarantined' | 'clean' | 'rejected'; rejectReason: string | null; name: string }

async function download(path: string, fallbackName: string) {
  const res = await request<Blob>(path, { raw: true });
  const url = URL.createObjectURL(res.data);
  const a = document.createElement('a');
  a.href = url;
  a.download = fallbackName;
  a.click();
  URL.revokeObjectURL(url);
}

const DOT = { green: 'bg-[var(--success)]', sky: 'bg-[var(--info)]', slate: 'bg-[var(--text-2)]', red: 'bg-[var(--danger)]' } as const;

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

export function UserImportPage() {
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
  const info = useApiQuery<ImporterInfo[]>(['kernel', 'importers'], '/kernel/importers', { staleTime: 600_000 });
  const fields = info.data?.find((i) => i.key === IMPORTER)?.fields ?? [];

  const steps = [t('uimp.s1'), t('uimp.s2'), t('uimp.s3'), t('uimp.s4'), t('uimp.s5'), t('uimp.s6')];
  const missing = fields.filter((f) => f.required && !mapping[f.key]);

  const upload = async (file: File) => {
    setUploading(true); setRejected(null); setJob(null); setFileName(file.name);
    try {
      const begin = await api.post<{ fileId: string; uploadUrl: string }>('/kernel/files', { ownerModule: 'iam', ownerRef: null, name: file.name, contentType: file.type || 'application/octet-stream', size: file.size });
      const put = await fetch(begin.uploadUrl, { method: 'PUT', body: file, headers: { ...headersFor(), 'Content-Type': file.type || 'application/octet-stream' } });
      if (!put.ok) throw new Error(`upload ${put.status}`);
      await request(`/kernel/files/${begin.fileId}/complete`, { method: 'POST' });
      // Wait for the malware scan.
      let f: FileInfo | undefined;
      for (let i = 0; i < 60; i++) {
        f = await api.get<FileInfo>(`/kernel/files/${begin.fileId}`);
        if (f.status === 'clean' || f.status === 'rejected') break;
        await sleep(1000);
      }
      if (f?.status !== 'clean') { setRejected(f?.rejectReason ?? f?.status ?? 'timeout'); return; }
      const j = await api.post<ImportJob>('/kernel/imports', { importerKey: IMPORTER, fileId: begin.fileId });
      setJob(j);
      setMapping(j.mapping ?? {});
    } catch (e) { onError(e); setFileName(null); } finally { setUploading(false); }
  };

  const runDryRun = async () => {
    if (!job) return;
    setBusy(true);
    try {
      await api.put(`/kernel/imports/${job.id}/mapping`, mapping);
      const j = await api.post<ImportJob>(`/kernel/imports/${job.id}/dry-run`);
      setJob(j);
      setErrors(j.counts?.error ? await api.get<RowError[]>(`/kernel/imports/${job.id}/errors`) : []);
      setStep(4);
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
          // A brief outage (deploy, restart) shouldn't end the wait: the job keeps running on the server.
          if (++misses > 10) throw e;
          await sleep(2000);
          continue;
        }
        setJob(j);
        setProgress({ done: j.committedRows, total });
        if (j.status === 'done' || j.status === 'failed' || j.status === 'cancelled') { setResult(j.status === 'done' ? 'done' : 'failed'); break; }
        await sleep(1000);
      }
      await qc.invalidateQueries({ queryKey: ['iam', 'users'] });
    } catch (e) { onError(e); setResult('failed'); } finally { setBusy(false); }
  };

  const reset = () => { setStep(0); setJob(null); setFileName(null); setErrors([]); setProgress(null); setResult(null); setRejected(null); };
  const canNext = step === 0 || (step === 1 && !!job) || (step === 2 && missing.length === 0) || step === 3;

  return (
    <Page title={t('uimp.title')} subtitle={t('uimp.sub')} actions={
      <Link to="/$page" params={{ page: 'users' }} className="btn btn-ghost"><ArrowLeft className="ic flip-rtl" aria-hidden />{t('uimp.back')}</Link>
    }>
      <Card className="max-w-[1200px]">
        <div className="p-4 border-b border-[var(--border)]"><Stepper steps={steps} current={step} label={t('uimp.steps')} /></div>
        <div className="p-6" data-testid={`uimp-step-${step}`}>
          {step === 0 && (
            <div role="radiogroup" aria-label={t('uimp.s1')} className="grid sm:grid-cols-2 lg:grid-cols-3 gap-3">
              {SOURCES.map((s) => {
                const Icon = s.icon;
                return (
                  <div key={s.key} role="radio" aria-checked={s.key === 'file'} aria-disabled={!s.live} tabIndex={s.live ? 0 : -1}
                    className={cn('option-card', s.key === 'file' && 'on', !s.live && 'opacity-60 cursor-not-allowed')}>
                    <div className="flex items-center gap-3">
                      <span className="tile t-navy"><Icon className="ic" aria-hidden /></span>
                      <div className="flex-1 min-w-0"><div className="font-semibold">{t(`uimp.src.${s.key}`)}</div></div>
                    </div>
                    <div className="text-[12.5px] text-2 mt-3">{s.live ? t('uimp.src.fileD') : t('uimp.src.later')}</div>
                  </div>
                );
              })}
            </div>
          )}

          {step === 1 && (
            <div className="flex flex-col gap-4">
              <div className="border-2 border-dashed border-[var(--border-strong)] rounded-xl p-10 text-center">
                <FileUp className="mx-auto c-brand w-8 h-8" aria-hidden />
                <div className="font-semibold mt-2">{t('uimp.choose')}</div>
                <div className="text-[12.5px] muted">{t('uimp.drop')}</div>
                <input ref={inputRef} type="file" accept=".xlsx,.csv" className="sr-only" aria-label={t('uimp.choose')} data-testid="uimp-file"
                  onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f); e.target.value = ''; }} />
                <div className="flex justify-center gap-2 mt-4 flex-wrap">
                  <Button variant="primary" icon={<FileUp />} loading={uploading} onClick={() => inputRef.current?.click()}>{t('uimp.choose')}</Button>
                  <Button variant="ghost" icon={<Download />} onClick={() => void download(`/kernel/importers/${IMPORTER}/template`, `${IMPORTER}-template.xlsx`).catch(onError)}>{t('uimp.template')}</Button>
                </div>
              </div>
              {uploading && <p className="muted text-[13px]" role="status">{t('uimp.uploading')}</p>}
              {job && fileName && <Callout icon={<CheckCircle2 />}><span data-testid="uimp-ready">{t('uimp.fileReady', { name: fileName })}</span></Callout>}
              {rejected && <Callout icon={<ShieldAlert />}><span role="alert">{t('uimp.fileRejected', { reason: rejected })}</span></Callout>}
            </div>
          )}

          {step === 2 && (
            <div className="flex flex-col gap-4">
              <div className="tbl-wrap">
                <table className="tbl">
                  <caption className="sr-only">{t('uimp.s3')}</caption>
                  <thead><tr><th>{t('uimp.map.field')}</th><th>{t('uimp.map.col')}</th></tr></thead>
                  <tbody>
                    {fields.map((f) => (
                      <tr key={f.key}>
                        <td className="strong">{L(f.labelEn, f.labelAr)}{f.required && <span className="req" aria-hidden>{' *'}</span>}</td>
                        <td>
                          <Select aria-label={L(f.labelEn, f.labelAr)} value={mapping[f.key] ?? ''} onChange={(e) => setMapping({ ...mapping, [f.key]: e.target.value || null })}
                            options={[{ value: '', label: t('uimp.map.ignore') }, ...(job?.columns ?? []).map((c) => ({ value: c, label: c }))]} />
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              {missing.length > 0 && <Callout icon={<ShieldAlert />}><span role="alert">{t('uimp.map.required', { fields: new Intl.ListFormat(i18n.language).format(missing.map((f) => L(f.labelEn, f.labelAr))) })}</span></Callout>}
            </div>
          )}

          {step === 3 && (
            <ul className="flex flex-col gap-3 text-[13.5px]">
              <li className="flex items-start gap-2"><CheckCircle2 className="c-success w-4 h-4 mt-0.5 shrink-0" aria-hidden />{t('uimp.rules.existing')}</li>
              <li className="flex items-start gap-2"><CheckCircle2 className="c-success w-4 h-4 mt-0.5 shrink-0" aria-hidden />{t('uimp.rules.defaultHint')}</li>
            </ul>
          )}

          {step === 4 && job?.counts && (
            <div className="flex flex-col gap-4">
              <div className="grid grid-cols-2 md:grid-cols-4 gap-3" data-testid="uimp-counts">
                {([['create', 'green'], ['update', 'sky'], ['unchanged', 'slate'], ['error', 'red']] as const).map(([k, tone]) => (
                  <div key={k} className="card card-b !p-4">
                    <div className="text-[12.5px] muted">{t(k === 'error' ? 'uimp.dry.errors' : `uimp.dry.${k}`)}</div>
                    <div className="flex items-center gap-2 mt-1"><span className={cn('w-2.5 h-2.5 rounded-full', DOT[tone])} aria-hidden /><span className="text-[24px] font-bold">{job.counts![k]}</span></div>
                  </div>
                ))}
              </div>
              {errors.length === 0 ? <Callout icon={<CheckCircle2 />}>{t('uimp.dry.clean')}</Callout> : (
                <>
                  <div className="flex justify-end"><Button size="sm" icon={<Download />} onClick={() => void download(`/kernel/imports/${job.id}/errors.xlsx`, 'import-errors.xlsx').catch(onError)}>{t('uimp.dry.errorFile')}</Button></div>
                  <div className="tbl-wrap max-h-[360px] overflow-y-auto">
                    <table className="tbl">
                      <caption className="sr-only">{t('uimp.dry.errors')}</caption>
                      <thead><tr><th>{t('uimp.dry.row')}</th><th>{t('uimp.dry.column')}</th><th>{t('uimp.dry.message')}</th></tr></thead>
                      <tbody>{errors.slice(0, 200).map((e, i) => <tr key={i}><td>{e.rowNo}</td><td>{e.column ?? ''}</td><td className="!whitespace-normal">{e.message}</td></tr>)}</tbody>
                    </table>
                  </div>
                </>
              )}
            </div>
          )}

          {step === 5 && job?.counts && (
            <div className="flex flex-col gap-4 max-w-xl">
              {!result && <p>{t('uimp.confirm.summary', { create: job.counts.create, update: job.counts.update, unchanged: job.counts.unchanged })}</p>}
              {progress && !result && (
                <div role="status">
                  <ProgressBar value={progress.total ? Math.round((100 * progress.done) / progress.total) : 0} label={t('uimp.progress', progress)} />
                  <p className="muted text-[13px] mt-2">{t('uimp.progress', progress)}</p>
                </div>
              )}
              {result === 'done' && (
                <ScreenState kind="success" title={t('uimp.done', { created: job.counts.create, updated: job.counts.update, unchanged: job.counts.unchanged })}
                  action={<div className="flex gap-2 justify-center"><Link to="/$page" params={{ page: 'users' }} className="btn btn-primary">{t('uimp.back')}</Link><Button onClick={reset}>{t('uimp.again')}</Button></div>} />
              )}
              {result === 'failed' && <Callout icon={<ShieldAlert />}><span role="alert">{t('uimp.failed')}</span></Callout>}
            </div>
          )}
        </div>
        {!result && (
          <div className="modal-f !rounded-none border-t border-[var(--border)]">
            {step > 0 && <Button variant="ghost" disabled={busy} onClick={() => setStep(step - 1)}>{t('uimp.prev')}</Button>}
            {step < 3 && <Button variant="primary" disabled={!canNext} onClick={() => setStep(step + 1)} data-testid="uimp-next">{t('uimp.next')}</Button>}
            {step === 3 && <Button variant="primary" loading={busy} onClick={() => void runDryRun()} data-testid="uimp-next">{t('uimp.next')}</Button>}
            {step === 4 && <Button variant="primary" disabled={!job?.counts || job.counts.create + job.counts.update === 0} onClick={() => setStep(5)} data-testid="uimp-next">{t('uimp.next')}</Button>}
            {step === 5 && <Button variant="primary" loading={busy} disabled={!!progress} onClick={() => void commit()} data-testid="uimp-commit">{t('uimp.importBtn')}</Button>}
          </div>
        )}
      </Card>
    </Page>
  );
}
