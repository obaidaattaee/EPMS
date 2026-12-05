import { useCallback, useMemo, useState, type ReactNode } from 'react';
import { useNavigate, useRouterState } from '@tanstack/react-router';
import { useTranslation } from '@epms/i18n';
import { CommandPalette, DirectionProvider, Toaster, useCommandShortcut } from '@epms/ui';
import { useSession } from '../lib/session';
import { useTheme } from '../lib/theme';
import { Header } from './Header';
import { Sidebar } from './Sidebar';
import { ModalHost } from './modals';
import { itemForPage, visibleNav } from './nav';

const SYSTEM_TITLES: Record<string, string> = { 'user-import': 'uimp.title', '403': 'state.noaccess.t', search: 'nav.search', profile: 'nav.profile', notifications: 'nav.notifications' };

export function usePageTitleKey(): string {
  const path = useRouterState({ select: (s) => s.location.pathname });
  const [, first = '', second = ''] = path.split('/');
  if (first === 'dev') return second === 'sample' ? 'sample.title' : 'dk.title';
  return (first === 'user-import' ? undefined : itemForPage(first)?.labelKey) ?? SYSTEM_TITLES[first] ?? 'state.notfound.t';
}

/** Pages without the app chrome (sign-in): direction, toasts and the title only. */
export function BareShell({ children }: { children: ReactNode }) {
  const { t, i18n } = useTranslation();
  const dir = i18n.language === 'ar' ? 'rtl' : 'ltr';
  if (typeof document !== 'undefined') document.title = `${t('login.title')} · ${t('app.name')}`;
  return (
    <DirectionProvider dir={dir}>
      {children}
      <Toaster dir={dir} />
    </DirectionProvider>
  );
}

export function AppShell({ children }: { children: ReactNode }) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const { permissions, flags } = useSession();
  const theme = useTheme();
  const [menu, setMenu] = useState(false);
  const [palette, setPalette] = useState(false);
  const openPalette = useCallback(() => setPalette(true), []);
  useCommandShortcut(openPalette);
  const dir = i18n.language === 'ar' ? 'rtl' : 'ltr';
  const title = t(usePageTitleKey());
  if (typeof document !== 'undefined') document.title = `${title} · ${t('app.name')}`;

  const commands = useMemo(() => visibleNav(permissions, flags).flatMap((g) => g.items).map((it) => {
    const Icon = it.icon;
    return { id: it.id, label: t(it.labelKey), icon: <Icon />, onSelect: () => void navigate({ to: '/$page', params: { page: it.id } }) };
  }), [permissions, flags, t, navigate]);

  return (
    <DirectionProvider dir={dir}>
      <a href="#main" className="skip-link">{t('app.skip')}</a>
      <div className="min-h-screen">
        <Sidebar mobileOpen={menu} onMobileOpenChange={setMenu} />
        <div className="lg:ps-[264px] min-h-screen flex flex-col">
          <Header title={title} onMenu={() => setMenu(true)} onOpenPalette={openPalette} theme={theme} />
          <main id="main" tabIndex={-1} className="flex-1 outline-none">{children}</main>
        </div>
      </div>
      <CommandPalette open={palette} onOpenChange={setPalette} items={commands} groupLabel={t('cmd.pages')} placeholder={t('cmd.placeholder')}
        emptyText={t('cmd.empty')} searchLabel={(q) => t('cmd.searchFor', { q })} onSearch={(q) => void navigate({ to: '/search', search: { q } })} />
      <ModalHost />
      <Toaster dir={dir} />
    </DirectionProvider>
  );
}
