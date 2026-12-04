import { forwardRef, type ButtonHTMLAttributes, type ReactNode } from 'react';
import { cn } from '../cn';

export type ButtonVariant = 'primary' | 'secondary' | 'ghost' | 'danger' | 'success' | 'on-dark';
export type ButtonSize = 'sm' | 'md' | 'lg';
const variantClass: Record<ButtonVariant, string> = {
  primary: 'btn-primary', secondary: 'btn-secondary', ghost: 'btn-ghost', danger: 'btn-danger', success: 'btn-success', 'on-dark': 'btn-glass',
};

export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: ButtonVariant;
  size?: ButtonSize;
  icon?: ReactNode;
  iconEnd?: ReactNode;
  loading?: boolean;
}

/** Pill button (DESIGN.md). One `primary` per view. */
export const Button = forwardRef<HTMLButtonElement, ButtonProps>(function Button(
  { variant = 'secondary', size = 'md', icon, iconEnd, loading, className, children, disabled, type = 'button', ...rest }, ref) {
  return (
    <button ref={ref} type={type} disabled={disabled || loading} aria-busy={loading || undefined}
      className={cn('btn', variantClass[variant], size === 'sm' && 'btn-sm', size === 'lg' && 'btn-lg', className)} {...rest}>
      {icon && <span className="ic" aria-hidden>{icon}</span>}
      {children}
      {iconEnd && <span className="ic flip-rtl" aria-hidden>{iconEnd}</span>}
    </button>
  );
});

export interface IconButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> { label: string; tone?: 'default' | 'danger'; header?: boolean }

/** Round icon-only button; `label` is required for screen readers. */
export const IconButton = forwardRef<HTMLButtonElement, IconButtonProps>(function IconButton(
  { label, tone = 'default', header, className, children, type = 'button', ...rest }, ref) {
  return (
    <button ref={ref} type={type} aria-label={label} title={label}
      className={cn(header ? 'hdr-btn' : 'icon-btn', tone === 'danger' && 'danger', className)} {...rest}>
      <span className="ic" aria-hidden>{children}</span>
    </button>
  );
});
