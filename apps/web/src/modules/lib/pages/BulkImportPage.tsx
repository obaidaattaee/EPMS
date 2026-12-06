import { useRef, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, Download, FileArchive, FileSpreadsheet, FileUp, HardDrive, Share2, ShieldAlert, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api } from '@epms/api-client';
import { Button, Callout, Card, Checkbox, Chip, IconButton, PillTabs, ProgressBar, ScreenState, Stepper, Tooltip, cn } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast } from '../../iam/lib';
import { download, FileRejectedError, uploadScanned } from '../../adm/lib';
import type { ImportJob, RowError } from '../../adm/types';

const IMPORTER = 'lib.documents';
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
type Level = 'all' | 'error' | 'warning';
interface Picked { name: string; id: string | null; busy: boolean; rejected: boolean }

/** Bulk import of legacy documents (M03 §7.5) on the kernel import pipeline: XLSX metadata + optional ZIP of files → dry run → import. */
export function BulkImportPage() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const sheetRef = useRef<HTMLInputElement>(null);
  const zipRef = useRef<HTMLInputElement>(null);
  const [step, setStep] = useState(0);
  const [sheet, setSheet] = useState<Picked | null>(null);
  const [zip, setZip] = useState<Picked | null>(null);
  const [job, setJob] = useState<ImportJob | null>(null);
  const [issues, setIssues] = useState<RowError[]>([]);
  const [level, setLevel] = useState<Level>('all');
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [result, setResult] = useState<'done' | 'failed' | null>(null);

  const pick = async (file: File, kind: 'sheet' | 'zip') => {
    const setter = kind === 'sheet' ? setSheet : setZip;
    setter({ name: file.name, id: null, busy: true, rejected: false });
    try {
      const id = await uploadScanned(file, kind === 'sheet' ? 'kernel' : 'lib');
      setter({ name: file.name, id, busy: false, rejected: false });
    } catch (e) {
      if (e instanceof FileRejectedError) setter({ name: file.name, id: null, busy: false, rejected: true }); else { setter(null); onError(e); }
    }
  };

  const validate = async () => {
    if (!sheet?.id) return;
    setBusy(true);
    try {
      const j = await api.post<ImportJob>('/kernel/imports', { importerKey: IMPORTER, fileId: sheet.id });
      await api.put(`/kernel/imports/${j.id}/options`, { zipFileId: zip?.id ?? null });
      const dry = await api.post<ImportJob>(`/kernel/imports/${j.id}/dry-run`);
      setJob(dry);
      const c = dry.counts;
      setIssues(c && (c.error || (c.warning ?? 0)) ? await api.get<RowError[]>(`/kernel/imports/${j.id}/errors`) : []);
      setStep(1);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  const commit = async () => {
    if (!job?.counts) return;
    setBusy(true); setStep(2); setProgress(0);
    const total = Math.max(1, job.counts.create + job.counts.update + job.counts.unchanged);
    try {
      await api.post(`/kernel/imports/${job.id}/commit`);
      for (let i = 0; i < 600; i++) {
        const j = await api.get<ImportJob>(`/kernel/imports/${job.id}`);
        setJob(j);
        setProgress(Math.round((100 * j.committedRows) / total));
        if (['done', 'failed', 'cancelled'].includes(j.status)) { setResult(j.status === 'done' ? 'done' : 'failed'); break; }
        await sleep(1000);
      }
      await qc.invalidateQueries({ queryKey: ['lib'] });
    } catch (e) { onError(e); setResult('failed'); } finally { setBusy(false); }
  };

  const reset = () => { setStep(0); setSheet(null); setZip(null); setJob(null); setIssues([]); setResult(null); setLevel('all'); };
  const c = job?.counts;
  const warn = c?.warning ?? 0;
  const importable = c ? c.create + c.update : 0;
  const ok = Math.max(0, importable - warn);
  const totalRows = Math.max(1, ok + warn + (c?.error ?? 0));
  const shown = issues.filter((i) => level === 'all' || (i.level ?? 'error') === level);
  const errFile = () => job && void download(`/kernel/imports/${job.id}/errors.xlsx`, 'import-errors.xlsx').catch(onError);

  const sources = [
    { k: 'file', icon: FileSpreadsheet, tone: 't-green', enabled: true },
    { k: 'sp', icon: Share2, tone: 't-sky', enabled: false },
    { k: 'gd', icon: HardDrive, tone: 't-gold', enabled: false },
  ] as const;

  return (
    <Page title={t('nav.import')} subtitle={t('lib.imp.sub')}
      actions={<Button variant="secondary" icon={<FileSpreadsheet />} onClick={() => void download(`/kernel/importers/${IMPORTER}/template`, 'documents-template.xlsx').catch(onError)} data-testid="imp-template">{t('lib.imp.template')}</Button>}>
      <Card className="max-w-[1200px]">
        <div className="p-4 border-b border-[var(--border)]"><Stepper steps={[t('lib.imp.s1'), t('lib.imp.s2'), t('lib.imp.s3')]} current={step} label={t('lib.imp.s1')} /></div>
        <div className="p-6" data-testid={`imp-step-${step}`}>
          {step === 0 && (
            <div className="flex flex-col gap-5">
              <div className="grid md:grid-cols-3 gap-3" role="radiogroup" aria-label={t('lib.imp.src')}>
                {sources.map((s) => {
                  const Icon = s.icon;
                  const card = (
                    <div role="radio" aria-checked={s.k === 'file'} aria-disabled={!s.enabled} tabIndex={s.enabled ? 0 : -1}
                      className={cn('option-card', s.k === 'file' && 'on', !s.enabled && 'opacity-60 cursor-not-allowed')}>
                      <span className={cn('tile', s.tone)} aria-hidden><Icon className="ic" /></span>
                      <div className="font-bold mt-3">{t(`lib.imp.src.${s.k}`)}</div>
                      <div className="text-[12.5px] muted">{t(`lib.imp.src.${s.k}D`)}</div>
                    </div>
                  );
                  return s.enabled ? <div key={s.k}>{card}</div> : <Tooltip key={s.k} content={t('lib.imp.src.soon')}>{card}</Tooltip>;
                })}
              </div>

              <div className="grid md:grid-cols-2 gap-4">
                <UploadBox icon={<FileUp className="w-7 h-7 c-brand" aria-hidden />} title={t('lib.imp.sheet')} hint={t('lib.imp.sheetD')} accept=".xlsx" inputRef={sheetRef}
                  picked={sheet} onPick={(f) => void pick(f, 'sheet')} onClear={() => setSheet(null)} testId="imp-sheet" />
                <UploadBox icon={<FileArchive className="w-7 h-7 c-brand" aria-hidden />} title={t('lib.imp.zip')} hint={t('lib.imp.zipD')} accept=".zip" inputRef={zipRef}
                  picked={zip} onPick={(f) => void pick(f, 'zip')} onClear={() => setZip(null)} testId="imp-zip" />
              </div>
              <Checkbox checked readOnly disabled label={t('lib.imp.dry')} />
            </div>
          )}

          {step === 1 && c && (
            <div className="flex flex-col gap-4">
              <div className="grid sm:grid-cols-3 gap-3" data-testid="imp-counts">
                <div className="p-4 rounded-2xl bg-[var(--success-soft)]"><div className="text-[28px] font-bold c-success num" data-count="ok">{ok}</div><div className="text-[12.5px]">{t('lib.imp.okL')}</div></div>
                <div className="p-4 rounded-2xl bg-[var(--warning-soft)]"><div className="text-[28px] font-bold c-warning num" data-count="warn">{warn}</div><div className="text-[12.5px]">{t('lib.imp.warnL')}</div></div>
                <div className="p-4 rounded-2xl bg-[var(--danger-soft)]"><div className="text-[28px] font-bold c-danger num" data-count="err">{c.error}</div><div className="text-[12.5px]">{t('lib.imp.errsL')}</div></div>
              </div>
              <div className="bar thick" aria-hidden>
                <span className="bg-success" style={{ width: `${(100 * ok) / totalRows}%` }} />
                <span className="bg-warning" style={{ width: `${(100 * warn) / totalRows}%` }} />
                <span className="bg-danger" style={{ width: `${(100 * c.error) / totalRows}%` }} />
              </div>
              {issues.length === 0 ? <Callout icon={<CheckCircle2 />}>{t('lib.imp.noIssues')}</Callout> : (
                <>
                  <div className="flex items-center justify-between gap-2 flex-wrap">
                    <PillTabs label={t('lib.imp.level')} value={level} onChange={(v) => setLevel(v as Level)} items={[
                      { id: 'all', label: t('lib.imp.allLevels'), count: issues.length },
                      { id: 'error', label: t('lib.imp.e'), count: issues.filter((i) => (i.level ?? 'error') === 'error').length },
                      { id: 'warning', label: t('lib.imp.w'), count: issues.filter((i) => i.level === 'warning').length },
                    ]} />
                    <Button size="sm" variant="secondary" icon={<Download />} onClick={errFile}>{t('lib.imp.errorFile')}</Button>
                  </div>
                  <div className="tbl-wrap border border-[var(--border)] rounded-xl max-h-[420px] overflow-y-auto">
                    <table className="tbl" data-testid="imp-issues">
                      <caption className="sr-only">{t('lib.imp.s2')}</caption>
                      <thead><tr><th>{t('lib.imp.row')}</th><th>{t('lib.imp.column')}</th><th>{t('lib.imp.issue')}</th><th>{t('lib.imp.level')}</th></tr></thead>
                      <tbody>
                        {shown.slice(0, 300).map((i, n) => (
                          <tr key={n} data-code={i.code}>
                            <td className="num">{i.rowNo}</td>
                            <td>{i.column ?? '—'}</td>
                            <td className="!whitespace-normal">{t(`lib.imp.code.${i.code}`, { defaultValue: i.message })}</td>
                            <td><Chip tone={i.level === 'warning' ? 'amber' : 'red'}>{t(i.level === 'warning' ? 'lib.imp.w' : 'lib.imp.e')}</Chip></td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </>
              )}
            </div>
          )}

          {step === 2 && c && (
            <div className="max-w-xl mx-auto text-center" role="status">
              {!result && <><ProgressBar value={progress} label={t('lib.imp.importing')} /><p className="muted text-[13px] mt-2">{t('lib.imp.importing')}</p></>}
              {result === 'done' && (
                <ScreenState kind="success" title={t('lib.imp.done')} description={t('lib.imp.doneD', { created: job?.counts?.create ?? importable, skipped: c.error })}
                  action={<div className="flex gap-2 justify-center flex-wrap">
                    <Link to="/$page" params={{ page: 'documents' }} className="btn btn-primary">{t('lib.imp.toDocuments')}</Link>
                    {c.error > 0 && <Button variant="secondary" icon={<Download />} onClick={errFile}>{t('lib.imp.errorFile')}</Button>}
                    <Button variant="ghost" onClick={reset}>{t('lib.imp.again')}</Button>
                  </div>} />
              )}
              {result === 'failed' && <Callout icon={<ShieldAlert />}><span role="alert">{t('lib.imp.failed')}</span></Callout>}
            </div>
          )}
        </div>
        {step < 2 && (
          <div className="sticky-bar">
            {step === 0
              ? <Link to="/$page" params={{ page: 'documents' }} className="btn btn-ghost">{t('lib.imp.cancel')}</Link>
              : <Button variant="ghost" onClick={() => setStep(0)}>{t('lib.imp.back')}</Button>}
            {step === 0
              ? <Button variant="primary" loading={busy} disabled={!sheet?.id || !!zip?.busy || !!zip?.rejected} onClick={() => void validate()} data-testid="imp-validate">{busy ? t('lib.imp.validating') : t('lib.imp.validate')}</Button>
              : <Button variant="primary" loading={busy} disabled={importable === 0} onClick={() => void commit()} data-testid="imp-commit">{t('lib.imp.importN', { count: importable })}</Button>}
          </div>
        )}
      </Card>
    </Page>
  );
}

function UploadBox({ icon, title, hint, accept, inputRef, picked, onPick, onClear, testId }: {
  icon: React.ReactNode; title: string; hint: string; accept: string; inputRef: React.RefObject<HTMLInputElement | null>;
  picked: Picked | null; onPick: (f: File) => void; onClear: () => void; testId: string;
}) {
  const { t } = useTranslation();
  return (
    <div className="border-2 border-dashed border-[var(--border-strong)] rounded-2xl p-6 text-center"
      onDragOver={(e) => e.preventDefault()} onDrop={(e) => { e.preventDefault(); const f = e.dataTransfer.files[0]; if (f) onPick(f); }}>
      <span className="inline-flex">{icon}</span>
      <div className="font-semibold mt-2">{title}</div>
      <div className="text-[12.5px] muted">{hint}</div>
      <input ref={inputRef} type="file" accept={accept} className="sr-only" aria-label={title} data-testid={testId}
        onChange={(e) => { const f = e.target.files?.[0]; if (f) onPick(f); e.target.value = ''; }} />
      {picked ? (
        <div className="flex justify-center items-center gap-2 mt-3 flex-wrap">
          <span className="tag">{picked.name}</span>
          {picked.busy && <span className="muted text-[12.5px]" role="status">{t('lib.imp.uploading')}</span>}
          {picked.id && <CheckCircle2 className="ic c-success" aria-hidden />}
          {picked.rejected && <span className="text-[12.5px] c-danger" role="alert">{t('lib.imp.rejected')}</span>}
          {!picked.busy && <IconButton label={t('lib.imp.remove', { name: picked.name })} onClick={onClear}><X /></IconButton>}
        </div>
      ) : <Button className="mt-3" variant="secondary" size="sm" icon={<FileUp />} onClick={() => inputRef.current?.click()}>{t('lib.imp.choose')}</Button>}
    </div>
  );
}
