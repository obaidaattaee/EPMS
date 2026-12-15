import { useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { Check, KeyRound, LogOut, Menu, Monitor, Moon, Search, Sparkles, Sun, User } from 'lucide-react';
import { applyLang, useTranslation } from '@epms/i18n';
import { devIdentities, perm } from '@epms/permissions';
import { Avatar, Button, DropdownMenu, IconButton, cn } from '@epms/ui';
import { REAL_SIGN_IN, useDisplayName, useRoleNames, useSession } from '../lib/session';
import type { ThemePref } from '../lib/theme';
import { devTools } from '../lib/env';
import { NotificationBell } from '../modules/ntf/components';
import { useTenantSwitchSection } from '../modules/ten/TenantSwitch';

export interface HeaderProps {
  title: string;
  onMenu: () => void;
  onOpenPalette: () => void;
  theme: { pref: ThemePref; resolved: 'light' | 'dark'; setPref: (p: ThemePref) => void };
}

export function Header({ title, onMenu, onOpenPalette, theme }: HeaderProps) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const { me, can, flags, devUser, setDevUser, signOut } = useSession();
  const [q, setQ] = useState('');
  const ar = i18n.language === 'ar';
  const name = useDisplayName();
  const roleNames = useRoleNames();
  const showSearch = can(perm('doc.view_published'));
  const showAi = flags['ai.assistant'] === true && can(perm('ai.qa'));
  const isDev = devTools;
  const orgSwitch = useTenantSwitchSection();

  const themeItems = ([['light', Sun, 'hdr.themeLight'], ['dark', Moon, 'hdr.themeDark'], ['system', Monitor, 'hdr.themeSystem']] as const)
    .map(([id, Icon, key]) => ({ id, label: t(key), icon: <Icon />, checked: theme.pref === id, onSelect: () => theme.setPref(id) }));

  return (
    <header className="topbar sticky top-0 z-30 h-16 flex items-center gap-1 sm:gap-2 px-3 lg:px-6">
      <IconButton header label={t('hdr.menu')} className="lg:hidden" onClick={onMenu} aria-controls="sidebar"><Menu /></IconButton>
      <h1 className="font-bold text-[16px] lg:text-[17px] truncate min-w-0 me-1 sm:me-2" title={title} data-testid="page-title">{title}</h1>
      <div className="flex-1" />
      {showSearch && (
        <form role="search" className="search-box hidden md:flex w-[340px] xl:w-[420px]"
          onSubmit={(e) => { e.preventDefault(); if (q.trim()) void navigate({ to: '/search', search: { q: q.trim() } }); }}>
          <Search className="ic" aria-hidden />
          <input value={q} onChange={(e) => setQ(e.target.value)} placeholder={t('hdr.search')} aria-label={t('hdr.searchShort')} />
          <button type="button" className="kbd" dir="ltr" onClick={onOpenPalette} aria-label={`⌘K ${t('cmd.placeholder')}`}>{'⌘K'}</button>
        </form>
      )}
      {showSearch && <IconButton header label={t('hdr.searchShort')} className="md:hidden" onClick={onOpenPalette}><Search /></IconButton>}
      {showAi && <Button size="sm" className="ai-glow c-violet hidden sm:inline-flex" icon={<Sparkles />}>{t('hdr.assistant')}</Button>}
      {me && <NotificationBell />}
      {/* Phones get the short label so the page title keeps its room (FS-M00-1); the full name stays the accessible name. */}
      <button type="button" className="hdr-btn !w-auto px-2 sm:px-2.5 text-[13px] font-bold" lang={ar ? 'en' : 'ar'} aria-label={t('hdr.lang')} onClick={() => applyLang(ar ? 'en' : 'ar')} data-testid="lang-toggle">
        <span className="sm:hidden" aria-hidden>{t('hdr.langShort')}</span><span className="hidden sm:inline" aria-hidden>{t('hdr.lang')}</span>
      </button>
      <DropdownMenu trigger={<IconButton header label={t('hdr.theme')} data-testid="theme-toggle">{theme.resolved === 'dark' ? <Sun /> : <Moon />}</IconButton>} sections={[{ items: themeItems }]} />
      <DropdownMenu
        className="w-[300px]"
        trigger={
          <button type="button" className="flex items-center gap-2 ps-1 pe-2 h-10 rounded-xl hover:bg-[var(--surface-3)] border border-[var(--border)]" data-testid="avatar-menu">
            {me && <Avatar name={name} seed={me.userId} size="sm" />}
            <span className="hidden xl:block text-start leading-tight">
              <span className="block text-[12.5px] font-semibold">{name}</span>
              <span className="block text-[11px] muted">{roleNames[0] ?? ''}</span>
            </span>
          </button>
        }
        sections={[
          ...(isDev ? [{
            label: t('hdr.devIdentity'),
            items: [...devIdentities.map((d) => ({
              id: d.id,
              checked: d.id === devUser,
              icon: d.id === devUser ? <Check /> : <span />,
              label: (
                <span className="flex items-center gap-2 min-w-0" data-identity={d.id}>
                  <Avatar name={ar ? d.nameAr : d.nameEn} seed={d.id} size="sm" />
                  <span className="min-w-0"><span className={cn('block truncate font-semibold')}>{ar ? d.nameAr : d.nameEn}</span><span className="block text-[11.5px] muted truncate">{d.roles.map((r) => t(`role.${r}`)).join(' · ')}</span></span>
                </span>
              ),
              onSelect: () => setDevUser(d.id),
            })), {
              id: 'real-sign-in',
              checked: devUser === REAL_SIGN_IN,
              icon: devUser === REAL_SIGN_IN ? <Check /> : <KeyRound />,
              label: <span data-identity="real">{t('hdr.devRealSignIn')}</span>,
              onSelect: () => setDevUser(REAL_SIGN_IN),
            }],
          }] : []),
          ...(orgSwitch ? [orgSwitch] : []),
          { items: [
            { id: 'profile', label: t('hdr.profile'), icon: <User />, onSelect: () => void navigate({ to: '/$page', params: { page: 'profile' } }) },
            { id: 'signout', label: t('hdr.signout'), icon: <LogOut className="flip-rtl" />, danger: true, onSelect: () => void signOut() },
          ] },
        ]}
      />
    </header>
  );
}
