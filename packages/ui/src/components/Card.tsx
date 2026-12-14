import type { HTMLAttributes, ReactNode } from 'react';
import { TrendingDown, TrendingUp, Minus } from 'lucide-react';
import { cn } from '../cn';

export function Card({ lift, className, ...rest }: HTMLAttributes<HTMLDivElement> & { lift?: boolean }) {
  return <div className={cn('card', lift && 'lift', className)} {...rest} />;
}

export function CardHeader({ title, subtitle, icon, actions, count, tone = 't-navy' }: { title: ReactNode; subtitle?: ReactNode; icon?: ReactNode; actions?: ReactNode; count?: ReactNode; tone?: string }) {
  return (
    <div className="card-h">
      {icon && <span className={`tile sm ${tone}`} aria-hidden><span className="ic">{icon}</span></span>}
      <div className="min-w-[9rem] flex-1">
        <h3 className="card-title">{title}{count !== undefined && <span className="card-count">{count}</span>}</h3>
        {subtitle && <div className="card-sub">{subtitle}</div>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}

export function CardBody({ className, ...rest }: HTMLAttributes<HTMLDivElement>) {
  return <div className={cn('card-b', className)} {...rest} />;
}

/** Tiny inline trend line (SVG, no chart library). Direction-neutral: time runs start → end. */
export function Sparkline({ data, color = 'var(--brand)', height = 36, label }: { data: readonly number[]; color?: string; height?: number; label?: string }) {
  if (data.length < 2) return null;
  const w = 120;
  const min = Math.min(...data), max = Math.max(...data), span = max - min || 1;
  const pts = data.map((v, i) => `${(i / (data.length - 1)) * w},${height - 4 - ((v - min) / span) * (height - 8)}`).join(' ');
  return (
    <svg className="spark w-full rtl:-scale-x-100" viewBox={`0 0 ${w} ${height}`} preserveAspectRatio="none" role={label ? 'img' : undefined} aria-label={label} aria-hidden={label ? undefined : true}>
      <polyline points={`0,${height} ${pts} ${w},${height}`} fill={color} opacity=".08" stroke="none" />
      <polyline points={pts} fill="none" stroke={color} strokeWidth="2" strokeLinejoin="round" strokeLinecap="round" vectorEffect="non-scaling-stroke" />
    </svg>
  );
}

export interface KpiTileProps { label: ReactNode; value: ReactNode; icon?: ReactNode; tone?: 'navy' | 'sky' | 'violet' | 'amber' | 'red' | 'green'; trend?: { dir: 'up' | 'down' | 'flat'; text: ReactNode; /** colour by meaning when up is bad news (e.g. overdue): defaults to the direction */ tone?: 'good' | 'bad' }; spark?: readonly number[] }
export function KpiTile({ label, value, icon, tone = 'navy', trend, spark }: KpiTileProps) {
  const TrendIcon = trend?.dir === 'up' ? TrendingUp : trend?.dir === 'down' ? TrendingDown : Minus;
  return (
    <Card className="kpi">
      <div className="kpi-top">
        <span className="kpi-l">{label}</span>
        {icon && <span className={cn('tile sm', `t-${tone}`)} aria-hidden><span className="ic">{icon}</span></span>}
      </div>
      <div className="flex items-end gap-2">
        <span className="kpi-v num">{value}</span>
        {trend && <span className={cn('trend', trend.tone === 'bad' ? 'down' : trend.tone === 'good' ? 'up' : trend.dir)}><TrendIcon className="ic" aria-hidden />{trend.text}</span>}
      </div>
      {spark && <Sparkline data={spark} />}
    </Card>
  );
}

export function Callout({ icon, children, className }: { icon?: ReactNode; children: ReactNode; className?: string }) {
  return <div className={cn('callout flex gap-2 items-start', className)}>{icon && <span className="ic mt-0.5" aria-hidden>{icon}</span>}<div>{children}</div></div>;
}
