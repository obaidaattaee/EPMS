import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { FileText, ShieldCheck } from 'lucide-react';
import { perm } from '@epms/permissions';
import { useApiQuery } from '@epms/api-client';
import { useNavigate, useRouterState } from '@tanstack/react-router';
import { useTranslation } from '@epms/i18n';
import { CommandPalette, DirectionProvider, Toaster, useCommandShortcut } from '@epms/ui';
import { useSession } from '../lib/session';
import { useTheme } from '../lib/theme';
import { Header } from './Header';
import { Sidebar } from './Sidebar';
import { ModalHost } from './modals';
import { useNotFoundShown } from '../pages/system';
import { itemForPage, pageKeyForPath, visibleNav } from './nav';
import { controlLabel, useControlSearch } from '../modules/cmp/search';
import { QuotaBanner } from '../modules/ten/QuotaBanner';
import { ElevatedBanner } from '../modules/aud/ElevatedBanner';

const SYSTEM_TITLES: Record<string, string> = { 'user-import': 'uimp.title', '403': 'state.noaccess.t', search: 'nav.search', profile: 'nav.profile', notifications: 'nav.notifications' };

export function usePageTitleKey(): string {
  const path = useRouterState({ select: (s) => s.location.pathname });
  const notFound = useNotFoundShown();
  if (notFound) return 'state.notfound.t';
  const [, first = '', second = ''] = path.split('/');
  if (first === 'dev') return second === 'sample' ? 'sample.title' : 'dk.title';
  if (pageKeyForPath(path) === 'document') return 'nav.library';
  return (first === 'user-import' ? undefined : itemForPage(first)?.labelKey) ?? SYSTEM_TITLES[first] ?? 'state.notfound.t';
}

/** Pages without the app chrome (sign-in): direction, toasts and the title only. */
export function BareShell({ children }: { children: ReactNode }) {
  const { t, i18n } = useTranslation();
  const dir = i18n.language === 'ar' ? 'rtl' : 'ltr';
  // Public documents set their own title.
  if (typeof document !== 'undefined' && window.location.pathname.startsWith('/login')) document.title = `${t('login.title')} · ${t('app.name')}`;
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

  const suggestions = useDocumentSuggestions(palette);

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
          <QuotaBanner />
          <ElevatedBanner />
          <main id="main" tabIndex={-1} className="flex-1 outline-none">{children}</main>
        </div>
      </div>
      <CommandPalette open={palette} onOpenChange={setPalette} items={commands} groupLabel={t('cmd.pages')} placeholder={t('cmd.placeholder')}
        emptyText={t('cmd.empty')} searchLabel={(q) => t('cmd.searchFor', { q })} onSearch={(q) => void navigate({ to: '/search', search: { q } })}
        suggestions={suggestions.items} suggestionsLabel={t('lib.suggest')} onQueryChange={suggestions.setQuery} />
      <ModalHost />
      <Toaster dir={dir} />
    </DirectionProvider>
  );
}

/** ⌘K document suggestions (code + title) from /lib/search/suggest, debounced; only for people who can read documents. Plus matching controls. */
function useDocumentSuggestions(open: boolean) {
  const { i18n } = useTranslation();
  const navigate = useNavigate();
  const { can } = useSession();
  const [query, setQuery] = useState('');
  const [debounced, setDebounced] = useState('');
  useEffect(() => { const h = setTimeout(() => setDebounced(query.trim()), 200); return () => clearTimeout(h); }, [query]);
  const enabled = open && debounced.length >= 2 && can(perm('doc.view_published'));
  const res = useApiQuery<{ id: string; code: string; titleEn: string | null; titleAr: string | null }[]>(
    ['lib', 'suggest', debounced], `/lib/search/suggest?q=${encodeURIComponent(debounced)}`, { enabled, staleTime: 30_000 });
  const ar = i18n.language === 'ar';
  // Controls too (G-M15-1): a control code typed in ⌘K opens its page, for people who can see control pages.
  const controls = useControlSearch(debounced, 5, open);
  const items = useMemo(() => [
    ...(enabled ? res.data ?? [] : []).map((d) => ({
      id: d.code,
      label: `${d.code} · ${(ar ? d.titleAr ?? d.titleEn : d.titleEn ?? d.titleAr) ?? ''}`,
      icon: <FileText />,
      onSelect: () => void navigate({ to: '/documents/$code', params: { code: d.code } }),
    })),
    ...controls.map((c) => ({
      id: `control:${c.id}`, label: controlLabel(c, i18n.language), icon: <ShieldCheck />,
      onSelect: () => void navigate({ to: '/controls/$code', params: { code: c.id } }),
    })),
  ], [enabled, res.data, ar, navigate, controls, i18n.language]);
  return { items, setQuery };
}
