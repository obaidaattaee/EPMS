import type { ReactNode } from 'react';
import { cn } from '../cn';

export type BarTone = 'brand' | 'success' | 'warning' | 'danger' | 'info' | 'violet' | 'teal' | 'muted';
export function ProgressBar({ value, tone = 'brand', size, label }: { value: number; tone?: BarTone; size?: 'thin' | 'thick'; label: string }) {
  const v = Math.max(0, Math.min(100, value));
  return (
    <div className={cn('bar', size)} role="progressbar" aria-valuenow={Math.round(v)} aria-valuemin={0} aria-valuemax={100} aria-label={label}>
      <span className={`bg-${tone}`} style={{ width: `${v}%` }} />
    </div>
  );
}

export function StackedBar({ segments, label }: { segments: readonly { value: number; tone: BarTone; label: string }[]; label: string }) {
  const total = segments.reduce((s, x) => s + x.value, 0) || 1;
  return (
    <div className="bar stack thick" role="img" aria-label={`${label}: ${segments.map((s) => `${s.label} ${s.value}`).join(', ')}`}>
      {segments.map((s) => <span key={s.label} className={`bg-${s.tone}`} style={{ width: `${(s.value / total) * 100}%` }} />)}
    </div>
  );
}

/** Circular gauge (SVG). Starts at 12 o'clock and runs clockwise in both directions (a dial, not text). */
export function Ring({ value, size = 96, stroke = 10, color = 'var(--brand)', track = 'var(--surface-3)', label, children }: { value: number; size?: number; stroke?: number; color?: string; track?: string; label: string; children?: ReactNode }) {
  const r = (size - stroke) / 2, c = 2 * Math.PI * r, v = Math.max(0, Math.min(100, value));
  return (
    <div className="ring-wrap" style={{ width: size, height: size }} role="img" aria-label={`${label}: ${Math.round(v)}%`}>
      <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`} aria-hidden>
        <circle cx={size / 2} cy={size / 2} r={r} fill="none" stroke={track} strokeWidth={stroke} />
        <circle cx={size / 2} cy={size / 2} r={r} fill="none" stroke={color} strokeWidth={stroke} strokeLinecap="round"
          strokeDasharray={`${(v / 100) * c} ${c}`} transform={`rotate(-90 ${size / 2} ${size / 2})`} />
      </svg>
      <div className="ring-c">{children ?? <span className="text-[20px] font-medium num">{Math.round(v)}%</span>}</div>
    </div>
  );
}
