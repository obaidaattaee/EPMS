import type { HTMLAttributes, ReactNode } from 'react';
import { CircleAlert } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { cn } from '../cn';

export type ChipTone = 'grey' | 'amber' | 'sky' | 'green' | 'violet' | 'slate' | 'dark' | 'red' | 'teal' | 'navy' | 'outline';
export const CHIP_TONES: readonly ChipTone[] = ['grey', 'amber', 'sky', 'green', 'violet', 'slate', 'dark', 'red', 'teal', 'navy', 'outline'];

export interface ChipProps extends HTMLAttributes<HTMLSpanElement> { tone?: ChipTone; dot?: boolean; icon?: ReactNode }
export function Chip({ tone = 'grey', dot = true, icon, className, children, ...rest }: ChipProps) {
  return (
    <span className={cn('chip', `chip-${tone}`, !dot && 'nodot', className)} {...rest}>
      {icon && <span className="ic" aria-hidden>{icon}</span>}
      {children}
    </span>
  );
}

/** Document lifecycle → chip tone (DESIGN.md "Status chips"). */
export const STATUS_TONES = {
  draft: 'grey', in_review: 'amber', approved: 'sky', published: 'green', under_revision: 'violet', retired: 'slate', archived: 'dark', superseded: 'outline',
} as const satisfies Record<string, ChipTone>;
export type LifecycleStatus = keyof typeof STATUS_TONES;

export function StatusChip({ status }: { status: LifecycleStatus }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONES[status]}>{t(`status.${status}`)}</Chip>;
}

/** Overdue flag: danger icon + text, not a chip. */
export function OverdueFlag() {
  const { t } = useTranslation();
  return <span className="flag"><CircleAlert className="ic" aria-hidden />{t('status.overdue')}</span>;
}

export function Tag({ className, ...rest }: HTMLAttributes<HTMLSpanElement>) {
  return <span className={cn('tag', className)} {...rest} />;
}

export function Badge({ count, className }: { count: number; className?: string }) {
  if (count <= 0) return null;
  return <span className={cn('badge', className)}>{count > 99 ? '99+' : count}</span>;
}
