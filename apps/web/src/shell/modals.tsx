import { createContext, useContext, useSyncExternalStore, type ComponentType } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';

/** Modals open from `?modal=<name>` so they are deep-linkable (mockup: `#modal=`). */
export type ModalComponent = ComponentType<{ open: boolean; onOpenChange: (o: boolean) => void }>;
const registry = new Map<string, ModalComponent>();
const listeners = new Set<() => void>();
let version = 0;
export const registerModal = (name: string, c: ModalComponent) => { registry.set(name, c); version++; listeners.forEach((l) => l()); };
const subscribe = (l: () => void) => { listeners.add(l); return () => { listeners.delete(l); }; };

export function useModal() {
  const navigate = useNavigate();
  const search = useSearch({ strict: false }) as { modal?: string };
  return {
    current: search.modal,
    open: (name: string) => void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, modal: name }) }),
    close: () => void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, modal: undefined }) }),
  };
}

const HostCtx = createContext(true);
export const useInModalHost = () => useContext(HostCtx);

export function ModalHost() {
  const { current, close } = useModal();
  useSyncExternalStore(subscribe, () => version);
  const C = current ? registry.get(current) : undefined;
  return C ? <HostCtx.Provider value><C open onOpenChange={(o) => { if (!o) close(); }} /></HostCtx.Provider> : null;
}
