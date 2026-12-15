import { useEffect, useRef, useState } from 'react';
import { Building2, Check, FileUp, Globe, KeyRound, Languages, Palette, UserRound, Users } from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, Chip, Field, Input, Modal, Ring, ScreenState, Textarea, cn, toast } from '@epms/ui';
import { Link } from '@tanstack/react-router';
import { Page } from '../../../pages/system';
import { useApiErrorToast } from '../../iam/lib';
import { ONBOARDING_STEPS, TEN_KEY } from '../lib';
import type { Onboarding, OnboardingStep, StepKey } from '../types';

const ICON: Record<StepKey, typeof UserRound> = { admin: UserRound, languages: Languages, branding: Palette, sso: KeyRound, org_data: Users, frameworks: Globe };
const DONE_TOAST_KEY = 'epms.onboardingDoneToast';
export const isComplete = (s: OnboardingStep) => s.status !== 'pending';

/** Guided onboarding (M19 §7.2 h, TEN-06): six steps; SSO and org data complete themselves from the source modules. */
export function OnboardingPage() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const q = useApiQuery<Onboarding>([...TEN_KEY, 'onboarding'], '/tenant/onboarding');
  const [cur, setCur] = useState<number | null>(null);
  const [skipping, setSkipping] = useState(false);
  const [busy, setBusy] = useState(false);
  const toasted = useRef(false);
  const ar = i18n.language === 'ar';
  const nf = new Intl.NumberFormat(ar ? 'ar' : 'en');

  // "Setup complete" once per tenant (M19-US-07), not on every visit.
  useEffect(() => {
    const d = q.data;
    if (!d || d.done < d.total || toasted.current) return;
    toasted.current = true;
    let shown = false;
    try { shown = localStorage.getItem(DONE_TOAST_KEY) === d.tenantNameEn; } catch { /* storage blocked */ }
    if (!shown) { toast.success(t('ten.onb.allDone')); try { localStorage.setItem(DONE_TOAST_KEY, d.tenantNameEn); } catch { /* storage blocked */ } }
  }, [q.data, t]);

  if (q.isPending) return <Page><Card><ScreenState kind="loading" /></Card></Page>;
  if (q.error || !q.data) return <Page><Card><ScreenState kind="error" traceId={q.error?.traceId} onRetry={() => void q.refetch()} /></Card></Page>;
  const d = q.data;
  const steps = ONBOARDING_STEPS.map((k) => d.steps.find((s) => s.key === k) ?? { key: k, status: 'pending', auto: false, completedAt: null, skipReason: null } as OnboardingStep);
  const firstOpen = Math.max(0, steps.findIndex((s) => !isComplete(s)));
  const i = cur ?? firstOpen;
  const step = steps[i]!;
  const Icon = ICON[step.key];
  const name = ar && d.tenantNameAr ? d.tenantNameAr : d.tenantNameEn;

  const mark = async (status: 'done' | 'skipped', reason?: string) => {
    setBusy(true);
    try {
      const next = await api.put<Onboarding>(`/tenant/onboarding/${step.key}`, { status, reason: reason ?? null });
      qc.setQueryData([...TEN_KEY, 'onboarding'], next.data);
      setCur(Math.min(steps.length - 1, i + 1));
      setSkipping(false);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Page>
      <section className="hero fade-in" data-testid="ten-onboarding">
        <div className="flex flex-col md:flex-row md:items-center gap-5">
          <Ring value={d.pct} size={110} stroke={11} color="#00ED64" track="rgba(255,255,255,.15)" label={t('ten.onb.ring')}>
            <span className="text-center leading-tight"><span className="block text-[22px] font-bold" data-testid="ten-onb-pct">{nf.format(d.pct)}%</span><span className="block text-[11px] text-[#A8B3BC]">{t('ten.onb.setUp')}</span></span>
          </Ring>
          <div className="flex-1">
            <h2 className="text-[24px] font-bold">{t('ten.onb.welcome', { name })}</h2>
            <p className="text-[#A8B3BC] mt-1" data-testid="ten-onb-count">{t('ten.onb.progress', { a: nf.format(d.done), b: nf.format(d.total) })}</p>
          </div>
        </div>
      </section>
      <div className="grid grid-cols-1 lg:grid-cols-[300px_1fr] gap-4 mt-4">
        <nav className="card p-2 h-fit" aria-label={t('ten.onb.steps')}>
          <ol>
            {steps.map((s, n) => {
              const complete = isComplete(s);
              return (
                <li key={s.key}>
                  <button type="button" className={cn('w-full flex items-center gap-3 p-3 rounded-xl text-start', n === i ? 'bg-[var(--brand-soft)]' : 'hover:bg-[var(--surface-2)]')}
                    aria-current={n === i ? 'step' : undefined} onClick={() => setCur(n)} data-testid="ten-onb-step" data-step={s.key} data-status={s.status}>
                    <span className="w-8 h-8 rounded-full grid place-items-center text-[12px] font-bold shrink-0"
                      style={complete ? { background: 'var(--success)', color: '#fff' } : n === i ? { background: 'var(--brand)', color: '#fff' } : { background: 'var(--surface-3)' }}>
                      {complete ? <Check className="ic" aria-label={t(`ten.onb.st.${s.status}`)} /> : nf.format(n + 1)}
                    </span>
                    <span className="min-w-0"><span className="block font-semibold text-[13.5px]">{t(`ten.onb.s.${s.key}`)}</span><span className="block text-[11.5px] muted">{t(`ten.onb.s.${s.key}D`)}</span></span>
                  </button>
                </li>
              );
            })}
          </ol>
        </nav>
        <Card>
          <div className="card-h">
            <span className="tile t-navy" aria-hidden><Icon className="ic" /></span>
            <div className="flex-1 min-w-0"><h3 className="card-title">{t(`ten.onb.s.${step.key}`)}</h3><div className="card-sub">{t(`ten.onb.s.${step.key}D`)}</div></div>
            <Chip tone={step.status === 'done' ? 'green' : step.status === 'skipped' ? 'grey' : 'amber'} data-testid="ten-onb-status">{t(`ten.onb.st.${step.status}`)}</Chip>
          </div>
          <div className="card-b !p-6 flex flex-col gap-4" data-testid="ten-onb-body">
            {step.key === 'admin' && (
              <div className="grid sm:grid-cols-2 gap-4">
                <Field label={t('ten.onb.adminName')}>{(id) => <Input id={id} readOnly value={d.admin?.name ?? '—'} />}</Field>
                <Field label={t('ten.onb.adminEmail')}>{(id) => <Input id={id} readOnly dir="ltr" value={d.admin?.email ?? '—'} />}</Field>
              </div>
            )}
            {step.key === 'languages' && (
              <div className="flex flex-col gap-3">
                <div className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]"><Check className="ic c-success" aria-hidden /><span className="font-semibold" lang="en">{t('ten.onb.langEn')}</span><Chip tone="navy" dot={false} className="ms-auto">{t('ten.onb.default')}</Chip></div>
                <div className="flex items-center gap-3 p-3 rounded-xl border border-[var(--border)]"><Check className="ic c-success" aria-hidden /><span className="font-semibold" lang="ar" dir="rtl">{t('ten.onb.langAr')}</span><Chip tone="teal" dot={false} className="ms-auto" data-testid="ten-onb-rtl">{t('ten.onb.rtl')}</Chip></div>
              </div>
            )}
            {step.key === 'branding' && (
              <div className="flex items-center gap-4">
                <div className="w-20 h-20 rounded-2xl grid place-items-center text-white text-3xl font-bold" style={{ background: '#00684A' }} aria-hidden>{name.slice(0, 1)}</div>
                <div className="flex-1">
                  <Link to="/$page" params={{ page: 'branding' }} className="btn btn-secondary">{t('ten.onb.upload')}</Link>
                  <div className="text-[12px] muted mt-2">{t('ten.onb.logoHelp')}</div>
                </div>
              </div>
            )}
            {step.key === 'sso' && (
              <>
                <div className="grid sm:grid-cols-3 gap-3">
                  {['Microsoft Entra ID', 'Okta', 'Google Workspace'].map((p) => (
                    <Link key={p} to="/$page" params={{ page: 'security' }} search={{ section: 'idp' }} className="option-card" data-testid="ten-onb-idp">
                      <KeyRound className="ic c-brand" aria-hidden /><div className="font-bold mt-2 text-[13.5px]" lang="en">{p}</div><div className="text-[11.5px] muted" dir="ltr">{t('ten.onb.ssoProtocols')}</div>
                    </Link>
                  ))}
                </div>
                <p className="text-[12.5px] muted">{t('ten.onb.ssoAuto')}</p>
              </>
            )}
            {step.key === 'org_data' && (
              <>
                <div className="grid sm:grid-cols-3 gap-3">
                  {[['Workday', 'hr-sync'], ['SAP SuccessFactors', 'hr-sync'], ['CSV / SFTP', 'import-center']].map(([p, page]) => (
                    <Link key={p} to="/$page" params={{ page: page! }} className="option-card"><Building2 className="ic c-teal" aria-hidden /><div className="font-bold mt-2 text-[13.5px]" lang="en">{p}</div></Link>
                  ))}
                </div>
                <p className="text-[12.5px] muted">{t('ten.onb.orgAuto')}</p>
              </>
            )}
            {step.key === 'frameworks' && (
              <>
                <p className="text-[13px] muted">{t('ten.onb.fwHelp')}</p>
                <Link to="/frameworks/import" className="btn btn-secondary self-start"><FileUp className="ic" aria-hidden />{t('ten.onb.importFw')}</Link>
              </>
            )}
            {step.status === 'skipped' && step.skipReason && <p className="text-[12.5px] muted">{t('ten.onb.skippedBecause', { reason: step.skipReason })}</p>}
          </div>
          <div className="sticky-bar">
            <Button variant="ghost" onClick={() => setCur(Math.max(0, i - 1))} disabled={i === 0}>{t('ten.onb.back')}</Button>
            <div className="flex gap-2">
              {step.status === 'pending' && <Button variant="ghost" onClick={() => setSkipping(true)} data-testid="ten-onb-skip">{t('ten.onb.skip')}</Button>}
              <Button disabled={busy} onClick={() => (step.status === 'pending' ? void mark('done') : setCur(Math.min(steps.length - 1, i + 1)))} data-testid="ten-onb-save">{t('ten.onb.saveNext')}</Button>
            </div>
          </div>
        </Card>
      </div>
      <SkipModal open={skipping} onClose={() => setSkipping(false)} onSkip={(r) => void mark('skipped', r)} busy={busy} />
    </Page>
  );
}

function SkipModal({ open, onClose, onSkip, busy }: { open: boolean; onClose: () => void; onSkip: (reason: string) => void; busy: boolean }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState('');
  const ok = reason.trim().length >= 3;
  return (
    <Modal open={open} onOpenChange={(o) => { if (!o) onClose(); }} title={t('ten.onb.skipT')} description={t('ten.onb.skipD')} closeLabel={t('common.cancel')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button><Button disabled={!ok || busy} onClick={() => onSkip(reason.trim())} data-testid="ten-onb-skip-confirm">{t('ten.onb.skip')}</Button></>}>
      <Field label={t('ten.onb.skipReason')} required>{(id) => <Textarea id={id} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="ten-onb-skip-reason" />}</Field>
    </Modal>
  );
}
