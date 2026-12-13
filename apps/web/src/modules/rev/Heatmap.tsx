import { useMemo, useRef, type KeyboardEvent } from 'react';
import { useTranslation } from '@epms/i18n';
import { cn } from '@epms/ui';
import { useFmt } from '../adm/components';
import type { CalendarDay } from './types';

const WEEKS = 53;
const DAY_MS = 86_400_000;

const iso = (d: Date) => d.toISOString().slice(0, 10);
const parse = (s: string) => new Date(`${s}T00:00:00Z`);

/** Colour level for a count: 0 → empty, then 1, 2, 3+. */
export const heatLevel = (n: number) => Math.min(3, Math.max(0, n));

/** The 53 × 7 grid that starts on the Monday of the week containing `today` (UTC calendar days, tenant "today" from the server). */
export function heatCells(today: string) {
  const t = parse(today);
  const start = new Date(t.getTime() - ((t.getUTCDay() + 6) % 7) * DAY_MS);
  return Array.from({ length: WEEKS * 7 }, (_, i) => iso(new Date(start.getTime() + i * DAY_MS)));
}

/**
 * Review calendar heatmap (M13 §7.1): each square is a day over the next 12 months; darker means more reviews due, red marks days already
 * overdue. Days are buttons with full labels; arrow keys move by a day (up/down) or a week (start/end, mirrored in Arabic).
 */
export function Heatmap({ today, days, selected, onSelect }: { today: string; days: CalendarDay[]; selected?: string; onSelect: (date?: string) => void }) {
  const { t, i18n } = useTranslation();
  const fmt = useFmt();
  const refs = useRef<(HTMLButtonElement | null)[]>([]);
  const cells = useMemo(() => heatCells(today), [today]);
  const byDay = useMemo(() => new Map(days.map((d) => [d.date, d])), [days]);
  // One tab stop: the selected day, else today.
  const focusIndex = Math.max(0, cells.indexOf(selected && cells.includes(selected) ? selected : today));
  const months = useMemo(() => {
    const out: { week: number; label: string }[] = [];
    let last = -1;
    for (let w = 0; w < WEEKS; w++) {
      const m = parse(cells[w * 7]!).getUTCMonth();
      if (m !== last) { out.push({ week: w, label: fmt.day(cells[w * 7]!, { month: 'short' }) }); last = m; }
    }
    return out;
  }, [cells, fmt]);
  const rtl = i18n.dir() === 'rtl';

  const onKey = (e: KeyboardEvent, i: number) => {
    const step: Record<string, number> = { ArrowUp: -1, ArrowDown: 1, ArrowLeft: rtl ? 7 : -7, ArrowRight: rtl ? -7 : 7, Home: -(i % 7), End: 6 - (i % 7) };
    const d = step[e.key];
    if (d === undefined) return;
    e.preventDefault();
    const next = Math.min(cells.length - 1, Math.max(0, i + d));
    refs.current[next]?.focus();
  };

  return (
    <div className="overflow-x-auto" data-testid="rev-heatmap">
      <div className="inline-block">
        <div className="relative h-4 text-[11px] muted ms-14" aria-hidden>
          {months.map((m) => <span key={m.week} className="absolute" style={{ insetInlineStart: m.week * 16 }}>{m.label}</span>)}
        </div>
        <div className="flex gap-2">
          <div className="grid grid-rows-7 gap-[3px] text-[10px] muted w-12 shrink-0" aria-hidden>
            {[0, 1, 2, 3, 4, 5, 6].map((r) => <span key={r} className="h-[13px] leading-[13px] truncate">{r % 2 === 0 ? fmt.weekday((r + 1) % 7, 'short') : ''}</span>)}
          </div>
          <div className="cal" role="group" aria-label={t('rev.cal.title')}>
            {cells.map((date, i) => {
              const d = byDay.get(date);
              const n = d?.count ?? 0;
              const past = date < today;
              const label = n ? t('rev.cal.day', { date: fmt.day(date, { dateStyle: 'full' }), count: n }) : fmt.day(date, { dateStyle: 'full' });
              return (
                <button key={date} type="button" ref={(el) => { refs.current[i] = el; }} tabIndex={i === focusIndex ? 0 : -1}
                  className={cn(past ? (d?.overdueCount ? 'od' : 'past') : n ? `l${heatLevel(n)}` : '', n > 0 && 'has', selected === date && 'sel')}
                  aria-label={label} aria-pressed={selected === date} title={label} data-date={date} data-count={n}
                  onKeyDown={(e) => onKey(e, i)} onClick={() => n > 0 && onSelect(selected === date ? undefined : date)} />
              );
            })}
          </div>
        </div>
      </div>
    </div>
  );
}

export function HeatLegend() {
  const { t } = useTranslation();
  return (
    <div className="hidden md:flex items-center gap-1.5 text-[11.5px] muted" aria-hidden>
      <span>{t('rev.cal.less')}</span>
      <span className="cal !flex gap-[3px]">{[0, 1, 2, 3].map((l) => <i key={l} className={l ? `l${l}` : ''} />)}</span>
      <span>{t('rev.cal.more')}</span>
      <span className="ms-3 inline-flex items-center gap-1"><span className="cal !flex"><i className="od" /></span>{t('rev.stage.overdue')}</span>
    </div>
  );
}
