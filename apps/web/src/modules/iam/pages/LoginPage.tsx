import { useState } from 'react';
import { useSearch } from '@tanstack/react-router';
import { AlertTriangle, BadgeCheck, Grid3x3, KeyRound, Languages, Lock, MapPin, Moon, ShieldCheck, ShieldX, Sparkles, Sun } from 'lucide-react';
import { applyLang, useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Button, Callout, Field, Input, Skeleton } from '@epms/ui';
import { useTheme } from '../../../lib/theme';
import { TenantLogo, useTenantBranding } from '../../../shell/branding';
import type { LoginOptionsDto } from '../types';

const ERRORS = new Set(['tenant_mismatch', 'unknown_user', 'account_inactive', 'ip_not_allowed', 'idp_error', 'idp_unavailable', 'login_expired', 'session_expired', 'signed_out_elsewhere']);
const FEATURES = [
  { icon: Languages, key: 'f1' },
  { icon: BadgeCheck, key: 'f2' },
  { icon: Grid3x3, key: 'f3' },
  { icon: Sparkles, key: 'f4' },
] as const;

export interface LoginSearch { error?: string; returnUrl?: string; signedOut?: number }

/** Sends the browser to the BFF, which redirects to Keycloak. Only same-origin relative return URLs are kept. */
export function bffLoginUrl(opts: { returnUrl?: string; idp?: string; loginHint?: string; lang?: string }): string {
  const p = new URLSearchParams();
  if (opts.returnUrl && opts.returnUrl.startsWith('/') && !opts.returnUrl.startsWith('//')) p.set('returnUrl', opts.returnUrl);
  if (opts.idp) p.set('idp', opts.idp);
  if (opts.loginHint) p.set('loginHint', opts.loginHint);
  if (opts.lang) p.set('lang', opts.lang);
  const qs = p.toString();
  return `/bff/login${qs ? `?${qs}` : ''}`;
}

export function LoginPage() {
  const { t, i18n } = useTranslation();
  const search = useSearch({ strict: false }) as LoginSearch;
  const theme = useTheme();
  const branding = useTenantBranding();
  const ar = i18n.language === 'ar';
  const opts = useApiQuery<LoginOptionsDto>(['login-options'], '/bff/login-options', { staleTime: 300_000 });
  const [email, setEmail] = useState('');
  const go = (o: { idp?: string; loginHint?: string }) => window.location.assign(bffLoginUrl({ ...o, returnUrl: search.returnUrl, lang: ar ? 'ar' : 'en' }));

  const tenantName = opts.data ? (ar ? opts.data.nameAr : opts.data.nameEn) : '';
  const errorCode = search.error ? (ERRORS.has(search.error) ? search.error : 'generic') : null;
  const ipBlocked = errorCode === 'ip_not_allowed';
  const providers = opts.data?.providers ?? [];

  return (
    <div className="min-h-screen grid lg:grid-cols-[1.05fr_1fr]">
      <ProductHero region={opts.data?.region} />

      <main id="main" className="flex flex-col p-6 lg:p-12 overflow-y-auto">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-2 lg:invisible">
            <div className="w-9 h-9 rounded-xl grid place-items-center bg-[#00ED64]"><ShieldCheck className="text-[#001E2B] w-5 h-5" aria-hidden /></div>
            <span className="font-bold">{t('app.name')}</span>
          </div>
          <div className="flex gap-1">
            <button type="button" className="hdr-btn !w-auto px-3 font-bold text-[13px]" lang={ar ? 'en' : 'ar'} onClick={() => applyLang(ar ? 'en' : 'ar')} data-testid="lang-toggle">{t('hdr.lang')}</button>
            <button type="button" className="hdr-btn" aria-label={t('hdr.theme')} onClick={() => theme.setPref(theme.resolved === 'dark' ? 'light' : 'dark')}>
              {theme.resolved === 'dark' ? <Sun aria-hidden /> : <Moon aria-hidden />}
            </button>
          </div>
        </div>

        <div className="w-full max-w-[460px] mx-auto my-auto py-8">
          <div className="flex items-center gap-3 mb-6">
            <TenantLogo branding={branding} alt="" className="w-12 h-12 rounded-2xl object-contain bg-white p-1.5 border border-[var(--border)] shrink-0"
              fallback={<div className="w-12 h-12 rounded-2xl grid place-items-center text-white font-bold bg-brand" aria-hidden>{tenantName.slice(0, 1)}</div>} />
            <div>
              <div className="text-[13px] muted">{t('login.welcome')}</div>
              {opts.isPending ? <Skeleton className="h-5 w-40 mt-1" /> : <div className="font-bold text-[17px]" data-testid="tenant-name">{tenantName}</div>}
            </div>
          </div>

          {ipBlocked ? (
            <div role="alert" data-testid="ip-blocked">
              <div className="w-14 h-14 rounded-2xl grid place-items-center bg-[var(--danger-soft)] mb-4"><ShieldX className="c-danger w-7 h-7" aria-hidden /></div>
              <h1 className="text-[26px] font-bold">{t('state.noaccess.t')}</h1>
              <p className="muted mt-2">{t('login.err.ip_not_allowed')}</p>
              <Button variant="secondary" size="lg" className="w-full mt-6" onClick={() => go({})}>{t('login.retry')}</Button>
            </div>
          ) : (
            <>
              <h1 className="text-[26px] font-bold">{t('login.title')}</h1>
              <p className="muted mt-1">{t('login.subtitle')}</p>
              {search.signedOut && !errorCode && <Callout className="mt-4" icon={<BadgeCheck />}><span data-testid="signed-out">{t('login.signedOut')}</span></Callout>}
              {errorCode && (
                <div role="alert" className="mt-4 flex items-start gap-2 rounded-xl border border-[var(--danger)] bg-[var(--danger-soft)] p-3 text-[13.5px]" data-testid="login-error">
                  <AlertTriangle className="c-danger w-4 h-4 mt-0.5 shrink-0" aria-hidden /><span>{t(`login.err.${errorCode}`)}</span>
                </div>
              )}
              {opts.isPending ? <Skeleton className="h-12 w-full mt-6" /> : opts.data && !opts.data.ssoConfigured && !opts.data.localAccounts ? (
                <Callout className="mt-6" icon={<AlertTriangle />}>{t('login.notConfigured')}</Callout>
              ) : (
                <>
                  {opts.data?.ssoConfigured && (providers.length > 1 ? (
                    <div className="flex flex-col gap-2 mt-6">
                      {providers.map((p) => (
                        <Button key={p.alias} variant="primary" size="lg" className="w-full" icon={<KeyRound />} onClick={() => go({ idp: p.alias })}>{t('login.ssoWith', { name: p.displayName })}</Button>
                      ))}
                    </div>
                  ) : (
                    <Button variant="primary" size="lg" className="w-full mt-6" icon={<KeyRound />} data-testid="sso-btn" onClick={() => go({ idp: providers[0]?.alias })}>{t('login.sso')}</Button>
                  ))}
                  {opts.data?.localAccounts && (
                    <>
                      {opts.data.ssoConfigured && (
                        <div className="flex items-center gap-3 my-5 text-xs muted"><div className="divider flex-1" /><span>{t('login.or')}</span><div className="divider flex-1" /></div>
                      )}
                      <form className="flex flex-col gap-4" onSubmit={(e) => { e.preventDefault(); go({ loginHint: email.trim() || undefined }); }}>
                        <Field label={t('login.email')} help={t('login.localHint')}>
                          {(id, describedBy) => <Input id={id} aria-describedby={describedBy} type="email" autoComplete="username" dir="ltr" value={email} onChange={(e) => setEmail(e.target.value)} placeholder={t('login.emailPh')} data-testid="login-email" />}
                        </Field>
                        <Button variant="secondary" size="lg" className="w-full" type="submit" data-testid="login-continue">{t('login.continue')}</Button>
                      </form>
                    </>
                  )}
                </>
              )}
            </>
          )}
        </div>
        <div className="text-center text-xs muted">{t('login.footer')}</div>
      </main>
    </div>
  );
}

/** The product panel beside sign-in and the organization landing page (wide screens only). */
export function ProductHero({ region }: { region?: string }) {
  const { t } = useTranslation();
  return (
    <section className="hero !rounded-none !shadow-none hidden lg:flex flex-col justify-between p-12" aria-hidden={false}>
      <div className="flex items-center gap-3">
        <div className="w-11 h-11 rounded-2xl grid place-items-center bg-[#00ED64]"><ShieldCheck className="text-[#001E2B] w-6 h-6" aria-hidden /></div>
        <div><div className="font-bold text-xl">{t('app.name')}</div><div className="text-[#A8B3BC] text-sm">{t('login.brand')}</div></div>
      </div>
      <div className="max-w-xl">
        <p className="text-[40px] font-bold leading-[1.15]">{t('login.headline')}</p>
        <p className="text-[#A8B3BC] mt-4 text-[16px] leading-relaxed">{t('login.sub')}</p>
        <ul className="grid grid-cols-2 gap-3 mt-8">
          {FEATURES.map(({ icon: Icon, key }) => (
            <li key={key} className="hero-stat flex items-start gap-3">
              <Icon className="mt-0.5 c-gold w-5 h-5 shrink-0" aria-hidden />
              <div><div className="font-semibold text-[14px]">{t(`login.${key}.t`)}</div><div className="text-[12.5px] text-[#A8B3BC] mt-0.5">{t(`login.${key}.d`)}</div></div>
            </li>
          ))}
        </ul>
      </div>
      <div className="flex items-center gap-6 text-[12.5px] text-[#A8B3BC]">
        {region && <span className="flex items-center gap-2"><MapPin className="w-4 h-4" aria-hidden />{t('login.region', { region: region.toUpperCase() })}</span>}
        <span className="flex items-center gap-2"><Lock className="w-4 h-4" aria-hidden />{t('login.tls')}</span>
        <span className="flex items-center gap-2"><Languages className="w-4 h-4" aria-hidden />{t('login.langs')}</span>
      </div>
    </section>
  );
}
