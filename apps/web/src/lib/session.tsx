import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, configureApi, useApiQuery, type ApiError, type MeDto } from '@epms/api-client';
import { evaluate, type PermissionSet, type Rule } from '@epms/permissions';
import { applyLang, i18n, useTranslation } from '@epms/i18n';
import { toast } from '@epms/ui';
import { devTools } from './env';
import { applyTheme, type ThemePref } from './theme';
import type { CalendarPref } from './dates';
import { LandingPage } from '../pages/LandingPage';
import { SuspendedPage } from '../modules/ten/SuspendedPage';

const PREFS_APPLIED_KEY = 'epms.prefsApplied';

const USER_KEY = 'epms.devUser';
const PERMS_KEY = 'epms.devPerms';
const read = (k: string) => { try { return localStorage.getItem(k); } catch { return null; } };
const write = (k: string, v: string | null) => { try { if (v === null) localStorage.removeItem(k); else localStorage.setItem(k, v); } catch { /* storage blocked */ } };

/** Dev builds start as a seed persona (X-Dev-User). An empty selection means the real Keycloak sign-in (cookie session). */
export const DEFAULT_DEV_USER = 'u01';
export const REAL_SIGN_IN = '';

/** Codes from a 401 on /me that the sign-in page explains. */
const SESSION_END_CODES = new Set(['session_expired', 'signed_out_elsewhere', 'account_inactive']);
const onLoginPage = () => typeof window !== 'undefined' && window.location.pathname.startsWith('/login');
/** Public documents (PUB-07) and the speak-up pages (M16) are read without a session: no /me call and no sign-in redirect. */
export const onPublicPage = () => typeof window !== 'undefined' && /^\/(public|speak-up)\//.test(window.location.pathname);

/** Where a signed-out visitor goes: the sign-in page, keeping the page they asked for. */
export function loginRedirectUrl(code: string | undefined, here: string): string {
  const p = new URLSearchParams();
  if (code && SESSION_END_CODES.has(code)) p.set('error', code);
  if (here && here !== '/' && !here.startsWith('/login')) p.set('returnUrl', here);
  const qs = p.toString();
  return `/login${qs ? `?${qs}` : ''}`;
}

const SIGNED_OUT = '/login?signedOut=1';

/**
 * Asks the server to end the session (FS-M01-5). A failed call (API restarting, network) is retried; if it still fails the
 * result is null: the session may still be alive on the server, so the person must not be told they are signed out.
 */
export async function requestSignOut(
  post: () => Promise<{ logoutUrl?: string } | undefined>,
  attempts = 3,
  wait: (ms: number) => Promise<void> = (ms) => new Promise((r) => setTimeout(r, ms)),
): Promise<string | null> {
  for (let i = 0; i < attempts; i++) {
    try {
      const r = await post();
      return r?.logoutUrl || SIGNED_OUT;
    } catch {
      if (i < attempts - 1) await wait(1000 * (i + 1));
    }
  }
  return null;
}

export interface Session {
  me: MeDto | undefined;
  loading: boolean;
  error: ApiError | null;
  permissions: PermissionSet;
  flags: Readonly<Record<string, boolean>>;
  can: (rule: Rule) => boolean;
  devUser: string;
  devExtraPermissions: string[];
  setDevUser: (id: string, extraPermissions?: string[]) => void;
  signOut: () => Promise<void>;
  refetch: () => void;
}

const Ctx = createContext<Session | null>(null);

export function SessionProvider({ children }: { children: ReactNode }) {
  const qc = useQueryClient();
  const [devUser, setUser] = useState(() => (devTools ? read(USER_KEY) ?? DEFAULT_DEV_USER : REAL_SIGN_IN));
  const [devExtra, setExtra] = useState<string[]>(() => (read(PERMS_KEY) ?? '').split(',').filter(Boolean));

  // Configure synchronously so the first /me request already carries the identity.
  const meRef = useRef<MeDto | undefined>(undefined);
  configureApi({
    language: () => i18n.language || 'en',
    devIdentity: () => (devTools && devUser ? { user: devUser, extraPermissions: devExtra } : null),
    csrfToken: () => meRef.current?.csrfToken ?? null,
  });

  // Also asked on the sign-in page: it tells an address without an organization (tenant_required) apart from a tenant.
  const q = useApiQuery<MeDto>(['me', devUser, devExtra.join(',')], '/me', { staleTime: 60_000, retry: 1, enabled: !onPublicPage() });
  meRef.current = q.data;

  // No session (or it ended): go to the sign-in page. Dev identities never hit this; a 401 for them is a real error.
  const unauthenticated = q.error?.status === 401 && !(devTools && devUser);
  useEffect(() => {
    if (!unauthenticated || onLoginPage() || onPublicPage()) return;
    window.location.assign(loginRedirectUrl(q.error?.code, window.location.pathname + window.location.search));
  }, [unauthenticated, q.error]);
  // A real sign-in starts in the person's saved language and theme (set on any device). Applied once per sign-in, so the
  // header toggles still win for the rest of the session. Dev identities keep what the tester chose.
  const realSession = !!q.data?.userId && !(devTools && devUser);
  useEffect(() => {
    const me = q.data;
    if (!realSession || !me?.preferences || sessionStorage.getItem(PREFS_APPLIED_KEY) === me.userId) return;
    sessionStorage.setItem(PREFS_APPLIED_KEY, me.userId);
    applyLang(me.preferences.preferredLanguage);
    applyTheme(me.preferences.themePref as ThemePref);
  }, [realSession, q.data]);
  const permissions = useMemo<PermissionSet>(() => q.data?.permissions ?? {}, [q.data]);
  const flags = useMemo(() => q.data?.flags ?? {}, [q.data]);
  const can = useCallback((rule: Rule) => evaluate(permissions, rule), [permissions]);

  const setDevUser = useCallback((id: string, extra: string[] = []) => {
    write(USER_KEY, id);
    write(PERMS_KEY, extra.length ? extra.join(',') : null);
    setUser(id);
    setExtra(extra);
  }, []);

  const signOut = useCallback(async () => {
    const target = await requestSignOut(() => api.post<{ logoutUrl: string }>('/bff/logout'));
    if (target === null) { toast.error(i18n.t('hdr.signoutFailed')); return; }
    if (devTools) write(USER_KEY, REAL_SIGN_IN);
    sessionStorage.removeItem(PREFS_APPLIED_KEY);
    qc.clear();
    window.location.assign(target);
  }, [qc]);

  // Identity change: everything cached belongs to the previous user.
  useEffect(() => { void qc.invalidateQueries({ predicate: (query) => query.queryKey[0] !== 'me' }); }, [devUser, devExtra, qc]);

  const value: Session = {
    me: q.data, loading: q.isPending || unauthenticated, error: unauthenticated ? null : q.error, permissions, flags, can,
    devUser, devExtraPermissions: devExtra, setDevUser, signOut, refetch: () => void q.refetch(),
  };
  // No organization in the address (localhost, the bare product domain) or an unknown one: the landing page asks which.
  if (q.error?.code === 'tenant_required') return <LandingPage />;
  if (q.error?.code === 'tenant_not_found') return <LandingPage unknownTenant />;
  // M19 §7.2 k: a suspended organization shows one full-page state to everyone (data untouched).
  if (q.error?.code === 'tenant_suspended') return <SuspendedPage />;
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

export function useSession(): Session {
  const s = useContext(Ctx);
  if (!s) throw new Error('useSession outside SessionProvider');
  return s;
}

/** The signed-in person's calendar (M01 preference, default `both`); undefined outside a session (public pages, tests). */
export function useCalendarPref(): CalendarPref | undefined {
  return useContext(Ctx)?.me?.preferences?.calendarPref;
}

/** Renders children only when the rule passes (permission-only; SDC-23). */
export function Can({ rule, children, fallback = null }: { rule: Rule; children: ReactNode; fallback?: ReactNode }) {
  return <>{useSession().can(rule) ? children : fallback}</>;
}

/** Name in the UI language, from the directory (M01). */
export function useDisplayName(): string {
  const { me } = useSession();
  const { i18n: inst } = useTranslation();
  if (!me) return '';
  if (inst.language === 'ar' && me.displayNameAr) return me.displayNameAr;
  return me.displayName ?? me.userId;
}

/** The user's role names in the UI language; the baseline role is listed only when it is the only one. */
export function useRoleNames(): string[] {
  const { me } = useSession();
  const { i18n: inst } = useTranslation();
  const roles = me?.roles ?? [];
  const shown = roles.some((r) => !r.baseline) ? roles.filter((r) => !r.baseline) : roles;
  return shown.map((r) => (inst.language === 'ar' ? r.nameAr : r.nameEn));
}
