import { useState } from 'react';
import { Check, Copy } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { headersFor, request } from '@epms/api-client';
import { Chip, cn, toast, type ChipTone } from '@epms/ui';
import type { CaseStatus, Severity } from './types';

export const VIO_KEY = ['vio'] as const;

const STATUS_TONE: Record<string, ChipTone> = { new: 'sky', triage: 'amber', investigating: 'violet', closed_sub: 'green', closed_unsub: 'slate', closed: 'slate' };
const SEVERITY_TONE: Record<Severity, ChipTone> = { low: 'green', medium: 'amber', high: 'red', critical: 'dark' };
/** Doughnut colours (M16 §7.4). */
export const STATUS_COLOR: Record<CaseStatus, string> = { new: '#016BF8', triage: '#E9A100', investigating: '#7B3FF2', closed_sub: '#00A35C', closed_unsub: '#A8B3BC' };
export const STATUSES: readonly CaseStatus[] = ['new', 'triage', 'investigating', 'closed_sub', 'closed_unsub'];
export const SEVERITIES: readonly Severity[] = ['low', 'medium', 'high', 'critical'];

export function CaseStatusChip({ status }: { status: CaseStatus | 'closed' }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONE[status] ?? 'grey'} data-testid="vio-status" data-status={status}>{t(`vio.status.${status}`)}</Chip>;
}

export function SeverityChip({ severity }: { severity: Severity | null }) {
  const { t } = useTranslation();
  return severity ? <Chip tone={SEVERITY_TONE[severity]} data-testid="vio-severity">{t(`vio.sev.${severity}`)}</Chip> : <span className="muted">—</span>;
}

/** New → Triage → Investigating → Closed: reached steps filled. `steps` are status keys (the reporter sees "closed" only). */
export function CaseStepper({ steps, current, label }: { steps: readonly string[]; current: string; label: string }) {
  const { t } = useTranslation();
  const at = Math.max(0, steps.findIndex((s) => s === current || (s.startsWith('closed') && current.startsWith('closed'))));
  return (
    <ol className="flex items-center gap-2 overflow-x-auto" aria-label={label} data-testid="vio-stepper" data-current={steps[at]}>
      {steps.map((s, i) => (
        <li key={s} className="contents">
          <span className="flex items-center gap-2 whitespace-nowrap" aria-current={i === at ? 'step' : undefined}>
            <span className={cn('w-7 h-7 rounded-full grid place-items-center text-[12px] font-bold num', i <= at ? 'bg-brand text-white' : 'bg-[var(--surface-3)] muted')} aria-hidden>{i + 1}</span>
            <span className={cn('text-[13px] font-semibold', i > at && 'muted')}>{t(`vio.status.${s}`)}</span>
          </span>
          {i < steps.length - 1 && <span className={cn('step-line', i < at && 'done')} aria-hidden />}
        </li>
      ))}
    </ol>
  );
}

/** The case key, shown once: large mono LTR text, copy button, announced for screen readers. */
export function KeyBox({ value }: { value: string }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  return (
    <div className="inline-flex items-center gap-3 px-5 py-3 rounded-2xl bg-[var(--brand-soft)] border border-[var(--border)]">
      <span className="font-mono text-[22px] font-bold c-brand tracking-widest" dir="ltr" aria-live="polite" data-testid="vio-key">{value}</span>
      <button type="button" className="icon-btn" aria-label={t('vio.key.copy')} data-testid="vio-key-copy" onClick={() => {
        void navigator.clipboard?.writeText(value).then(() => { setCopied(true); toast.success(t('vio.key.copied')); }).catch(() => toast.error(t('vio.key.copyFailed')));
      }}>{copied ? <Check className="ic" aria-hidden /> : <Copy className="ic" aria-hidden />}</button>
    </div>
  );
}

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
interface UploadState { status: 'pending' | 'quarantined' | 'clean' | 'rejected'; rejectReason: string | null }
/** What the speak-up channel can strip of identifying metadata (the server refuses everything else: metadata_not_removable). */
export const EVIDENCE_ACCEPT = '.jpg,.jpeg,.png,.webp,.pdf,.docx,.xlsx,.pptx,.txt,.csv,image/jpeg,image/png,image/webp,application/pdf,text/plain,text/csv';

export class EvidenceRejected extends Error {
  constructor(readonly reason: string) { super(reason); this.name = 'EvidenceRejected'; }
}

/**
 * Evidence upload through the module's own private path (no uploader recorded, no IP kept) and wait for the malware scan.
 * `base` is `/api/v1/violations` in the app or `/api/v1/public/speak-up` on the public pages (which send no identity at all).
 */
export async function uploadEvidence(file: File, base: string, isPublic: boolean, purpose?: 'team'): Promise<string> {
  const type = file.type || 'application/octet-stream';
  const call = isPublic ? publicFetch : appFetch;
  const begin = await call<{ fileId: string; uploadUrl: string }>(`${base}/uploads`, 'POST', { name: file.name, contentType: type, size: file.size, purpose });
  const put = await fetch(begin.uploadUrl, { method: 'PUT', body: file, credentials: 'same-origin', headers: { ...(isPublic ? {} : headersFor({ method: 'PUT' })), 'Content-Type': type } });
  if (!put.ok) throw new Error(`upload ${put.status}`);
  await call(`${base}/uploads/${begin.fileId}/complete`, 'POST');
  let f: UploadState | undefined;
  for (let i = 0; i < 60; i++) {
    f = await call<UploadState>(`${base}/uploads/${begin.fileId}`, 'GET');
    if (f.status === 'clean' || f.status === 'rejected') break;
    await sleep(1000);
  }
  if (f?.status !== 'clean') throw new EvidenceRejected(f?.rejectReason ?? f?.status ?? 'timeout');
  return begin.fileId;
}

async function appFetch<T>(path: string, method: 'GET' | 'POST', body?: unknown): Promise<T> {
  return (await request<T>(path, { method, body })).data;
}

/** Problem details from the public API (same shape as the app's). */
export class PublicApiError extends Error {
  constructor(readonly status: number, readonly code: string | undefined, message: string, readonly fieldErrors: Record<string, string[]> = {}) {
    super(message); this.name = 'PublicApiError';
  }
}

const csrfCookie = () => document.cookie.split('; ').find((c) => c.startsWith('epms_speakup_csrf='))?.split('=')[1] ?? '';

/**
 * The public speak-up pages talk to the API with no identity at all: no dev headers, no session CSRF, no idempotency key.
 * The case cookie is sent automatically; mutations echo its CSRF twin.
 */
export async function publicFetch<T>(path: string, method: 'GET' | 'POST' | 'DELETE' = 'GET', body?: unknown, lang = document.documentElement.lang || 'en'): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json', 'Accept-Language': lang };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  if (method !== 'GET') headers['X-SpeakUp-CSRF'] = csrfCookie();
  const res = await fetch(path, { method, headers, credentials: 'same-origin', body: body === undefined ? undefined : JSON.stringify(body) });
  if (!res.ok) {
    let p: { code?: string; title?: string; errors?: Record<string, string[]> } = {};
    try { p = (await res.json()) as typeof p; } catch { /* no body */ }
    throw new PublicApiError(res.status, p.code, p.title ?? `HTTP ${res.status}`, p.errors ?? {});
  }
  const text = res.status === 204 ? '' : await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}
