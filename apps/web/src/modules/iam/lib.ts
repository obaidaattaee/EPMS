import { useCallback } from 'react';
import { useTranslation } from '@epms/i18n';
import { ApiError } from '@epms/api-client';
import { toast, type ChipTone } from '@epms/ui';
import type { UserStatus } from './types';

/** Picks the Arabic or English variant for the UI language. */
export function useBilingual() {
  const { i18n } = useTranslation();
  const ar = i18n.language === 'ar';
  return useCallback((en: string | null | undefined, arText: string | null | undefined) => (ar && arText ? arText : en ?? arText ?? ''), [ar]);
}

export const STATUS_TONE: Record<UserStatus, ChipTone> = { active: 'green', invited: 'sky', suspended: 'amber', deactivated: 'slate' };

/** "Today" / "n days ago" / "Never". */
export function useLastActive() {
  const { t } = useTranslation();
  return useCallback((iso: string | null) => {
    if (!iso) return t('iam.never');
    const days = Math.floor((Date.now() - new Date(iso).getTime()) / 86_400_000);
    return days <= 0 ? t('iam.today') : days === 1 ? t('iam.yesterday') : t('iam.daysAgo', { n: days });
  }, [t]);
}

/** "now" / "n min ago" / "n h ago" / "n d ago". */
export function useAgo() {
  const { t } = useTranslation();
  return useCallback((iso: string) => {
    const min = Math.floor((Date.now() - new Date(iso).getTime()) / 60_000);
    if (min < 1) return t('prof.now');
    if (min < 60) return t('prof.agoMin', { n: min });
    if (min < 1440) return t('prof.agoH', { n: Math.floor(min / 60) });
    return t('prof.agoD', { n: Math.floor(min / 1440) });
  }, [t]);
}

/** Shows an API failure as a toast: the server's problem title in the UI language, or a generic message. */
export function useApiErrorToast() {
  const { t } = useTranslation();
  return useCallback((err: unknown) => {
    const msg = err instanceof ApiError && err.message && !err.message.startsWith('HTTP ') ? err.message : t('dk.toastErr');
    toast.error(msg);
  }, [t]);
}

/** Broadest first. */
export const SCOPE_ORDER = ['all', 'team', 'cases', 'config_events', 'view', 'asg', 'aud', 'own_docs', 'own'] as const;
