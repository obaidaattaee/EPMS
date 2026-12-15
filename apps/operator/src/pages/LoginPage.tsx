import { KeyRound, ServerCog, ShieldAlert } from 'lucide-react';
import { applyLang, useTranslation } from '@epms/i18n';
import { Button, Callout, Card } from '@epms/ui';

/** Operator sign-in (separate realm, MFA required). The BFF runs the OIDC flow; the browser never holds tokens. */
export function LoginPage({ reason }: { reason?: 'mfa_required' | 'signed_out' | 'error' }) {
  const { t, i18n } = useTranslation();
  const ar = i18n.language === 'ar';
  const back = window.location.pathname.startsWith('/login') ? '/tenants' : window.location.pathname + window.location.search;
  const href = `/operator-bff/login?returnUrl=${encodeURIComponent(back)}`;
  if (typeof document !== 'undefined') document.title = `${t('op.login.title')} · ${t('app.operator')}`;
  return (
    <main id="main" className="min-h-screen grid place-items-center p-4 bg-[var(--bg)]">
      <Card className="w-full max-w-[420px] p-8 flex flex-col gap-5" data-testid="op-login">
        <div className="flex items-center gap-3">
          <div className="w-11 h-11 rounded-xl grid place-items-center bg-primary" aria-hidden><ServerCog className="text-teal-deep w-6 h-6" /></div>
          <div><h1 className="font-bold text-[20px]">{t('op.login.title')}</h1><p className="muted text-[13px]">{t('op.login.sub')}</p></div>
        </div>
        {reason === 'mfa_required' && <Callout icon={<ShieldAlert className="ic c-warning" />}><span data-testid="op-mfa">{t('op.login.mfa')}</span></Callout>}
        {reason === 'signed_out' && <Callout><span>{t('op.login.signedOut')}</span></Callout>}
        {reason === 'error' && <Callout icon={<ShieldAlert className="ic c-danger" />}><span>{t('op.login.error')}</span></Callout>}
        <a className="btn btn-primary w-full justify-center" href={href} data-testid="op-signin"><KeyRound className="ic" aria-hidden />{t('op.login.cta')}</a>
        <p className="text-[12px] muted">{t('op.login.note')}</p>
        <Button variant="ghost" size="sm" lang={ar ? 'en' : 'ar'} onClick={() => applyLang(ar ? 'en' : 'ar')}>{t('hdr.lang')}</Button>
      </Card>
    </main>
  );
}
