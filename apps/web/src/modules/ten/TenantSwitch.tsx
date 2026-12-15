import { Building2, Check } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import type { MenuSection } from '@epms/ui';
import { useSession } from '../../lib/session';
import { TEN_KEY } from './lib';
import { api, useApiQuery } from '@epms/api-client';
import { useApiErrorToast } from '../iam/lib';
import type { MyTenant } from './types';

/** Avatar-menu "Switch organization" (IAM-09): shown only when the identity belongs to more than one organization. */
export function useTenantSwitchSection(): MenuSection | null {
  const { t, i18n } = useTranslation();
  const { me } = useSession();
  const q = useApiQuery<MyTenant[]>([...TEN_KEY, 'my-tenants'], '/me/tenants', { enabled: !!me, staleTime: 300_000, retry: false });
  const switchTo = useSwitchTenant();
  const list = q.data ?? [];
  if (list.length < 2) return null;
  const ar = i18n.language === 'ar';
  return {
    label: t('ten.switch.title'),
    items: list.map((o) => ({
      id: `org-${o.slug}`, checked: o.current, icon: o.current ? <Check /> : <Building2 />,
      label: <span data-org={o.slug}>{ar && o.nameAr ? o.nameAr : o.nameEn}</span>,
      onSelect: () => { if (!o.current) void switchTo(o.slug); },
    })),
  };
}

/** Asks the API for the other organization's address and goes there (no password prompt; its own access rules apply). */
export function useSwitchTenant() {
  const onError = useApiErrorToast();
  return async (slug: string) => {
    try { const r = await api.post<{ url: string }>('/me/switch-tenant', { slug }); window.location.assign(r.url); } catch (e) { onError(e); }
  };
}
