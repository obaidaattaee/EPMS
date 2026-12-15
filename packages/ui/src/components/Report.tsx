import type { ReactNode } from 'react';

/** Half-doughnut gauge (SVG, 0–100): the compliance index in the dashboard hero and "steps within SLA". A dial: it fills start → end in both directions. */
export function Gauge({ value, width = 230, color = '#00ED64', track = 'rgba(255,255,255,.14)', label, caption, textColor = 'currentColor' }: {
  value: number; width?: number; color?: string; track?: string; label: string; caption?: ReactNode; textColor?: string;
}) {
  const v = Math.max(0, Math.min(100, value));
  const h = width / 2 + 10, stroke = width * 0.11, r = width / 2 - stroke / 2 - 2, cx = width / 2, cy = width / 2;
  const len = Math.PI * r;
  const arc = `M ${cx - r} ${cy} A ${r} ${r} 0 0 1 ${cx + r} ${cy}`;
  return (
    <div className="relative" style={{ width, height: h }} role="img" aria-label={`${label}: ${Math.round(v)}`}>
      <svg width={width} height={h} viewBox={`0 0 ${width} ${h}`} aria-hidden>
        <path d={arc} fill="none" stroke={track} strokeWidth={stroke} strokeLinecap="round" />
        <path d={arc} fill="none" stroke={color} strokeWidth={stroke} strokeLinecap="round" strokeDasharray={`${(v / 100) * len} ${len}`} />
      </svg>
      <div className="absolute inset-x-0 flex flex-col items-center" style={{ top: h * 0.38, color: textColor }}>
        <span className="num font-bold leading-none" style={{ fontSize: width * 0.165 }}>{Math.round(v)}</span>
        {caption && <span className="text-[11px] opacity-80 mt-1 text-center">{caption}</span>}
      </div>
    </div>
  );
}

export interface FunnelStage { key: string; label: ReactNode; count: number; color: string; icon?: ReactNode; href?: string }

/** Pipeline funnel: bars of decreasing width (Draft → In review → Approved → Published). */
export function Funnel({ stages, label }: { stages: readonly FunnelStage[]; label: string }) {
  return (
    <div className="funnel" role="list" aria-label={label}>
      {stages.map((s, i) => {
        const body = <><span className="flex items-center gap-2">{s.icon && <span className="ic" aria-hidden>{s.icon}</span>}<span>{s.label}</span></span><span className="num">{s.count}</span></>;
        const style = { width: `${100 - i * 14}%`, background: s.color };
        return s.href
          ? <a key={s.key} role="listitem" className="fs" href={s.href} style={style} data-stage={s.key}>{body}</a>
          : <div key={s.key} role="listitem" className="fs" style={style} data-stage={s.key}>{body}</div>;
      })}
    </div>
  );
}
