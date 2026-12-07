import { useSyncExternalStore } from 'react';

/**
 * Sidebar badge sources (NavItem.badgeQuery → API path returning `{ count }`), registered by the owning module
 * (e.g. M08 registers `approvals.count`). The sidebar polls each one every 60 s.
 */
const sources = new Map<string, string>();
const listeners = new Set<() => void>();
let version = 0;

export function registerNavBadge(key: string, path: string) {
  sources.set(key, path);
  version++;
  listeners.forEach((l) => l());
}

const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };

/** The API path behind a badge key, or undefined while no module provides it. */
export function useNavBadgePath(key: string | undefined): string | undefined {
  useSyncExternalStore(subscribe, () => version);
  return key ? sources.get(key) : undefined;
}

/** Badge text: hidden at 0, "99+" above 99. */
export const badgeText = (n: number | undefined) => (!n ? null : n > 99 ? '99+' : String(n));
