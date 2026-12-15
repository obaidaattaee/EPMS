import { forwardRef, useId, useState, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from 'react';
import { Command } from 'cmdk';
import * as Popover from '@radix-ui/react-popover';
import { Check, ChevronsUpDown } from 'lucide-react';
import { cn } from '../cn';

export interface FieldProps { label: string; required?: boolean; help?: ReactNode; error?: string; optionalLabel?: string; children: (id: string, describedBy?: string) => ReactNode }

/** Label + control + help/error, wired with aria-describedby / aria-invalid. */
export function Field({ label, required, help, error, optionalLabel, children }: FieldProps) {
  const id = useId();
  const descId = error || help ? `${id}-d` : undefined;
  return (
    <div className="field">
      <label className="label" htmlFor={id}>
        {label}
        {required && <span className="req" aria-hidden>*</span>}
        {optionalLabel && <span className="muted font-normal ms-1">({optionalLabel})</span>}
      </label>
      {children(id, descId)}
      {error ? <span id={descId} className="err" role="alert">{error}</span> : help ? <span id={descId} className="help">{help}</span> : null}
    </div>
  );
}

type InputSize = 'md' | 'sm';
export interface InputProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'size'> { invalid?: boolean; inputSize?: InputSize }
export const Input = forwardRef<HTMLInputElement, InputProps>(function Input({ invalid, inputSize = 'md', className, ...rest }, ref) {
  return <input ref={ref} aria-invalid={invalid || undefined} className={cn('input', invalid && 'is-err', inputSize === 'sm' && 'input-sm', className)} {...rest} />;
});

export interface TextareaProps extends TextareaHTMLAttributes<HTMLTextAreaElement> { invalid?: boolean }
export const Textarea = forwardRef<HTMLTextAreaElement, TextareaProps>(function Textarea({ invalid, className, ...rest }, ref) {
  // dir="auto": free text follows its own script (English typed in the Arabic UI stays left-aligned, FS-M16-3); callers may override.
  return <textarea ref={ref} dir="auto" aria-invalid={invalid || undefined} className={cn('input', invalid && 'is-err', className)} {...rest} />;
});

export interface SelectOption { value: string; label: string }
export interface SelectProps extends SelectHTMLAttributes<HTMLSelectElement> { options: readonly SelectOption[]; invalid?: boolean }
export const Select = forwardRef<HTMLSelectElement, SelectProps>(function Select({ options, invalid, className, ...rest }, ref) {
  return (
    <select ref={ref} aria-invalid={invalid || undefined} className={cn('input', invalid && 'is-err', className)} {...rest}>
      {options.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
    </select>
  );
});

export interface CheckboxProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> { label: ReactNode }
export function Checkbox({ label, className, ...rest }: CheckboxProps) {
  return (
    <label className={cn('inline-flex items-center gap-2 text-[13.5px] cursor-pointer', className)}>
      <input type="checkbox" className="check" {...rest} />
      <span>{label}</span>
    </label>
  );
}

export interface SwitchProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type' | 'role'> { label: ReactNode }
export function Switch({ label, className, ...rest }: SwitchProps) {
  return (
    <label className={cn('inline-flex items-center gap-3 text-[13.5px] cursor-pointer', className)}>
      <input type="checkbox" role="switch" className="switch" {...rest} />
      <span>{label}</span>
    </label>
  );
}

export interface RadioCardOption { value: string; title: ReactNode; description?: ReactNode; icon?: ReactNode }
export interface RadioCardsProps { name: string; value: string; onChange: (v: string) => void; options: readonly RadioCardOption[]; label: string; columns?: number }

/** `option-card` radio group: selected = 2 px green border on feature mint. */
export function RadioCards({ name, value, onChange, options, label, columns = 3 }: RadioCardsProps) {
  return (
    <div role="radiogroup" aria-label={label} className="grid gap-3" style={{ gridTemplateColumns: `repeat(auto-fill, minmax(${Math.floor(600 / columns)}px, 1fr))` }}>
      {options.map((o) => (
        <label key={o.value} className={cn('option-card flex gap-3 items-start', value === o.value && 'on')}>
          <input type="radio" className="sr-only" name={name} value={o.value} checked={value === o.value} onChange={() => onChange(o.value)} />
          {o.icon && <span className="tile sm t-navy" aria-hidden><span className="ic">{o.icon}</span></span>}
          <span className="min-w-0">
            <span className="block font-semibold text-[14px]">{o.title}</span>
            {o.description && <span className="block text-[12.5px] muted mt-0.5">{o.description}</span>}
          </span>
        </label>
      ))}
    </div>
  );
}

export interface ComboboxProps {
  options: readonly SelectOption[]; value: string | null; onChange: (v: string) => void; placeholder: string; searchPlaceholder: string; emptyText: string; id?: string;
  /** Server-side search: called as the user types; the options are then shown as given (no client filtering). */
  onQueryChange?: (q: string) => void;
  /** Label of the selected value when it isn't among the current options (e.g. after a server search). */
  selectedLabel?: string;
  invalid?: boolean;
  'aria-describedby'?: string;
}

/** Searchable single select (cmdk inside a popover). */
export function Combobox({ options, value, onChange, placeholder, searchPlaceholder, emptyText, id, onQueryChange, selectedLabel, invalid, ...aria }: ComboboxProps) {
  const [open, setOpen] = useState(false);
  const selected = options.find((o) => o.value === value) ?? (value && selectedLabel ? { value, label: selectedLabel } : undefined);
  return (
    <Popover.Root open={open} onOpenChange={setOpen}>
      <Popover.Trigger asChild>
        <button id={id} type="button" role="combobox" aria-expanded={open} aria-invalid={invalid || undefined} aria-describedby={aria['aria-describedby']}
          className={cn('input flex items-center justify-between text-start', invalid && 'is-err')}>
          <span className={cn(!selected && 'muted')}>{selected?.label ?? placeholder}</span>
          <ChevronsUpDown className="ic muted" aria-hidden />
        </button>
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Content className="popover !p-0 w-[var(--radix-popover-trigger-width)]" sideOffset={6} align="start">
          <Command className="cmdk !shadow-none !border-0 !max-w-none" shouldFilter={!onQueryChange}>
            <Command.Input placeholder={searchPlaceholder} onValueChange={onQueryChange} />
            <Command.List>
              <Command.Empty>{emptyText}</Command.Empty>
              {options.map((o) => (
                <Command.Item key={o.value} value={onQueryChange ? o.value : o.label} onSelect={() => { onChange(o.value); setOpen(false); }}>
                  <Check className={cn('ic', o.value === value ? 'opacity-100' : 'opacity-0')} aria-hidden />
                  {o.label}
                </Command.Item>
              ))}
            </Command.List>
          </Command>
        </Popover.Content>
      </Popover.Portal>
    </Popover.Root>
  );
}
