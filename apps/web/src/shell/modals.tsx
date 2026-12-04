import { createContext, useContext, type ComponentType } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';

/** Modals open from `?modal=<name>` so they are deep-linkable (mockup: `#modal=`). */
export type ModalComponent = ComponentType<{ open: boolean; onOpenChange: (o: boolean) => void }>;
const registry = new Map<string, ModalComponent>();
export const registerModal = (name: string, c: ModalComponent) => { registry.set(name, c); };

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
  const C = current ? registry.get(current) : undefined;
  return C ? <HostCtx.Provider value><C open onOpenChange={(o) => { if (!o) close(); }} /></HostCtx.Provider> : null;
}
