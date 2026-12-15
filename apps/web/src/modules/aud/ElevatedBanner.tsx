import { KeySquare } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { perm } from '@epms/permissions';
import { useApiQuery } from '@epms/api-client';
import { useSession } from '../../lib/session';
import { AUD_KEY } from './lib';
import type { ActiveElevation } from './types';

/** IAM-06: violet banner across the app while the signed-in person holds an active elevated-access grant. */
export function ElevatedBanner() {
  const { t, i18n } = useTranslation();
  const { can } = useSession();
  const enabled = can(perm('self.service'));
  const q = useApiQuery<ActiveElevation>([...AUD_KEY, 'active'], '/audit/elevated-access/active', { enabled, staleTime: 60_000, refetchInterval: 300_000, retry: false });
  if (!q.data?.active || !q.data.endsAt) return null;
  const when = new Intl.DateTimeFormat(i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(q.data.endsAt));
  return (
    <div role="status" className="flex items-center gap-2 px-4 py-2 text-[13px] font-medium" style={{ background: '#7B3FF2', color: '#fff' }} data-testid="elevated-banner">
      <KeySquare className="ic" aria-hidden />{t('aud.banner', { date: when })}
    </div>
  );
}
