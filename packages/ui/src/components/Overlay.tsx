import { useLayoutEffect, useRef, type ReactNode } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import * as Dropdown from '@radix-ui/react-dropdown-menu';
import * as RPopover from '@radix-ui/react-popover';
import * as RTooltip from '@radix-ui/react-tooltip';
import { X } from 'lucide-react';
import { cn } from '../cn';
import { IconButton } from './Button';

export interface ModalProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: ReactNode;
  description?: ReactNode;
  closeLabel: string;
  size?: 'md' | 'lg' | 'xl';
  footer?: ReactNode;
  children?: ReactNode;
}

/**
 * Remembers what had focus when an overlay opened and restores it on close, also when the overlay was opened
 * from outside a Radix trigger (e.g. `?modal=` deep links or a parent's state).
 */
function useReturnFocus(open: boolean) {
  const prev = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (open && document.activeElement instanceof HTMLElement && document.activeElement !== document.body) prev.current = document.activeElement;
  }, [open]);
  return (e: Event) => {
    const el = prev.current;
    if (el && el.isConnected) { e.preventDefault(); el.focus(); }
  };
}

/** Centered modal (Radix Dialog): focus trap, Esc + backdrop close, focus returns to the trigger. */
export function Modal({ open, onOpenChange, title, description, closeLabel, size = 'md', footer, children }: ModalProps) {
  const onCloseAutoFocus = useReturnFocus(open);
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="backdrop" />
        <div className="modal-wrap">
          <Dialog.Content className={cn('modal', size !== 'md' && size)} onCloseAutoFocus={onCloseAutoFocus}>
            <div className="modal-h">
              <div className="flex-1 min-w-0">
                <Dialog.Title className="modal-t">{title}</Dialog.Title>
                {description ? <Dialog.Description className="muted text-[13px] mt-1">{description}</Dialog.Description> : <Dialog.Description className="sr-only">{title}</Dialog.Description>}
              </div>
              <Dialog.Close asChild><IconButton label={closeLabel}><X /></IconButton></Dialog.Close>
            </div>
            {children && <div className="modal-b">{children}</div>}
            {footer && <div className="modal-f">{footer}</div>}
          </Dialog.Content>
        </div>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

/** Side drawer anchored to the inline end (mirrors in RTL). */
export function Drawer({ open, onOpenChange, title, closeLabel, children, footer }: Omit<ModalProps, 'size' | 'description'>) {
  const onCloseAutoFocus = useReturnFocus(open);
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="backdrop" />
        <Dialog.Content className="drawer" onCloseAutoFocus={onCloseAutoFocus}>
          <div className="p-4 flex items-center gap-3 border-b border-[var(--border)]">
            <Dialog.Title className="font-semibold text-[16px] flex-1">{title}</Dialog.Title>
            <Dialog.Description className="sr-only">{title}</Dialog.Description>
            <Dialog.Close asChild><IconButton label={closeLabel}><X /></IconButton></Dialog.Close>
          </div>
          <div className="flex-1 overflow-y-auto p-4">{children}</div>
          {footer && <div className="p-3 border-t border-[var(--border)] flex justify-end gap-2">{footer}</div>}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

export function Tooltip({ content, children }: { content: ReactNode; children: ReactNode }) {
  return (
    <RTooltip.Provider delayDuration={300}>
      <RTooltip.Root>
        <RTooltip.Trigger asChild>{children}</RTooltip.Trigger>
        <RTooltip.Portal><RTooltip.Content className="tooltip" sideOffset={6}>{content}</RTooltip.Content></RTooltip.Portal>
      </RTooltip.Root>
    </RTooltip.Provider>
  );
}

/** Popover (Radix), anchored inline-end. Pass `open` and `onOpenChange` to control it (e.g. close after navigating). */
export function Popover({ trigger, children, open, onOpenChange, className, label }: {
  trigger: ReactNode; children: ReactNode; open?: boolean; onOpenChange?: (open: boolean) => void; className?: string; label?: string;
}) {
  return (
    <RPopover.Root open={open} onOpenChange={onOpenChange}>
      <RPopover.Trigger asChild>{trigger}</RPopover.Trigger>
      <RPopover.Portal><RPopover.Content className={cn('popover', className)} sideOffset={6} align="end" aria-label={label}>{children}</RPopover.Content></RPopover.Portal>
    </RPopover.Root>
  );
}

export interface MenuItem { id: string; label: ReactNode; icon?: ReactNode; onSelect?: () => void; danger?: boolean; checked?: boolean }
export interface MenuSection { label?: ReactNode; items: readonly MenuItem[] }

/** Dropdown menu (Radix): keyboard navigable, typeahead, Esc closes. */
export function DropdownMenu({ trigger, sections, align = 'end', className, header }: { trigger: ReactNode; sections: readonly MenuSection[]; align?: 'start' | 'end'; className?: string; header?: ReactNode }) {
  return (
    <Dropdown.Root>
      <Dropdown.Trigger asChild>{trigger}</Dropdown.Trigger>
      <Dropdown.Portal>
        <Dropdown.Content className={cn('dropdown-menu', className)} sideOffset={8} align={align}>
          {header}
          {sections.map((s, i) => (
            <Dropdown.Group key={i}>
              {i > 0 && <Dropdown.Separator className="divider my-1" />}
              {s.label && <Dropdown.Label className="menu-label">{s.label}</Dropdown.Label>}
              {s.items.map((it) => it.checked === undefined ? (
                <Dropdown.Item key={it.id} onSelect={it.onSelect} className={cn(it.danger && 'c-danger')}>
                  {it.icon && <span className="ic" aria-hidden>{it.icon}</span>}<span className="flex-1">{it.label}</span>
                </Dropdown.Item>
              ) : (
                <Dropdown.CheckboxItem key={it.id} checked={it.checked} onSelect={it.onSelect} role="menuitemradio">
                  {it.icon && <span className="ic" aria-hidden>{it.icon}</span>}<span className="flex-1 min-w-0">{it.label}</span>
                </Dropdown.CheckboxItem>
              ))}
            </Dropdown.Group>
          ))}
        </Dropdown.Content>
      </Dropdown.Portal>
    </Dropdown.Root>
  );
}
