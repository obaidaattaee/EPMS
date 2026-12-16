import { useMemo, useSyncExternalStore, type ComponentType } from 'react';
import type { Rule } from '@epms/permissions';
import { useSession } from '../../lib/session';

/** Extra cards on the profile page (M08 Delegations, later modules), ordered, hidden without the permission. */
export interface ProfileSection { id: string; order: number; permission?: Rule; component: ComponentType }

const sections = new Map<string, ProfileSection>();
const listeners = new Set<() => void>();
let snapshot: readonly ProfileSection[] = [];

export function registerProfileSection(s: ProfileSection) {
  sections.set(s.id, s);
  snapshot = [...sections.values()].sort((a, b) => a.order - b.order || a.id.localeCompare(b.id));
  listeners.forEach((l) => l());
}

const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };

export function useProfileSections() {
  const { can } = useSession();
  const list = useSyncExternalStore(subscribe, () => snapshot);
  return useMemo(() => list.filter((s) => !s.permission || can(s.permission)), [list, can]);
}

/** Extra sections in the Users › user drawer (G-M08-6: M08 delegations of that user), hidden without the permission. */
export interface UserSection { id: string; order: number; permission?: Rule; component: ComponentType<{ userId: string }> }

const userSections = new Map<string, UserSection>();
let userSnapshot: readonly UserSection[] = [];

export function registerUserSection(s: UserSection) {
  userSections.set(s.id, s);
  userSnapshot = [...userSections.values()].sort((a, b) => a.order - b.order || a.id.localeCompare(b.id));
  listeners.forEach((l) => l());
}

export function useUserSections() {
  const { can } = useSession();
  const list = useSyncExternalStore(subscribe, () => userSnapshot);
  return useMemo(() => list.filter((s) => !s.permission || can(s.permission)), [list, can]);
}
