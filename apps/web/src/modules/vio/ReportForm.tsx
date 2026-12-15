import { useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileText, Loader2, Send, ShieldAlert, Upload, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api } from '@epms/api-client';
import { Button, Field, Select, Switch, Textarea, cn } from '@epms/ui';
import { EVIDENCE_ACCEPT, EvidenceRejected, PublicApiError, VIO_KEY, publicFetch, uploadEvidence } from './lib';
import type { Category, DocumentOption, Receipt } from './types';

const DESC_MAX = 10_000;
const MAX_BYTES = 50 * 1024 * 1024;

interface Upload { id: string; name: string; state: 'scanning' | 'clean' | 'rejected'; fileId?: string; reason?: string }

/**
 * The report form (M16 §7.2): anonymity switch (when the tenant allows it), category, related policy, what happened and evidence
 * (scanned before submit). Used by the in-app modal and by the public report page, which sends no identity at all.
 */
export function ReportForm({ isPublic, initialDoc, forceAnonymous, onCancel, onDone }: {
  isPublic: boolean; initialDoc?: string; forceAnonymous?: boolean; onCancel?: () => void; onDone: (r: Receipt) => void;
}) {
  const { t, i18n } = useTranslation();
  const base = isPublic ? '/api/v1/public/speak-up' : '/api/v1/violations';
  const get = <T,>(path: string) => (isPublic ? publicFetch<T>(`${base}${path}`, 'GET', undefined, i18n.language) : api.get<T>(`/violations${path}`));
  const cats = useQuery({ queryKey: [...VIO_KEY, isPublic ? 'pub' : 'app', 'categories', i18n.language], queryFn: () => get<{ items: Category[]; anonymousEnabled: boolean }>('/categories') });
  const docs = useQuery({ queryKey: [...VIO_KEY, isPublic ? 'pub' : 'app', 'documents', i18n.language], queryFn: () => get<{ items: DocumentOption[] }>('/documents') });
  const anonymousEnabled = cats.data?.anonymousEnabled ?? false;
  // The switch starts on when the tenant allows anonymity (M16 §7.2); a user's choice sticks.
  const [choice, setAnonymous] = useState<boolean | null>(null);
  const anonymous = forceAnonymous || (anonymousEnabled && (choice ?? true));
  const [category, setCategory] = useState('');
  const [doc, setDoc] = useState(initialDoc ?? '');
  const [description, setDescription] = useState('');
  const [uploads, setUploads] = useState<Upload[]>([]);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  const docOptions = docs.data?.items ?? [];
  const docValue = docOptions.find((d) => d.code === doc)?.code ?? (doc && !docs.isPending ? '' : doc);

  const addFiles = (files: FileList | null) => {
    for (const file of Array.from(files ?? [])) {
      const id = crypto.randomUUID();
      if (file.size > MAX_BYTES) { setUploads((u) => [...u, { id, name: file.name, state: 'rejected' }]); continue; }
      setUploads((u) => [...u, { id, name: file.name, state: 'scanning' }]);
      uploadEvidence(file, base, isPublic)
        .then((fileId) => setUploads((u) => u.map((x) => (x.id === id ? { ...x, state: 'clean', fileId } : x))))
        .catch((e: unknown) => setUploads((u) => u.map((x) => (x.id === id ? { ...x, state: 'rejected', reason: e instanceof EvidenceRejected ? e.reason : undefined } : x))));
    }
  };

  const submit = async () => {
    const e: Record<string, string> = {};
    if (!category) e.categoryId = t('vio.form.categoryReq');
    if (!description.trim()) e.description = t('vio.form.whatReq');
    setErrors(e);
    setFailure(null);
    if (Object.keys(e).length > 0) return;
    if (uploads.some((u) => u.state === 'scanning')) { setFailure(t('vio.form.scanning')); return; }
    if (uploads.some((u) => u.state === 'rejected')) { setFailure(t('vio.form.rejectedFiles')); return; }
    setBusy(true);
    const body = { anonymous, categoryId: category, documentCode: doc || null, description: description.trim(), evidenceFileIds: uploads.map((u) => u.fileId) };
    try {
      const r = isPublic ? await publicFetch<Receipt>(`${base}/reports`, 'POST', body, i18n.language) : await api.post<Receipt>('/violations/reports', body);
      onDone(r);
    } catch (err) {
      // The server sends codes per field (G-M16-2); they are shown in the page language, on the public page too.
      if ((err instanceof ApiError || err instanceof PublicApiError) && Object.keys(err.fieldErrors).length > 0)
        setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, t(`vio.err.${v[0] ?? 'invalid'}`, { defaultValue: t('vio.err.invalid') })])));
      else setFailure(err instanceof ApiError || err instanceof PublicApiError ? err.message : t('dk.toastErr'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex flex-col gap-4" data-testid="vio-report-form">
      {anonymousEnabled && !forceAnonymous && (
        <div className="p-3 rounded-xl border border-[var(--border)]">
          <Switch checked={anonymous} onChange={(e) => setAnonymous(e.target.checked)} data-testid="vio-anon"
            label={<span><span className="block font-semibold text-[13.5px]">{t('vio.form.anon')}</span><span className="block text-[12px] muted">{t('vio.form.anonD')}</span></span>} />
        </div>
      )}
      <div className="grid sm:grid-cols-2 gap-4">
        <Field label={t('vio.form.category')} required error={errors.categoryId}>
          {(id, d) => <Select id={id} aria-describedby={d} value={category} invalid={!!errors.categoryId} onChange={(e) => setCategory(e.target.value)} data-testid="vio-category"
            options={[{ value: '', label: cats.isPending ? t('vio.form.loading') : t('vio.form.select') }, ...(cats.data?.items ?? []).map((c) => ({ value: c.id, label: c.name }))]} />}
        </Field>
        <Field label={t('vio.form.doc')} error={errors.documentId}>
          {(id, d) => <Select id={id} aria-describedby={d} value={docValue} onChange={(e) => setDoc(e.target.value)} data-testid="vio-doc"
            options={[{ value: '', label: t('vio.form.noDoc') }, ...docOptions.map((o) => ({ value: o.code, label: `${o.code} — ${o.title}` }))]} />}
        </Field>
      </div>
      <Field label={t('vio.form.what')} required error={errors.description}>
        {(id, d) => <Textarea id={id} aria-describedby={d} rows={5} maxLength={DESC_MAX} value={description} invalid={!!errors.description}
          onChange={(e) => setDescription(e.target.value)} placeholder={t('vio.form.whatPh')} data-testid="vio-what" />}
      </Field>
      <Field label={t('vio.form.evidence')} help={t('vio.form.evidenceHelp')}>
        {(id, d) => (
          <div>
            <button type="button" id={id} aria-describedby={d} onClick={() => fileInput.current?.click()} data-testid="vio-drop"
              onDragOver={(e) => e.preventDefault()} onDrop={(e) => { e.preventDefault(); addFiles(e.dataTransfer.files); }}
              className="w-full border-2 border-dashed border-[var(--border-strong)] rounded-xl p-5 text-center text-[13px] muted hover:border-[var(--brand)]">
              <Upload className="ic mx-auto mb-1" aria-hidden />{t('vio.form.drop')}
            </button>
            <input ref={fileInput} type="file" multiple accept={EVIDENCE_ACCEPT} className="sr-only" tabIndex={-1} aria-hidden data-testid="vio-file" onChange={(e) => { addFiles(e.target.files); e.target.value = ''; }} />
            {uploads.length > 0 && (
              <ul className="flex flex-wrap gap-2 mt-3" aria-live="polite">
                {uploads.map((u) => (
                  <li key={u.id} className={cn('tag', u.state === 'rejected' && '!border-[var(--danger)] c-danger')} data-testid="vio-upload" data-state={u.state}>
                    {u.state === 'scanning' ? <Loader2 className="ic animate-spin" aria-hidden /> : u.state === 'rejected' ? <ShieldAlert className="ic" aria-hidden /> : <FileText className="ic" aria-hidden />}
                    <span dir="auto">{u.name}</span>
                    <span className="sr-only">{t(`vio.form.file.${u.state}`)}</span>
                    {u.state !== 'scanning' && <button type="button" className="ms-1" aria-label={t('vio.form.removeFile', { name: u.name })} onClick={() => setUploads((x) => x.filter((y) => y.id !== u.id))}><X className="ic" aria-hidden /></button>}
                  </li>
                ))}
              </ul>
            )}
            {uploads.some((u) => u.reason === 'metadata_not_removable') && (
              <p role="alert" className="text-[12.5px] c-danger mt-2" data-testid="vio-metadata-refused">{t('vio.form.metadataRefused')}</p>
            )}
          </div>
        )}
      </Field>
      {failure && <div role="alert" className="text-[13px] c-danger" data-testid="vio-form-error">{failure}</div>}
      <div className="flex justify-end gap-2 pt-1">
        {onCancel && <Button variant="ghost" onClick={onCancel}>{t('vio.form.cancel')}</Button>}
        <Button variant="danger" onClick={() => void submit()} disabled={busy} loading={busy} data-testid="vio-submit"><Send className="ic" aria-hidden />{t('vio.form.submit')}</Button>
      </div>
    </div>
  );
}
