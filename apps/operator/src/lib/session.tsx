import { createContext, useContext, type ReactNode } from 'react';
import { setCsrf } from './api';
import { useQuery } from './query';
import type { OperatorMe } from './types';

interface Session { me: OperatorMe; can: (permission: string) => boolean }
const Ctx = createContext<Session | null>(null);

/** Platform permissions only (SDC-23): never a role name. */
export function useOperator(): Session {
  const s = useContext(Ctx);
  if (!s) throw new Error('useOperator outside OperatorSession');
  return s;
}

export function useMeQuery() {
  const q = useQuery<OperatorMe>('/me');
  if (q.data) setCsrf(q.data.csrfToken);
  return q;
}

export function SessionProvider({ me, children }: { me: OperatorMe; children: ReactNode }) {
  const can = (p: string) => me.permissions.includes(p);
  return <Ctx.Provider value={{ me, can }}>{children}</Ctx.Provider>;
}

export const P = {
  tenantsView: 'platform.tenants.view',
  tenantsManage: 'platform.tenants.manage',
  plansManage: 'platform.plans.manage',
  accessRequest: 'platform.access.request',
  healthView: 'platform.health.view',
} as const;
