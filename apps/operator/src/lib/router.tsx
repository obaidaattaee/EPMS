import { useSyncExternalStore, type AnchorHTMLAttributes, type MouseEvent } from 'react';

/** History router for the six console routes (no tenant context, no dependency beyond React). */
const subscribe = (l: () => void) => { window.addEventListener('popstate', l); return () => window.removeEventListener('popstate', l); };
const snapshot = () => window.location.pathname + window.location.search;

export function navigate(to: string, opts: { replace?: boolean } = {}) {
  if (opts.replace) window.history.replaceState(null, '', to); else window.history.pushState(null, '', to);
  window.dispatchEvent(new PopStateEvent('popstate'));
  if (!opts.replace) window.scrollTo?.(0, 0);
}

export function useLocation() {
  const href = useSyncExternalStore(subscribe, snapshot, () => '/');
  const url = new URL(href, 'http://x');
  return { pathname: url.pathname, search: url.searchParams };
}

export type Route =
  | { id: 'tenants' } | { id: 'tenant-new' } | { id: 'tenant'; tenantId: string } | { id: 'plans' } | { id: 'access' } | { id: 'health' }
  | { id: 'login' } | { id: 'notFound' };

export function matchRoute(pathname: string): Route {
  const p = pathname.replace(/\/+$/, '') || '/';
  if (p === '/' || p === '/tenants') return { id: 'tenants' };
  if (p === '/tenants/new') return { id: 'tenant-new' };
  const m = /^\/tenants\/([0-9a-fA-F-]{1,64})$/.exec(p);
  if (m) return { id: 'tenant', tenantId: m[1]! };
  if (p === '/plans') return { id: 'plans' };
  if (p === '/access') return { id: 'access' };
  if (p === '/health') return { id: 'health' };
  if (p === '/login') return { id: 'login' };
  return { id: 'notFound' };
}

/** Section of the sidebar that a route belongs to (tenant detail and the wizard keep "Tenants" active). */
export const sectionOf = (r: Route) => (r.id === 'tenant' || r.id === 'tenant-new' ? 'tenants' : r.id);

export function Link({ to, onClick, ...rest }: AnchorHTMLAttributes<HTMLAnchorElement> & { to: string }) {
  const click = (e: MouseEvent<HTMLAnchorElement>) => {
    onClick?.(e);
    if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    e.preventDefault();
    navigate(to);
  };
  return <a href={to} onClick={click} {...rest} />;
}

/** Sets or clears one search parameter (e.g. ?modal=term) without a new history entry. */
export function setSearchParam(key: string, value: string | null) {
  const url = new URL(window.location.href);
  if (value === null) url.searchParams.delete(key); else url.searchParams.set(key, value);
  navigate(url.pathname + (url.search ? url.search : ''), { replace: true });
}
