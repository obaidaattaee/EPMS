import { useState, type ReactNode } from 'react';
import { Activity, Building2, KeyRound, Layers, LogOut, Menu, Monitor, Moon, ServerCog, Sun, X } from 'lucide-react';
import { applyLang, i18n, useTranslation } from '@epms/i18n';
import { Avatar, DropdownMenu, IconButton, cn, toast } from '@epms/ui';
import { Link } from '../lib/router';
import { request } from '../lib/api';
import { useQuery } from '../lib/query';
import { P, useOperator } from '../lib/session';
import { useTheme } from '../lib/theme';
import type { AccessRequest } from '../lib/types';

export const NAV = [
  { id: 'tenants', icon: Building2, labelKey: 'nav.tenants', permission: P.tenantsView },
  { id: 'plans', icon: Layers, labelKey: 'op.nav.plans', permission: P.tenantsView },
  { id: 'health', icon: Activity, labelKey: 'op.nav.health', permission: P.healthView },
  { id: 'access', icon: KeyRound, labelKey: 'op.nav.access', permission: P.accessRequest },
] as const;

function PendingBadge() {
  const { t } = useTranslation();
  const q = useQuery<AccessRequest[]>('/access-requests', { refetchMs: 60_000 });
  const n = q.data?.filter((r) => r.status === 'pending').length ?? 0;
  return n ? <span className="badge" data-testid="nav-badge" aria-label={t('op.nav.pending', { count: n })}>{n > 99 ? '99+' : n}</span> : null;
}

function SidebarContent({ section, onNavigate }: { section: string; onNavigate?: () => void }) {
  const { t } = useTranslation();
  const { me, can } = useOperator();
  return (
    <>
      <div className="flex items-center gap-3 px-5 h-16 shrink-0 border-b border-white/5">
        <div className="w-9 h-9 rounded-xl grid place-items-center bg-primary" aria-hidden><ServerCog className="text-teal-deep w-5 h-5" /></div>
        <div><div className="text-white font-bold text-[15px]">{t('app.name')}</div><div className="text-[11.5px] text-[#A8B3BC]">{t('app.operator')}</div></div>
      </div>
      <nav className="flex-1 overflow-y-auto py-2" aria-label={t('nav.label')}>
        <div className="nav-group">{t('g.platform')}</div>
        {NAV.filter((n) => can(n.permission)).map(({ id, icon: Icon, labelKey }) => (
          <Link key={id} to={`/${id}`} className={cn('nav-item', section === id && 'active')} aria-current={section === id ? 'page' : undefined} onClick={onNavigate} data-nav={id}>
            <Icon className="ic" aria-hidden /><span className="truncate">{t(labelKey)}</span>
            {id === 'access' && <PendingBadge />}
          </Link>
        ))}
      </nav>
      <div className="p-3 border-t border-white/5">
        <div className="flex items-center gap-3 p-2 rounded-xl">
          <Avatar name={t('op.avatar')} seed={me.id} />
          <span className="min-w-0">
            <span className="block text-white text-[13px] font-semibold truncate">{t('op.avatar')}</span>
            <span className="block text-[11.5px] text-[#A8B3BC] truncate">{me.name}</span>
          </span>
        </div>
      </div>
    </>
  );
}

export async function signOut() {
  try {
    const r = await request<{ logoutUrl?: string }>('/operator-bff/logout', { method: 'POST', body: {} });
    window.location.assign(r?.logoutUrl || '/login?signedOut=1');
  } catch {
    toast.error(i18n.t('hdr.signoutFailed'));
  }
}

/** Operator console chrome (§7.1): one "Platform" group, no tenant name, assistant or tenant notifications. */
export function Shell({ section, title, children }: { section: string; title: string; children: ReactNode }) {
  const { t, i18n: inst } = useTranslation();
  const { me } = useOperator();
  const theme = useTheme();
  const [menu, setMenu] = useState(false);
  const ar = inst.language === 'ar';
  if (typeof document !== 'undefined') document.title = `${title} · ${t('app.operator')}`;
  const themeItems = ([['light', Sun, 'hdr.themeLight'], ['dark', Moon, 'hdr.themeDark'], ['system', Monitor, 'hdr.themeSystem']] as const)
    .map(([id, Icon, key]) => ({ id, label: t(key), icon: <Icon />, checked: theme.pref === id, onSelect: () => theme.setPref(id) }));
  return (
    <>
      <a href="#main" className="skip-link">{t('app.skip')}</a>
      <aside className="sidebar fixed inset-y-0 start-0 w-[264px] z-50 hidden lg:flex flex-col"><SidebarContent section={section} /></aside>
      {menu && (
        <div className="lg:hidden">
          <div className="fixed inset-0 bg-black/50 z-40" onClick={() => setMenu(false)} aria-hidden />
          <aside className="sidebar fixed inset-y-0 start-0 w-[264px] max-w-[85vw] z-50 flex flex-col" role="dialog" aria-modal="true" aria-label={t('hdr.menu')}>
            <div className="absolute top-3 end-3 z-10"><IconButton label={t('hdr.closeMenu')} className="!text-[#C1CCD6]" onClick={() => setMenu(false)}><X /></IconButton></div>
            <SidebarContent section={section} onNavigate={() => setMenu(false)} />
          </aside>
        </div>
      )}
      <div className="lg:ps-[264px] min-h-screen flex flex-col">
        <header className="topbar sticky top-0 z-30 h-16 flex items-center gap-1 sm:gap-2 px-3 lg:px-6">
          <IconButton header label={t('hdr.menu')} className="lg:hidden" onClick={() => setMenu(true)}><Menu /></IconButton>
          <h1 className="font-bold text-[16px] lg:text-[17px] truncate min-w-0 flex-1" data-testid="page-title">{title}</h1>
          <button type="button" className="hdr-btn !w-auto px-2 sm:px-2.5 text-[13px] font-bold" lang={ar ? 'en' : 'ar'} aria-label={t('hdr.lang')} onClick={() => applyLang(ar ? 'en' : 'ar')} data-testid="lang-toggle">
            <span className="sm:hidden" aria-hidden>{t('hdr.langShort')}</span><span className="hidden sm:inline" aria-hidden>{t('hdr.lang')}</span>
          </button>
          <DropdownMenu trigger={<IconButton header label={t('hdr.theme')} data-testid="theme-toggle">{theme.resolved === 'dark' ? <Sun /> : <Moon />}</IconButton>} sections={[{ items: themeItems }]} />
          <DropdownMenu
            trigger={
              <button type="button" className="flex items-center gap-2 ps-1 pe-2 h-10 rounded-xl hover:bg-[var(--surface-3)] border border-[var(--border)]" data-testid="avatar-menu" aria-label={t('op.avatarMenu')}>
                <Avatar name={t('op.avatar')} seed={me.id} size="sm" />
                <span className="hidden xl:block text-start leading-tight">
                  <span className="block text-[12.5px] font-semibold">{t('op.avatar')}</span>
                  <span className="block text-[11px] muted ltr">{me.email}</span>
                </span>
              </button>
            }
            sections={[{ items: [{ id: 'signout', label: t('hdr.signout'), icon: <LogOut className="flip-rtl" />, danger: true, onSelect: () => void signOut() }] }]}
          />
        </header>
        <main id="main" tabIndex={-1} className="flex-1 outline-none">{children}</main>
      </div>
    </>
  );
}
