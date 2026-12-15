import { useState } from 'react';
import { AlertTriangle, X } from 'lucide-react';
import { Link } from '@tanstack/react-router';
import { useTranslation } from '@epms/i18n';
import { perm } from '@epms/permissions';
import { useSession } from '../../lib/session';
import { useQuotaStatus } from './lib';

const KEY = 'epms.quotaBannerDismissed';

/** TEN-05: tenant admins see a dismissible warning while any quota is at 80 % or more; dismissing lasts until the levels change. */
export function QuotaBanner() {
  const { t } = useTranslation();
  const { can } = useSession();
  const q = useQuotaStatus();
  const admin = can(perm('config.org'));
  const items = (q.data?.quotas ?? []).filter((x) => x.pct >= 80);
  const signature = items.map((x) => `${x.kind}:${x.blocked ? 100 : 80}`).join(',');
  const [dismissed, setDismissed] = useState(() => { try { return sessionStorage.getItem(KEY); } catch { return null; } });
  if (!admin || items.length === 0 || dismissed === signature) return null;
  const blocked = items.some((x) => x.blocked);
  const kinds = items.map((x) => t(`ten.q.${x.kind}`)).join(' · ');
  const dismiss = () => { try { sessionStorage.setItem(KEY, signature); } catch { /* storage blocked */ } setDismissed(signature); };
  return (
    <div role="status" className="flex items-center gap-2 px-4 py-2 text-[13px] font-medium" data-testid="quota-banner" data-level={blocked ? 100 : 80}
      style={{ background: blocked ? 'var(--danger-soft)' : 'var(--warning-soft)', color: blocked ? 'var(--danger-ink)' : 'var(--warning-ink)' }}>
      <AlertTriangle className="ic shrink-0" aria-hidden />
      <span className="flex-1 min-w-0">{t(blocked ? 'ten.banner.blocked' : 'ten.banner.warn', { kinds })}{' '}
        <Link to="/$page" params={{ page: 'subscription' }} className="underline font-semibold">{t('ten.banner.view')}</Link></span>
      <button type="button" className="icon-btn !w-7 !h-7" aria-label={t('ten.banner.dismiss')} onClick={dismiss} data-testid="quota-banner-dismiss"><X className="ic" aria-hidden /></button>
    </div>
  );
}
