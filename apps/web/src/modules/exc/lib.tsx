import { Crosshair } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Chip, cn, type ChipTone } from '@epms/ui';
import type { ExcStatus, RiskCell, RiskLevel } from './types';

export const EXC_KEY = ['exc'] as const;

/** EXC-03: score = likelihood × impact; Low 1–4, Medium 5–9, High 10–16, Critical 17–25 (same boundaries as the server). */
export const riskLevelOf = (score: number): RiskLevel => (score <= 4 ? 'low' : score <= 9 ? 'medium' : score <= 16 ? 'high' : 'critical');

/** Matrix colours by level (mockup legend). Ink on the bright fills, white on the reds, for ≥ 4.5:1. */
export const RISK_FILL: Record<RiskLevel, string> = { low: '#00A35C', medium: '#E9A100', high: '#DB3030', critical: '#970606' };
const RISK_INK: Record<RiskLevel, string> = { low: '#001E2B', medium: '#001E2B', high: '#fff', critical: '#fff' };
const RISK_TONE: Record<RiskLevel, ChipTone> = { low: 'green', medium: 'amber', high: 'red', critical: 'dark' };
export const RISK_LEVELS: readonly RiskLevel[] = ['low', 'medium', 'high', 'critical'];

const STATUS_TONE: Record<ExcStatus, ChipTone> = {
  draft: 'slate', pending: 'amber', approved: 'green', rejected: 'red', expired: 'red', closed: 'slate', revoked: 'dark',
};

export function RiskChip({ level, score }: { level: RiskLevel; score?: number }) {
  const { t } = useTranslation();
  return <Chip tone={RISK_TONE[level]} data-testid="exc-risk" data-level={level}>{t(`exc.risk.${level}`)}{score !== undefined && <span className="num"> · {score}</span>}</Chip>;
}

export function ExcStatusChip({ status }: { status: ExcStatus }) {
  const { t } = useTranslation();
  return <Chip tone={STATUS_TONE[status]} data-testid="exc-status" data-status={status}>{t(`exc.status.${status}`)}</Chip>;
}

/** Live score badge for the request form (EXC-03). */
export function RiskBadge({ likelihood, impact }: { likelihood: number; impact: number }) {
  const { t } = useTranslation();
  const score = likelihood * impact;
  const level = riskLevelOf(score);
  return (
    <div className="p-3 rounded-xl text-center min-w-[110px]" style={{ background: `${RISK_FILL[level]}24` }} data-testid="exc-live-risk" data-level={level} aria-live="polite">
      <div className="text-[22px] font-bold num" style={{ color: level === 'medium' ? '#946200' : RISK_FILL[level] }}>{score}</div>
      <div className="text-[11px] font-semibold">{t(`exc.risk.${level}`)}</div>
    </div>
  );
}

/**
 * 5 × 5 likelihood (rows, 5 at the top) × impact (columns) matrix. With `onPick`, cells with items are buttons that filter the register
 * (`?cell=l-i`); with `mark`, one cell is highlighted (detail page); with `showScore`, cells print their score (rules page).
 */
export function ExcRiskMatrix({ cells, selected, onPick, mark, showScore }: {
  cells?: readonly RiskCell[]; selected?: [number, number] | null; onPick?: (l: number, i: number) => void; mark?: [number, number]; showScore?: boolean;
}) {
  const { t } = useTranslation();
  const count = (l: number, i: number) => cells?.find((c) => c.likelihood === l && c.impact === i)?.count ?? 0;
  return (
    <div className="flex flex-col gap-1" data-testid="exc-matrix">
      <div className="risk" role="group" aria-label={t('exc.matrix.aria')}>
        {[5, 4, 3, 2, 1].map((l) => (
          <div key={l} className="contents">
            <span className="rl" aria-hidden>{l}</span>
            {[1, 2, 3, 4, 5].map((i) => {
              const level = riskLevelOf(l * i);
              const n = count(l, i);
              const marked = mark && mark[0] === l && mark[1] === i;
              const on = selected && selected[0] === l && selected[1] === i;
              const lit = showScore || marked || (cells ? n > 0 : false);
              const style = { background: RISK_FILL[level], color: RISK_INK[level], opacity: lit ? 1 : 0.18, outline: on ? '3px solid var(--text)' : undefined, outlineOffset: on ? 1 : undefined };
              const label = t('exc.matrix.cell', { l, i, score: l * i, level: t(`exc.risk.${level}`), count: n });
              if (onPick && n > 0) {
                return (
                  <button key={i} type="button" className="rc num" style={style} aria-label={label} aria-pressed={!!on} onClick={() => onPick(l, i)}
                    data-testid="exc-cell" data-cell={`${l}-${i}`}>{n}</button>
                );
              }
              return (
                <span key={i} role="img" className={cn('rc num')} style={style} aria-label={label} title={label} data-testid="exc-cell" data-cell={`${l}-${i}`}>
                  {marked ? <Crosshair className="ic" aria-hidden /> : showScore ? l * i : n || ''}
                </span>
              );
            })}
          </div>
        ))}
        <span />
        {[1, 2, 3, 4, 5].map((i) => <span key={i} className="rl" aria-hidden>{i}</span>)}
      </div>
      <div className="flex justify-between text-[11px] muted ps-6"><span>↑ {t('exc.likelihood')}</span><span>{t('exc.impact')} →</span></div>
    </div>
  );
}

export function RiskLegend() {
  const { t } = useTranslation();
  const ranges: Record<RiskLevel, string> = { low: '1–4', medium: '5–9', high: '10–16', critical: '17–25' };
  return (
    <div className="legend mt-3">
      {RISK_LEVELS.map((l) => <span key={l}><i className="dot-s" style={{ background: RISK_FILL[l] }} />{t(`exc.risk.${l}`)} <span className="num" dir="ltr">{ranges[l]}</span></span>)}
    </div>
  );
}

/** "In 12 days" / "12 days ago" / "Today" for an expiry date. */
export function useDaysText() {
  const { t } = useTranslation();
  return (days: number) => (days === 0 ? t('exc.days.today') : days > 0 ? t('exc.days.in', { count: days }) : t('exc.days.ago', { count: -days }));
}

/** Inbox subtitle from the exception source: `DOC §x|start|expiry`. */
export function parseSubtitle(s: string | null): { doc: string; start: string | null; expiry: string | null } | null {
  if (!s) return null;
  const [doc, start, expiry] = s.split('|');
  return { doc: doc ?? '', start: start || null, expiry: expiry || null };
}

/** Inbox risk label from the exception source: `level:score`. */
export function parseRiskLabel(s: string | null): { level: RiskLevel; score: number } | null {
  const m = s ? /^(low|medium|high|critical):(\d+)$/.exec(s) : null;
  return m ? { level: m[1] as RiskLevel, score: Number(m[2]) } : null;
}

export type RegSearch = { cell?: string; status?: string; risk?: string; department?: string; document?: string };
export const REGISTER_PAGE = 50;

/** The register's server filter (G-M14-2): matrix cell (open only unless a status is picked), status, risk, department, document, search. */
export function registerFilter(s: RegSearch, needle: string): string {
  const params = new URLSearchParams();
  const cell = /^([1-5])-([1-5])$/.exec(s.cell ?? '');
  if (cell) { params.set('l', cell[1]!); params.set('i', cell[2]!); params.set('status', s.status ?? 'approved,pending'); }
  else if (s.status) params.set('status', s.status);
  if (s.risk) params.set('risk', s.risk);
  if (s.department) params.set('department', s.department);
  if (s.document?.trim()) params.set('document', s.document.trim().toUpperCase());
  if (needle.trim()) params.set('q', needle.trim());
  return params.toString();
}
