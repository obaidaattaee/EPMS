import { useEffect, useState, type ReactNode } from 'react';
import { Command } from 'cmdk';
import * as Dialog from '@radix-ui/react-dialog';
import { Search } from 'lucide-react';

export interface CommandItem { id: string; label: string; icon?: ReactNode; keywords?: string[]; onSelect: () => void }

export interface CommandPaletteProps {
  open: boolean;
  onOpenChange: (o: boolean) => void;
  items: readonly CommandItem[];
  groupLabel: string;
  placeholder: string;
  emptyText: string;
  searchLabel: (q: string) => string;
  onSearch: (q: string) => void;
  /** Server suggestions for the current text (e.g. documents); shown after the pages and never filtered out locally. */
  suggestions?: readonly CommandItem[];
  suggestionsLabel?: string;
  onQueryChange?: (q: string) => void;
}

/** ⌘K / Ctrl K palette (cmdk in a Radix dialog). Enter on the search row → onSearch(q). */
export function CommandPalette({ open, onOpenChange, items, groupLabel, placeholder, emptyText, searchLabel, onSearch, suggestions = [], suggestionsLabel, onQueryChange }: CommandPaletteProps) {
  const [q, setQ] = useState('');
  useEffect(() => { if (!open) setQ(''); }, [open]);
  useEffect(() => { onQueryChange?.(q); }, [q, onQueryChange]);
  const run = (fn: () => void) => { onOpenChange(false); fn(); };
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="backdrop" />
        <div className="cmdk-wrap">
          <Dialog.Content className="cmdk" aria-label={placeholder}>
            <Dialog.Title className="sr-only">{placeholder}</Dialog.Title>
            <Dialog.Description className="sr-only">{placeholder}</Dialog.Description>
            <Command label={placeholder}>
              <Command.Input value={q} onValueChange={setQ} placeholder={placeholder} autoFocus />
              <Command.List>
                <Command.Empty>{emptyText}</Command.Empty>
                <Command.Group heading={groupLabel}>
                  {items.map((it) => (
                    <Command.Item key={it.id} value={`${it.label} ${it.id}`} keywords={it.keywords} onSelect={() => run(it.onSelect)}>
                      {it.icon && <span className="ic" aria-hidden>{it.icon}</span>}{it.label}
                    </Command.Item>
                  ))}
                </Command.Group>
                {q.trim() && suggestions.length > 0 && (
                  <Command.Group heading={suggestionsLabel} forceMount>
                    {suggestions.map((it) => (
                      <Command.Item key={it.id} value={`suggest ${it.id} ${q}`} forceMount onSelect={() => run(it.onSelect)}>
                        {it.icon && <span className="ic" aria-hidden>{it.icon}</span>}{it.label}
                      </Command.Item>
                    ))}
                  </Command.Group>
                )}
                {q.trim() && (
                  <Command.Item value={`search ${q}`} forceMount onSelect={() => run(() => onSearch(q.trim()))}>
                    <Search className="ic" aria-hidden />{searchLabel(q.trim())}
                  </Command.Item>
                )}
              </Command.List>
            </Command>
          </Dialog.Content>
        </div>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

/** Binds ⌘K / Ctrl K (and "/" outside inputs) to open the palette. */
export function useCommandShortcut(open: () => void) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const typing = e.target instanceof HTMLElement && (e.target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(e.target.tagName));
      if ((e.key.toLowerCase() === 'k' && (e.metaKey || e.ctrlKey)) || (e.key === '/' && !typing)) { e.preventDefault(); open(); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open]);
}
