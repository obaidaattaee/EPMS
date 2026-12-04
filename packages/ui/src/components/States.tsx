import { useState, type ReactNode } from 'react';
import { Copy, Home, RotateCw } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { cn } from '../cn';
import { Button } from './Button';

/* Illustrations ported 1:1 from mockup/js/app.js ART.* — all 120 × 96, coloured from tokens so they follow the theme. */
const Art = {
  empty: (
    <svg className="art" viewBox="0 0 120 96" fill="none" aria-hidden><rect x="22" y="14" width="56" height="70" rx="8" fill="var(--surface-3)" /><rect x="34" y="8" width="56" height="70" rx="8" fill="var(--surface)" stroke="var(--border-strong)" /><rect x="44" y="22" width="30" height="5" rx="2.5" fill="var(--brand-soft)" /><rect x="44" y="33" width="36" height="4" rx="2" fill="var(--surface-3)" /><rect x="44" y="42" width="28" height="4" rx="2" fill="var(--surface-3)" /><circle cx="86" cy="62" r="14" fill="var(--surface)" stroke="var(--brand)" strokeWidth="3" /><path d="M96 72l9 9" stroke="var(--brand)" strokeWidth="4" strokeLinecap="round" /></svg>
  ),
  error: (
    <svg className="art" viewBox="0 0 120 96" fill="none" aria-hidden><path d="M34 70a18 18 0 0 1 2-36 24 24 0 0 1 46 6 15 15 0 0 1 4 30z" fill="var(--danger-soft)" stroke="var(--danger)" strokeWidth="2.5" /><path d="M52 46l16 16M68 46L52 62" stroke="var(--danger)" strokeWidth="4" strokeLinecap="round" /></svg>
  ),
  lock: (
    <svg className="art" viewBox="0 0 120 96" fill="none" aria-hidden><rect x="36" y="40" width="48" height="40" rx="10" fill="var(--brand-soft)" stroke="var(--brand)" strokeWidth="2.5" /><path d="M46 40V30a14 14 0 0 1 28 0v10" stroke="var(--brand)" strokeWidth="4" strokeLinecap="round" /><circle cx="60" cy="58" r="5" fill="var(--brand)" /><path d="M60 62v8" stroke="var(--brand)" strokeWidth="4" strokeLinecap="round" /></svg>
  ),
  done: (
    <svg className="art" viewBox="0 0 120 96" fill="none" aria-hidden><circle cx="60" cy="48" r="32" fill="var(--success-soft)" /><circle cx="60" cy="48" r="22" fill="var(--success)" /><path d="M49 48l8 8 15-16" stroke="#fff" strokeWidth="5" strokeLinecap="round" strokeLinejoin="round" /><circle cx="24" cy="24" r="4" fill="var(--gold)" /><circle cx="98" cy="20" r="3" fill="var(--info)" /><circle cx="100" cy="74" r="4" fill="var(--violet)" /></svg>
  ),
  notFound: (
    <svg className="art" viewBox="0 0 120 96" fill="none" aria-hidden><rect x="30" y="12" width="60" height="72" rx="8" fill="var(--surface)" stroke="var(--border-strong)" /><path d="M46 40l10 10M56 40L46 50M64 40l10 10M74 40L64 50" stroke="var(--muted)" strokeWidth="3" strokeLinecap="round" /><path d="M48 66c6-5 18-5 24 0" stroke="var(--muted)" strokeWidth="3" strokeLinecap="round" /></svg>
  ),
};

export type ScreenStateKind = 'loading' | 'empty' | 'error' | 'forbidden' | 'notFound' | 'success';

export interface ScreenStateProps {
  kind: ScreenStateKind;
  title?: ReactNode;
  description?: ReactNode;
  action?: ReactNode;
  onRetry?: () => void;
  traceId?: string;
  homeHref?: string;
  className?: string;
}

/** The six standard screen states (M00 §7.2). Texts default to the shared i18n keys. */
export function ScreenState({ kind, title, description, action, onRetry, traceId, homeHref = '/', className }: ScreenStateProps) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  if (kind === 'loading') {
    return <div className={cn('p-5', className)} role="status" aria-live="polite"><span className="sr-only">{t('state.loading')}</span><TableSkeleton rows={5} /></div>;
  }
  const defaults: Record<Exclude<ScreenStateKind, 'loading'>, [ReactNode, ReactNode, ReactNode]> = {
    empty: [Art.empty, t('state.empty.t'), t('state.empty.d')],
    error: [Art.error, t('state.error.t'), t('state.error.d')],
    forbidden: [Art.lock, t('state.noaccess.t'), t('state.noaccess.perm')],
    notFound: [Art.notFound, t('state.notfound.t'), t('state.notfound.d')],
    success: [Art.done, t('state.success.t'), t('state.success.d')],
  };
  const [art, dTitle, dDesc] = defaults[kind];
  const copy = async () => {
    try { await navigator.clipboard.writeText(traceId ?? ''); setCopied(true); } catch { /* clipboard blocked */ }
  };
  return (
    <div className={cn('state fade-in', className)} role={kind === 'error' ? 'alert' : undefined} data-state={kind}>
      {art}
      <div className="st-t">{title ?? dTitle}</div>
      <div className="st-d">{description ?? dDesc}</div>
      {kind === 'error' && traceId && (
        <button type="button" className="tag mono gap-2 max-w-full !h-auto py-1 !whitespace-normal break-all text-start" onClick={copy} title={t('state.copyTrace')}>
          <span>{t('state.traceId')}</span><span className="ltr">{traceId}</span><Copy className="ic" aria-hidden /><span className="sr-only">{copied ? t('toast.copied') : t('state.copyTrace')}</span>
        </button>
      )}
      {kind === 'error' && onRetry && <Button size="sm" icon={<RotateCw />} onClick={onRetry}>{t('state.retry')}</Button>}
      {kind === 'forbidden' && !action && <a className="btn btn-primary" href={homeHref}><Home className="ic" aria-hidden />{t('state.home')}</a>}
      {action}
    </div>
  );
}

export function Skeleton({ className }: { className?: string }) {
  return <div className={cn('skel', className)} aria-hidden />;
}

export function TableSkeleton({ rows = 5, cols = 4 }: { rows?: number; cols?: number }) {
  return (
    <div className="flex flex-col gap-3" aria-hidden data-testid="table-skeleton">
      <Skeleton className="h-8 w-full" />
      {Array.from({ length: rows }, (_, r) => (
        <div key={r} className="flex gap-4">{Array.from({ length: cols }, (_, c) => <Skeleton key={c} className={cn('h-5', c === 0 ? 'w-24' : 'flex-1')} />)}</div>
      ))}
    </div>
  );
}

export function CardSkeleton() {
  return <div className="card p-5 flex flex-col gap-3" aria-hidden><Skeleton className="h-5 w-1/3" /><Skeleton className="h-4 w-full" /><Skeleton className="h-4 w-2/3" /></div>;
}

export function KpiSkeleton() {
  return <div className="card kpi" aria-hidden><Skeleton className="h-4 w-1/2" /><Skeleton className="h-7 w-1/3" /><Skeleton className="h-9 w-full" /></div>;
}
