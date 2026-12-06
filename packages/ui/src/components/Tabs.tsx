import { useRef, type KeyboardEvent, type ReactNode } from 'react';
import { cn } from '../cn';

export interface TabItem {
  id: string; label: ReactNode; count?: number;
  /** Pill tabs only: the choice exists but can't be picked now; `hint` says why (title and accessible description). */
  disabled?: boolean; hint?: string; testId?: string;
}

function useRovingKeys(items: readonly TabItem[], value: string, onChange: (id: string) => void) {
  const refs = useRef<(HTMLButtonElement | null)[]>([]);
  const onKeyDown = (e: KeyboardEvent) => {
    const rtl = document.documentElement.dir === 'rtl';
    const idx = items.findIndex((i) => i.id === value);
    const step = e.key === 'ArrowRight' ? (rtl ? -1 : 1) : e.key === 'ArrowLeft' ? (rtl ? 1 : -1) : 0;
    if (!step) return;
    e.preventDefault();
    const next = items[(idx + step + items.length) % items.length];
    if (next) { onChange(next.id); refs.current[items.indexOf(next)]?.focus(); }
  };
  return { refs, onKeyDown };
}

/** Underline tabs for page sections. Arrow keys follow reading direction. */
export function Tabs({ items, value, onChange, label }: { items: readonly TabItem[]; value: string; onChange: (id: string) => void; label: string }) {
  const { refs, onKeyDown } = useRovingKeys(items, value, onChange);
  return (
    <div className="tabs" role="tablist" aria-label={label} onKeyDown={onKeyDown}>
      {items.map((it, i) => (
        <button key={it.id} ref={(el) => { refs.current[i] = el; }} role="tab" type="button" aria-selected={it.id === value} tabIndex={it.id === value ? 0 : -1}
          className={cn('tab', it.id === value && 'on')} onClick={() => onChange(it.id)}>
          {it.label}{it.count !== undefined && <span className="cnt">{it.count}</span>}
        </button>
      ))}
    </div>
  );
}

/** Pill tabs (`seg`) for filters and segmented choices: active = ink fill. */
export function PillTabs({ items, value, onChange, label }: { items: readonly TabItem[]; value: string; onChange: (id: string) => void; label: string }) {
  return (
    <div className="seg" role="radiogroup" aria-label={label}>
      {items.map((it) => (
        <button key={it.id} type="button" role="radio" aria-checked={it.id === value} className={cn(it.id === value && 'on', it.disabled && 'opacity-50 cursor-not-allowed')}
          aria-disabled={it.disabled || undefined} title={it.hint} data-testid={it.testId} onClick={() => { if (!it.disabled) onChange(it.id); }}>
          {it.label}{it.count !== undefined && <span className="ms-1 opacity-70 num">{it.count}</span>}
          {it.disabled && it.hint && <span className="sr-only">{` — ${it.hint}`}</span>}
        </button>
      ))}
    </div>
  );
}
