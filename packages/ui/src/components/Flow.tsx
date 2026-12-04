import type { ReactNode } from 'react';
import { Check, X } from 'lucide-react';
import { cn } from '../cn';

/** Horizontal wizard stepper. `current` is 0-based. */
export function Stepper({ steps, current, label }: { steps: readonly ReactNode[]; current: number; label: string }) {
  return (
    <ol className="stepper" aria-label={label}>
      {steps.map((s, i) => (
        <li key={i} className="contents">
          {i > 0 && <span className={cn('step-line', i <= current && 'done')} aria-hidden />}
          <span className={cn('step', i === current && 'on', i < current && 'done')} aria-current={i === current ? 'step' : undefined}>
            <span className="n">{i < current ? <Check className="ic" aria-hidden /> : i + 1}</span>{s}
          </span>
        </li>
      ))}
    </ol>
  );
}

export type TrackerState = 'done' | 'cur' | 'rej' | 'todo';
/** Vertical approval tracker. */
export function Tracker({ steps }: { steps: readonly { title: ReactNode; meta?: ReactNode; state: TrackerState }[] }) {
  return (
    <ol className="tracker">
      {steps.map((s, i) => (
        <li key={i} className={cn('tr-step', s.state)}>
          <span className="tr-dot" aria-hidden>{s.state === 'done' ? <Check className="ic" /> : s.state === 'rej' ? <X className="ic" /> : <span className="text-[11px] font-bold">{i + 1}</span>}</span>
          <div className="min-w-0 pt-0.5"><div className="font-semibold text-[13.5px]">{s.title}</div>{s.meta && <div className="text-[12px] muted">{s.meta}</div>}</div>
        </li>
      ))}
    </ol>
  );
}

export function Timeline({ items }: { items: readonly { icon: ReactNode; title: ReactNode; meta?: ReactNode; tone?: string }[] }) {
  return (
    <ol className="timeline">
      {items.map((it, i) => (
        <li key={i} className="tl-item">
          <span className={cn('tile sm z-[1]', `t-${it.tone ?? 'navy'}`)} aria-hidden><span className="ic">{it.icon}</span></span>
          <div className="min-w-0 pt-1"><div className="text-[13.5px] font-medium">{it.title}</div>{it.meta && <div className="text-[12px] muted">{it.meta}</div>}</div>
        </li>
      ))}
    </ol>
  );
}
