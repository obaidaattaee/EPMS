import { useState, type FormEvent } from 'react';
import { ArrowRight, Moon, ShieldCheck, Sun } from 'lucide-react';
import { applyLang, useTranslation } from '@epms/i18n';
import { Button, Field, Input } from '@epms/ui';
import { useTheme } from '../lib/theme';
import { ProductHero } from '../modules/iam/pages/LoginPage';

/** A tenant subdomain: letters, digits and inner hyphens (the same shape the API accepts). */
export const TENANT_SLUG = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/;

/** The product domain: this host, or this host without its first label when that label named an unknown organization. */
export function baseHostname(hostname: string, unknownTenant: boolean): string {
  return unknownTenant && hostname.includes('.') ? hostname.slice(hostname.indexOf('.') + 1) : hostname;
}

/** The organization's sign-in page: <scheme>//<slug>.<product domain>[:port]/login. */
export function tenantLoginUrl(slug: string, base: string, loc: Pick<Location, 'protocol' | 'port'> = window.location): string {
  return `${loc.protocol}//${slug}.${base}${loc.port ? `:${loc.port}` : ''}/login`;
}

/**
 * The address without an organization (localhost, or the bare product domain): every organization has its own subdomain,
 * so this page asks which one and sends the visitor there. It never lists organizations (no tenant enumeration).
 */
export function LandingPage({ unknownTenant = false }: { unknownTenant?: boolean }) {
  const { t, i18n } = useTranslation();
  const base = baseHostname(window.location.hostname, unknownTenant);
  const baseHost = `${base}${window.location.port ? `:${window.location.port}` : ''}`;
  const theme = useTheme();
  const ar = i18n.language === 'ar';
  const [slug, setSlug] = useState('');
  const [invalid, setInvalid] = useState(false);

  const submit = (e: FormEvent) => {
    e.preventDefault();
    const value = slug.trim().toLowerCase();
    if (!TENANT_SLUG.test(value)) { setInvalid(true); return; }
    window.location.assign(tenantLoginUrl(value, base));
  };

  return (
    <div className="min-h-screen grid lg:grid-cols-[1.05fr_1fr]">
      <ProductHero />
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

        <div className="w-full max-w-[460px] mx-auto my-auto py-8" data-testid="landing">
          <h1 className="text-[26px] font-bold">{t('landing.title')}</h1>
          <p className="text-2 mt-2 mb-6">{t('landing.lead')}</p>
          {unknownTenant && (
            <div role="alert" className="callout mb-4 c-danger" data-testid="landing-unknown">{t('landing.unknown', { address: window.location.host })}</div>
          )}
          <form onSubmit={submit} noValidate className="flex flex-col gap-4">
            <Field label={t('landing.slug')} required help={t('landing.help', { host: baseHost })} error={invalid ? t('landing.invalid') : undefined}>
              {(id, d) => (
                <div className="flex items-center gap-2" dir="ltr">
                  <Input id={id} aria-describedby={d} value={slug} invalid={invalid} autoFocus autoComplete="organization" spellCheck={false}
                    placeholder={t('landing.ph')} onChange={(e) => { setSlug(e.target.value); setInvalid(false); }} data-testid="landing-slug" />
                  <span className="muted text-[13.5px] whitespace-nowrap">.{baseHost}</span>
                </div>
              )}
            </Field>
            <Button type="submit" variant="primary" className="w-full justify-center" data-testid="landing-continue">
              {t('landing.continue')}<ArrowRight className="ic rtl:-scale-x-100" aria-hidden />
            </Button>
          </form>
        </div>
      </main>
    </div>
  );
}
