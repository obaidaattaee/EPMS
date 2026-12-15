import { useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import { useSession } from '../../lib/session';
import type { QuotaKind, QuotaStatus } from './types';

export const TEN_KEY = ['ten'] as const;
export const ONBOARDING_STEPS = ['admin', 'languages', 'branding', 'sso', 'org_data', 'frameworks'] as const;

/** Quota level for colours and copy (TEN-05): warn from 80 %, block creations at 100 %. */
export const quotaLevel = (pct: number) => (pct >= 100 ? 'blocked' : pct >= 80 ? 'warn' : 'ok');

/** A valid custom domain: at least two labels, letters/digits/hyphens, no scheme or path. */
export const DOMAIN_RE = /^(?=.{4,253}$)(?!-)[a-z0-9-]{1,63}(?<!-)(\.(?!-)[a-z0-9-]{1,63}(?<!-))+$/;
export const isDomain = (v: string) => DOMAIN_RE.test(v.trim().toLowerCase()) && !/\.\d+$/.test(v.trim());

/** Quota warnings for every signed-in user (the API returns kinds ≥ 80 % only). */
export function useQuotaStatus() {
  const { can } = useSession();
  return useApiQuery<QuotaStatus>([...TEN_KEY, 'quota-status'], '/tenant/quota-status', { enabled: can(perm('self.service')), staleTime: 60_000, refetchInterval: 300_000, retry: false });
}

/** True when creations of this kind are blocked (100 %): create buttons disable and explain (TEN-05). Reads stay open. */
export function useQuotaBlocked(kind: QuotaKind): boolean {
  const q = useQuotaStatus();
  return q.data?.quotas.some((x) => x.kind === kind && x.blocked) ?? false;
}

export const gb = (bytes: number) => bytes / 1024 ** 3;
