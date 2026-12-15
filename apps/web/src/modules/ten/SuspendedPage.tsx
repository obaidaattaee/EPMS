import { PauseCircle } from 'lucide-react';
import { applyLang, useTranslation } from '@epms/i18n';
import { Button, Card, DirectionProvider } from '@epms/ui';

/** M19 §7.2 k: every tenant user sees this while the organization is suspended (API answers 403 tenant_suspended). Data is untouched. */
export function SuspendedPage() {
  const { t, i18n } = useTranslation();
  const ar = i18n.language === 'ar';
  if (typeof document !== 'undefined') document.title = `${t('ten.susp.title')} · ${t('app.name')}`;
  return (
    <DirectionProvider dir={ar ? 'rtl' : 'ltr'}>
      <main id="main" className="min-h-screen grid place-items-center p-4" data-testid="tenant-suspended">
        <Card className="max-w-lg w-full p-8 text-center flex flex-col items-center gap-3">
          <span className="tile lg t-amber" aria-hidden><PauseCircle className="ic" /></span>
          <h1 className="text-[22px] font-bold">{t('ten.susp.title')}</h1>
          <p className="muted">{t('ten.susp.body')}</p>
          <Button variant="ghost" size="sm" lang={ar ? 'en' : 'ar'} onClick={() => applyLang(ar ? 'en' : 'ar')}>{t('hdr.lang')}</Button>
        </Card>
      </main>
    </DirectionProvider>
  );
}
