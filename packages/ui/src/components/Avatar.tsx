import { cn } from '../cn';

// All ≥ 4.5:1 against white initials (WCAG AA for small bold text).
const PALETTE = ['#00684A', '#0156C7', '#6A2FD9', '#B4430F', '#3D4F9F', '#00596B', '#A3206E', '#3D4F5B'];
export const initials = (name: string) =>
  name.replace(/^(Dr\.|د\.)\s*/, '').split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p.replace(/^Al-/, '')[0] ?? '').join('').toUpperCase();
const colorFor = (seed: string) => PALETTE[[...seed].reduce((h, ch) => (h * 31 + ch.charCodeAt(0)) >>> 0, 7) % PALETTE.length];

export function Avatar({ name, seed, size }: { name: string; seed?: string; size?: 'sm' | 'lg' | 'xl' }) {
  return <span className={cn('avatar', size)} style={{ background: colorFor(seed ?? name) }} role="img" aria-label={name}>{initials(name)}</span>;
}

export function AvatarStack({ people, max = 4 }: { people: readonly { name: string; id: string }[]; max?: number }) {
  const shown = people.slice(0, max), extra = people.length - shown.length;
  return (
    <span className="av-stack">
      {shown.map((p) => <Avatar key={p.id} name={p.name} seed={p.id} size="sm" />)}
      {extra > 0 && <span className="avatar sm" style={{ background: 'var(--surface-3)', color: 'var(--text-2)' }}>+{extra}</span>}
    </span>
  );
}
