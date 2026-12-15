import { Link, useRouterState } from '@tanstack/react-router';
import * as Dialog from '@radix-ui/react-dialog';
import { ShieldCheck, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Avatar, IconButton, cn } from '@epms/ui';
import { useDisplayName, useRoleNames, useSession } from '../lib/session';
import { useApiQuery } from '@epms/api-client';
import { pageKeyForPath, visibleNav } from './nav';
import type { NavItem } from './nav-types';
import { badgeText, useNavBadgePath } from './badges';
import { TenantLogo, useTenantBranding } from './branding';

/** Count badge of a nav item, polled every 60 s while its source is registered. */
function NavBadge({ path, labelKey }: { path: string; labelKey: string }) {
  const { t } = useTranslation();
  const q = useApiQuery<{ count: number }>(['nav-badge', path], path, { refetchInterval: 60_000, staleTime: 30_000 });
  const text = badgeText(q.data?.count);
  return text ? <span className="badge" data-testid="nav-badge" aria-label={t('nav.badge', { count: q.data!.count, item: t(labelKey) })}>{text}</span> : null;
}

function NavLink({ item, active, onNavigate }: { item: NavItem; active: boolean; onNavigate?: () => void }) {
  const { t } = useTranslation();
  const Icon = item.icon;
  const badgePath = useNavBadgePath(item.badgeQuery);
  return (
    <Link to="/$page" params={{ page: item.id }} className={cn('nav-item', active && 'active')} aria-current={active ? 'page' : undefined} onClick={onNavigate} data-nav={item.id}>
      <Icon className="ic" aria-hidden />
      <span className="truncate">{t(item.labelKey)}</span>
      {badgePath && <NavBadge path={badgePath} labelKey={item.labelKey} />}
    </Link>
  );
}

function SidebarContent({ onNavigate }: { onNavigate?: () => void }) {
  const { t, i18n } = useTranslation();
  const { me, permissions, flags } = useSession();
  const page = useRouterState({ select: (s) => pageKeyForPath(s.location.pathname) });
  const groups = visibleNav(permissions, flags);
  const tenantName = me ? (i18n.language === 'ar' ? me.tenant.nameAr : me.tenant.nameEn) : '';
  const branding = useTenantBranding(!!me?.user?.isExternal);
  const name = useDisplayName();
  const roleNames = useRoleNames();
  return (
    <>
      <div className="flex items-center gap-3 px-5 h-16 shrink-0 border-b border-white/5">
        <TenantLogo branding={branding} alt="" className="w-9 h-9 rounded-xl object-contain bg-white p-1 shrink-0"
          fallback={<div className="w-9 h-9 rounded-xl grid place-items-center bg-primary" aria-hidden><ShieldCheck className="text-teal-deep w-5 h-5" /></div>} />
        <div className="min-w-0">
          <div className="text-white font-bold text-[15px] leading-tight">{t('app.name')}</div>
          {/* External people get the partner portal brand (PUB-06): an identity attribute, not a role. */}
          {me?.user?.isExternal
            ? <div className="text-[11.5px] text-[#00ED64] font-semibold truncate" data-testid="tenant-name" data-portal>{t('pub.portal', { tenant: tenantName })}</div>
            : <div className="text-[11.5px] text-[#A8B3BC] truncate" data-testid="tenant-name">{tenantName}</div>}
        </div>
      </div>
      <nav className="flex-1 overflow-y-auto py-2" aria-label={t('nav.label')}>
        {groups.map((g) => (
          <div key={g.id} data-group={g.id}>
            <div className="nav-group">{t(g.labelKey)}</div>
            {g.items.map((it) => <NavLink key={it.id} item={it} active={it.id === page || !!it.also?.includes(page)} onNavigate={onNavigate} />)}
          </div>
        ))}
      </nav>
      <div className="p-3 border-t border-white/5">
        <div className="flex items-center gap-3 p-2 rounded-xl">
          {me && <Avatar name={name} seed={me.userId} />}
          <span className="min-w-0">
            <span className="block text-white text-[13px] font-semibold truncate">{name}</span>
            <span className="block text-[11.5px] text-[#A8B3BC] truncate">{roleNames.join(' · ')}</span>
          </span>
        </div>
      </div>
    </>
  );
}

/** Desktop: fixed 264 px rail. Under 1024 px: off-canvas drawer (focus-trapped, Esc closes). */
export function Sidebar({ mobileOpen, onMobileOpenChange }: { mobileOpen: boolean; onMobileOpenChange: (o: boolean) => void }) {
  const { t } = useTranslation();
  return (
    <>
      <aside className="sidebar fixed inset-y-0 start-0 w-[264px] z-50 hidden lg:flex flex-col" id="sidebar">
        <SidebarContent />
      </aside>
      <Dialog.Root open={mobileOpen} onOpenChange={onMobileOpenChange}>
        <Dialog.Portal>
          <Dialog.Overlay className="fixed inset-0 bg-black/50 z-40 lg:hidden" />
          <Dialog.Content className="sidebar fixed inset-y-0 start-0 w-[264px] max-w-[85vw] z-50 flex flex-col lg:hidden" aria-describedby={undefined}>
            <Dialog.Title className="sr-only">{t('hdr.menu')}</Dialog.Title>
            <div className="absolute top-3 end-3 z-10">
              <Dialog.Close asChild><IconButton label={t('hdr.closeMenu')} className="!text-[#C1CCD6] hover:!bg-white/5 hover:!border-transparent"><X /></IconButton></Dialog.Close>
            </div>
            <SidebarContent onNavigate={() => onMobileOpenChange(false)} />
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
    </>
  );
}
