import { Activity, KeyRound, Layers, ServerCog, Building2 } from 'lucide-react';
import { useState } from 'react';
import { applyLang, useTranslation } from '@epms/i18n';
import { Card, DirectionProvider, ScreenState, cn } from '@epms/ui';

const ITEMS = [
  { id: 'tenants', icon: Building2 },
  { id: 'plans', icon: Layers },
  { id: 'health', icon: Activity },
  { id: 'access', icon: KeyRound },
] as const;

/** Operator console shell (platform staff, no tenant context). Screens arrive in M19. */
export function App() {
  const { t, i18n } = useTranslation();
  const [page, setPage] = useState<(typeof ITEMS)[number]['id']>('tenants');
  const ar = i18n.language === 'ar';
  return (
    <DirectionProvider dir={ar ? 'rtl' : 'ltr'}>
      <a href="#main" className="skip-link">{t('app.skip')}</a>
      <aside className="sidebar fixed inset-y-0 start-0 w-[264px] flex flex-col">
        <div className="flex items-center gap-3 px-5 h-16 border-b border-white/5">
          <div className="w-9 h-9 rounded-xl grid place-items-center bg-primary" aria-hidden><ServerCog className="text-teal-deep w-5 h-5" /></div>
          <div><div className="text-white font-bold text-[15px]">{t('app.name')}</div><div className="text-[11.5px] text-[#A8B3BC]">{t('app.operator')}</div></div>
        </div>
        <nav className="py-2" aria-label={t('nav.label')}>
          <div className="nav-group">{t('g.platform')}</div>
          {ITEMS.map(({ id, icon: Icon }) => (
            <button key={id} type="button" className={cn('nav-item w-[calc(100%-16px)]', page === id && 'active')} aria-current={page === id ? 'page' : undefined} onClick={() => setPage(id)}>
              <Icon className="ic" aria-hidden /><span>{t(`nav.${id}`)}</span>
            </button>
          ))}
        </nav>
      </aside>
      <div className="ps-[264px] min-h-screen flex flex-col">
        <header className="topbar sticky top-0 h-16 flex items-center gap-2 px-6">
          <h1 className="font-bold text-[17px] flex-1">{t(`nav.${page}`)}</h1>
          <button type="button" className="hdr-btn !w-auto px-2.5 text-[13px] font-bold" onClick={() => applyLang(ar ? 'en' : 'ar')}>{t('hdr.lang')}</button>
        </header>
        <main id="main" className="page w-full"><Card><ScreenState kind="empty" title={t(`nav.${page}`)} description={t('page.placeholder')} /></Card></main>
      </div>
    </DirectionProvider>
  );
}
