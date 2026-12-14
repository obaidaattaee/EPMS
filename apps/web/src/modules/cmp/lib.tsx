import { useTranslation } from '@epms/i18n';
import { Chip, type ChipTone } from '@epms/ui';
import type { CoverageLevel } from './types';

export const CMP_KEY = ['cmp'] as const;

const COVERAGE_TONE: Record<CoverageLevel, ChipTone> = { full: 'green', partial: 'amber', none: 'red' };

/** Full / Partial / None, with "via equivalence" (CMP-06) and "pending" (approved, not yet published) as small suffixes. */
export function CoverageChip({ level, via, pending }: { level: CoverageLevel; via?: boolean; pending?: boolean }) {
  const { t } = useTranslation();
  return (
    <span className="inline-flex items-center gap-1 flex-wrap">
      <Chip tone={COVERAGE_TONE[level]} data-testid="cmp-coverage" data-level={level}>{t(`cmp.cov.${level}`)}</Chip>
      {via && <span className="tag" data-testid="cmp-via">{t('cmp.cov.via')}</span>}
      {pending && <span className="tag" data-testid="cmp-pending">{t('cmp.cov.pending')}</span>}
    </span>
  );
}

/** "#RRGGBB" + alpha → rgba(). */
export function hexA(hex: string, a: number) {
  const n = Number.parseInt(hex.replace('#', ''), 16);
  return `rgba(${(n >> 16) & 255},${(n >> 8) & 255},${n & 255},${Math.max(0, Math.min(1, a)).toFixed(3)})`;
}

/** Heatmap fill (mockup): red under 40 %, amber to 70 %, teal above, each getting stronger with the value. Ink switches at 60 %. */
/** Opaque mix of a colour with white: `t` = 0 is white, 1 the colour. Opaque so text contrast is the same on light and dark themes. */
export function tint(hex: string, t: number) {
  const n = Number.parseInt(hex.replace('#', ''), 16);
  const k = Math.max(0, Math.min(1, t));
  const ch = (c: number) => Math.round(255 - (255 - c) * k);
  return `rgb(${ch((n >> 16) & 255)},${ch((n >> 8) & 255)},${ch(n & 255)})`;
}
/**
 * Heat cell fill (M15 §7.4): red below 40%, amber to 69%, teal from 70%, deeper as the share grows. The mockup puts white text on every cell
 * over 60%, which fails WCAG AA on amber and mid teal, so tints carry navy text and only the deep teal (≥ 85%) carries white.
 */
export const heatFill = (v: number) =>
  v < 40 ? tint('#DB3030', 0.22 + v / 200) : v < 70 ? tint('#E9A100', 0.35 + (v - 40) / 120) : v < 85 ? tint('#00869B', 0.3 + (v - 70) / 60) : tint('#00697A', 0.9 + (v - 85) / 150);
export const heatInk = (v: number) => (v >= 85 ? '#fff' : '#14213D');

/** Percentage of a domain (0 when empty), rounded like the server (away from zero). */
export const pctOf = (mapped: number, total: number) => (total > 0 ? Math.round((mapped / total) * 100) : 0);

/** The framework colour as a small dot. */
export function FwDot({ color }: { color: string }) {
  return <i className="dot-s shrink-0" style={{ background: color }} aria-hidden />;
}

/** A progress bar in the framework's own colour (mockup), with its value for assistive tech. */
export function FwBar({ value, color, label, thick }: { value: number; color: string; label: string; thick?: boolean }) {
  const v = Math.max(0, Math.min(100, value));
  return (
    <div className={`bar ${thick ? 'thick' : 'thin'}`} role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(v)} aria-label={label}>
      <span style={{ width: `${v}%`, background: color }} />
    </div>
  );
}
