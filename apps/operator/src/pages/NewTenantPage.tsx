import { useEffect, useState } from 'react';
import { Building, Building2, CheckCircle2, Loader2, Lock, Server, XCircle } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Button, Callout, Card, Field, Input, ScreenState, Select, Stepper, cn } from '@epms/ui';
import { api, OpApiError } from '../lib/api';
import { planName, useFormat } from '../lib/format';
import { Link, navigate } from '../lib/router';
import { invalidate, useQuery } from '../lib/query';
import { checkSubdomain, isEmail } from '../lib/subdomain';
import type { Edition, Paged, Plan, Provisioning, Region, TenantRow } from '../lib/types';
import { useErrorToast } from './common';

const STEPS = ['org', 'region', 'plan', 'domain', 'confirm'] as const;
const EDITIONS: { key: Edition; icon: typeof Building; tone: string }[] = [
  { key: 'shared', icon: Building2, tone: 't-navy' }, { key: 'dedicated', icon: Server, tone: 't-violet' }, { key: 'onprem', icon: Building, tone: 't-green' },
];
const FLAG: Record<string, string> = { ksa: '🇸🇦', uae: '🇦🇪', eu: '🇪🇺' };
/** The tenant base domain as the API reports it on tenant hosts ("nour.epms.example" → "epms.example"). */
export function useBaseDomain() {
  const q = useQuery<Paged<TenantRow>>('/tenants?limit=1');
  const row = q.data?.items[0];
  return row && row.host.startsWith(`${row.slug}.`) ? row.host.slice(row.slug.length + 1) : 'epms.example';
}

interface Form { nameEn: string; nameAr: string; legalEntity: string; primaryContactEmail: string; defaultLanguage: 'en' | 'ar'; region: string; edition: Edition; planId: string; subdomain: string; adminEmail: string }
const EMPTY: Form = { nameEn: '', nameAr: '', legalEntity: '', primaryContactEmail: '', defaultLanguage: 'en', region: '', edition: 'shared', planId: '', subdomain: '', adminEmail: '' };

type Availability = { state: 'idle' | 'checking' | 'available' | 'taken' | 'reserved' | 'invalid' };

/** Step errors (null when the step can move on). */
export function stepErrors(step: number, f: Form, availability: Availability['state']): Partial<Record<keyof Form, string>> {
  const e: Partial<Record<keyof Form, string>> = {};
  if (step === 0) {
    if (!f.nameEn.trim()) e.nameEn = 'op.new.required';
    if (!f.legalEntity.trim()) e.legalEntity = 'op.new.required';
    if (f.primaryContactEmail && !isEmail(f.primaryContactEmail)) e.primaryContactEmail = 'op.new.email';
  }
  if (step === 1 && !f.region) e.region = 'op.new.pickRegion';
  if (step === 2 && !f.planId) e.planId = 'op.new.pickPlan';
  if (step === 3) {
    if (availability !== 'available') e.subdomain = availability === 'taken' ? 'op.new.taken' : availability === 'reserved' ? 'op.new.reserved' : availability === 'checking' ? 'op.new.checking' : 'op.new.subInvalid';
    if (!isEmail(f.adminEmail)) e.adminEmail = 'op.new.email';
  }
  return e;
}

/** New tenant wizard (§7.1 c): five steps, live subdomain check, then a live provisioning list. */
export function NewTenantPage() {
  const { t } = useTranslation();
  const fmt = useFormat();
  const BASE_DOMAIN = useBaseDomain();
  const regions = useQuery<Region[]>('/regions');
  const plans = useQuery<Plan[]>('/plans');
  const [step, setStep] = useState(0);
  const [form, setForm] = useState<Form>(EMPTY);
  const [touched, setTouched] = useState(false);
  const [avail, setAvail] = useState<Availability['state']>('idle');
  const [busy, setBusy] = useState(false);
  const [prov, setProv] = useState<Provisioning | null>(null);
  const onError = useErrorToast();
  const set = <K extends keyof Form>(k: K, v: Form[K]) => setForm((x) => ({ ...x, [k]: v }));

  // Live availability (debounced). The client rule answers invalid/reserved at once; the API answers taken.
  useEffect(() => {
    const s = form.subdomain.trim();
    if (!s) { setAvail('idle'); return; }
    const local = checkSubdomain(s);
    if (local !== 'ok') { setAvail(local); return; }
    setAvail('checking');
    let live = true;
    const h = setTimeout(() => {
      api.get<{ available: boolean; reason: 'taken' | 'reserved' | 'invalid' | null }>(`/subdomains/${encodeURIComponent(s)}/availability`)
        .then((r) => { if (live) setAvail(r.available ? 'available' : r.reason ?? 'taken'); })
        .catch(() => { if (live) setAvail('idle'); });
    }, 300);
    return () => { live = false; clearTimeout(h); };
  }, [form.subdomain]);

  // Provisioning progress, polled until every step is done (or one fails).
  useEffect(() => {
    if (!prov || prov.steps.every((s) => s.status !== 'pending')) return;
    const h = setTimeout(() => {
      api.get<Provisioning>(`/tenants/${prov.tenantId}/provisioning`).then(setProv).catch(() => undefined);
    }, 1500);
    return () => clearTimeout(h);
  }, [prov]);

  const errors = touched ? stepErrors(step, form, avail) : {};
  const next = async () => {
    setTouched(true);
    if (Object.keys(stepErrors(step, form, avail)).length) return;
    setTouched(false);
    if (step < STEPS.length - 1) { setStep(step + 1); return; }
    setBusy(true);
    try {
      const r = await api.post<Provisioning>('/tenants', {
        nameEn: form.nameEn.trim(), nameAr: form.nameAr.trim() || null, legalEntity: form.legalEntity.trim(), primaryContactEmail: form.primaryContactEmail.trim() || form.adminEmail.trim(),
        defaultLanguage: form.defaultLanguage, region: form.region, edition: form.edition, planId: form.planId, subdomain: form.subdomain.trim(), adminEmail: form.adminEmail.trim(),
      });
      setProv(r);
      invalidate('/tenants', '/stats');
    } catch (e) {
      if (e instanceof OpApiError && (e.code === 'subdomain_taken' || e.code === 'subdomain_reserved')) { setAvail(e.code === 'subdomain_taken' ? 'taken' : 'reserved'); setStep(3); setTouched(true); }
      onError(e);
    } finally { setBusy(false); }
  };

  if (prov) {
    const done = prov.steps.every((s) => s.status === 'done');
    const failed = prov.steps.some((s) => s.status === 'failed');
    return (
      <div className="page max-w-[1100px]" data-testid="op-new-done">
        <Card className="p-8 text-center">
          {done ? <ScreenState kind="success" title={t('op.new.done')} description={t('op.new.doneD')} />
            : <div className="font-bold text-[20px] mb-2">{t(failed ? 'op.new.failed' : 'op.new.provisioning')}</div>}
          <ul className="flex flex-col gap-2 max-w-sm mx-auto text-start mt-4" aria-live="polite" data-testid="op-prov-steps">
            {prov.steps.map((s) => (
              <li key={s.key} className="flex items-center gap-2 text-[13.5px]" data-step={s.key} data-status={s.status}>
                {s.status === 'done' ? <CheckCircle2 className="ic c-success" aria-hidden /> : s.status === 'failed' ? <XCircle className="ic c-danger" aria-hidden /> : <Loader2 className="ic animate-spin muted" aria-hidden />}
                <span>{t(`op.prov.${s.key}`)}</span><span className="sr-only">{t(`op.prov.st.${s.status}`)}</span>
              </li>
            ))}
          </ul>
          <div className="flex gap-2 justify-center mt-6">
            <Link to="/tenants" className="btn btn-primary">{t('nav.tenants')}</Link>
            <Link to={`/tenants/${prov.tenantId}`} className="btn btn-secondary">{t('op.new.open')}</Link>
          </div>
        </Card>
      </div>
    );
  }

  const region = regions.data?.find((r) => r.key === form.region);
  const plan = plans.data?.find((p) => p.id === form.planId);
  const E = (k: keyof Form) => (errors[k] ? t(errors[k]!) : undefined);

  return (
    <div className="page max-w-[1100px]" data-testid="op-new">
      <Card>
        <div className="p-4 border-b border-[var(--border)]"><Stepper steps={STEPS.map((s) => <span key={s} className="hidden md:inline">{t(`op.new.s.${s}`)}</span>)} current={step} label={t('op.tenants.new')} /></div>
        {step === 0 && (
          <div className="card-b !p-6 grid sm:grid-cols-2 gap-4">
            <Field label={t('op.new.name')} required error={E('nameEn')}>{(id, d) => <Input id={id} aria-describedby={d} value={form.nameEn} onChange={(e) => set('nameEn', e.target.value)} placeholder={t('op.new.namePh')} invalid={!!errors.nameEn} data-testid="op-new-name" />}</Field>
            <Field label={t('op.new.nameAr')}>{(id) => <Input id={id} dir="rtl" lang="ar" value={form.nameAr} onChange={(e) => set('nameAr', e.target.value)} data-testid="op-new-name-ar" />}</Field>
            <Field label={t('op.new.legal')} required error={E('legalEntity')}>{(id, d) => <Input id={id} aria-describedby={d} value={form.legalEntity} onChange={(e) => set('legalEntity', e.target.value)} placeholder={t('op.new.legalPh')} invalid={!!errors.legalEntity} data-testid="op-new-legal" />}</Field>
            <Field label={t('op.new.contact')} error={E('primaryContactEmail')}>{(id, d) => <Input id={id} aria-describedby={d} type="email" dir="ltr" value={form.primaryContactEmail} onChange={(e) => set('primaryContactEmail', e.target.value)} placeholder="it.director@company.com" data-testid="op-new-contact" />}</Field>
            <Field label={t('op.new.lang')}>{(id) => <Select id={id} value={form.defaultLanguage} onChange={(e) => set('defaultLanguage', e.target.value as 'en' | 'ar')} options={[{ value: 'en', label: t('op.lang.en') }, { value: 'ar', label: t('op.lang.ar') }]} />}</Field>
          </div>
        )}
        {step === 1 && (
          <div className="card-b !p-6">
            {regions.loading ? <ScreenState kind="loading" /> : (
              <div className="grid sm:grid-cols-3 gap-3" role="radiogroup" aria-label={t('op.new.s.region')}>
                {(regions.data ?? []).map((r) => (
                  <button key={r.key} type="button" role="radio" aria-checked={form.region === r.key} className={cn('option-card text-start', form.region === r.key && 'on')} onClick={() => set('region', r.key)} data-testid={`op-region-${r.key}`}>
                    <div className="text-[26px]" aria-hidden>{FLAG[r.key] ?? '🌐'}</div>
                    <div className="font-bold mt-1">{fmt.ar ? r.nameAr : r.nameEn}</div>
                    <div className="text-[12px] muted">{fmt.ar ? `${r.cityAr} · ${r.noteAr}` : `${r.cityEn} · ${r.noteEn}`}</div>
                  </button>
                ))}
              </div>
            )}
            {errors.region && <p className="help c-danger mt-2" role="alert">{t(errors.region)}</p>}
            <Callout className="mt-4 text-[13px]" icon={<Lock className="c-warning" />}>{t('op.new.immutable')}</Callout>
          </div>
        )}
        {step === 2 && (
          <div className="card-b !p-6 flex flex-col gap-5">
            <div className="grid sm:grid-cols-3 gap-3" role="radiogroup" aria-label={t('op.col.edition')}>
              {EDITIONS.map((e) => {
                const Icon = e.icon;
                return (
                  <button key={e.key} type="button" role="radio" aria-checked={form.edition === e.key} className={cn('option-card text-start', form.edition === e.key && 'on')} onClick={() => set('edition', e.key)} data-testid={`op-edition-${e.key}`}>
                    <span className={cn('tile', e.tone)} aria-hidden><Icon className="ic" /></span>
                    <div className="font-bold mt-2">{t(`op.ed.${e.key}`)}</div><div className="text-[12px] muted">{t(`op.ed.${e.key}D`)}</div>
                  </button>
                );
              })}
            </div>
            <div className="grid sm:grid-cols-3 gap-3" role="radiogroup" aria-label={t('op.col.plan')}>
              {(plans.data ?? []).filter((p) => p.isActive).map((p) => (
                <button key={p.id} type="button" role="radio" aria-checked={form.planId === p.id} className={cn('option-card text-center', form.planId === p.id && 'on')} onClick={() => set('planId', p.id)} data-testid={`op-plan-${p.code}`}>
                  <div className="font-bold">{planName(p, fmt.ar)}</div>
                  <div className="text-[12px] muted">{p.userLimit === null ? t('op.plan.unlimited') : t('op.plan.upTo', { n: fmt.num(p.userLimit) })}</div>
                </button>
              ))}
            </div>
            {errors.planId && <p className="help c-danger" role="alert">{t(errors.planId)}</p>}
          </div>
        )}
        {step === 3 && (
          <div className="card-b !p-6 grid sm:grid-cols-2 gap-4">
            <Field label={t('op.new.sub')} required error={E('subdomain')}>
              {(id, d) => (
                <div>
                  <div className="flex items-center gap-2" dir="ltr">
                    <Input id={id} aria-describedby={d} dir="ltr" value={form.subdomain} onChange={(e) => set('subdomain', e.target.value.toLowerCase())} invalid={!!errors.subdomain || avail === 'taken' || avail === 'reserved'} autoComplete="off" data-testid="op-new-sub" />
                    <span className="muted text-[13px] whitespace-nowrap">.{BASE_DOMAIN}</span>
                  </div>
                  <div aria-live="polite" className="text-[12.5px] mt-1" data-testid="op-sub-status" data-state={avail}>
                    {avail === 'available' && <span className="c-success">{t('op.new.available')}</span>}
                    {avail === 'taken' && <span className="c-danger">{t('op.new.taken')}</span>}
                    {avail === 'reserved' && <span className="c-danger">{t('op.new.reserved')}</span>}
                    {avail === 'invalid' && form.subdomain && <span className="c-danger">{t('op.new.subInvalid')}</span>}
                    {avail === 'checking' && <span className="muted">{t('op.new.checking')}</span>}
                  </div>
                </div>
              )}
            </Field>
            <Field label={t('op.new.admin')} required error={E('adminEmail')} help={t('op.new.adminH')}>
              {(id, d) => <Input id={id} aria-describedby={d} type="email" dir="ltr" value={form.adminEmail} onChange={(e) => set('adminEmail', e.target.value)} placeholder="admin@company.com" invalid={!!errors.adminEmail} data-testid="op-new-admin" />}
            </Field>
          </div>
        )}
        {step === 4 && (
          <div className="card-b !p-6">
            <div className="grid sm:grid-cols-2 gap-3" data-testid="op-new-summary">
              {[
                ['op.new.sm.tenant', form.nameEn],
                ['op.col.region', region ? (fmt.ar ? region.nameAr : region.nameEn) : form.region],
                ['op.col.edition', t(`op.ed.${form.edition}`)],
                ['op.col.plan', plan ? planName(plan, fmt.ar) : ''],
              ].map(([k, v]) => <div key={k} className="p-4 rounded-2xl bg-[var(--surface-2)]"><div className="text-[12px] muted">{t(k!)}</div><div className="font-bold">{v}</div></div>)}
              <div className="p-4 rounded-2xl bg-[var(--surface-2)] sm:col-span-2"><div className="text-[12px] muted">{t('op.new.sub')}</div><div className="font-bold"><span className="ltr">{form.subdomain}.{BASE_DOMAIN}</span></div></div>
            </div>
          </div>
        )}
        <div className="sticky-bar">
          <Button variant="ghost" onClick={() => (step > 0 ? setStep(step - 1) : navigate('/tenants'))} data-testid="op-new-back">{t(step > 0 ? 'op.back' : 'op.cancel')}</Button>
          <Button onClick={() => void next()} disabled={busy || (step === 3 && avail !== 'available')} data-testid="op-new-next">{t(step === STEPS.length - 1 ? 'op.new.create' : 'op.next')}</Button>
        </div>
      </Card>
    </div>
  );
}
