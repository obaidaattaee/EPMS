import type { ReactNode } from 'react';
import { FileText, Sparkles } from 'lucide-react';

export function DiffInline({ removed, added }: { removed?: ReactNode; added?: ReactNode }) {
  return <span>{removed && <del className="diff-del">{removed}</del>}{removed && added && ' '}{added && <ins className="diff-ins no-underline">{added}</ins>}</span>;
}

export function AiLabel({ children }: { children: ReactNode }) {
  return <span className="ai-label"><Sparkles className="ic" aria-hidden />{children}</span>;
}

/** Citation to a clause of a document version; IDs stay LTR inside RTL text. */
export function CitationChip({ code, version, clause, href }: { code: string; version: string; clause: string; href?: string }) {
  const body = <><FileText className="ic" aria-hidden /><span className="ltr">{`${code} · v${version} · §${clause}`}</span></>;
  return href ? <a className="cite" href={href}>{body}</a> : <span className="cite">{body}</span>;
}

const heatColor = (v: number) => (v >= 90 ? 'var(--success)' : v >= 70 ? 'var(--green-soft)' : v >= 50 ? 'var(--warning-soft)' : v > 0 ? 'var(--danger-soft)' : 'var(--surface-3)');
// Light fills (success, green-soft) keep ink text in both themes; themed soft fills follow --text.
const heatText = (v: number) => (v >= 70 ? '#001E2B' : 'var(--text)');

/** Coverage heatmap: rows × columns of 0–100 values. */
export function Heatmap({ rows, cols, values, label }: { rows: readonly string[]; cols: readonly string[]; values: readonly (readonly number[])[]; label: string }) {
  return (
    <div className="heat" role="table" aria-label={label} style={{ gridTemplateColumns: `minmax(90px, 1.4fr) repeat(${cols.length}, 1fr)` }}>
      <div role="row" className="contents">
        <span role="columnheader" />
        {cols.map((c) => <span key={c} role="columnheader" className="hl justify-center">{c}</span>)}
      </div>
      {rows.map((r, ri) => (
        <div key={r} role="row" className="contents">
          <span role="rowheader" className="hl">{r}</span>
          {cols.map((c, ci) => {
            const v = values[ri]?.[ci] ?? 0;
            return <span key={c} role="cell" className="cell num" style={{ background: heatColor(v), color: heatText(v) }} title={`${r} · ${c}: ${v}%`}>{v}</span>;
          })}
        </div>
      ))}
    </div>
  );
}

const riskColor = (score: number) => (score >= 15 ? '#C42828' : score >= 8 ? '#E9A100' : score >= 4 ? '#00A35C' : '#00684A');
// White on the deep fills, ink on the bright ones (amber, green-mid) for ≥ 4.5:1.
const riskText = (score: number) => (score >= 15 || score < 4 ? '#fff' : '#001E2B');

/** 5 × 5 likelihood × impact matrix; cells show the count of items. */
export function RiskMatrix({ counts, likelihoodLabel, impactLabel }: { counts: readonly (readonly number[])[]; likelihoodLabel: string; impactLabel: string }) {
  return (
    <div className="flex flex-col gap-1" role="table" aria-label={`${likelihoodLabel} × ${impactLabel}`}>
      <div className="risk">
        {[5, 4, 3, 2, 1].map((l) => (
          <div key={l} className="contents" role="row">
            <span className="rl" role="rowheader">{l}</span>
            {[1, 2, 3, 4, 5].map((i) => {
              const n = counts[5 - l]?.[i - 1] ?? 0;
              return <span key={i} role="cell" className="rc num" style={{ background: riskColor(l * i), color: riskText(l * i), opacity: n ? 1 : 0.35 }} title={`${likelihoodLabel} ${l} · ${impactLabel} ${i}: ${n}`}>{n || ''}</span>;
            })}
          </div>
        ))}
        <span />
        {[1, 2, 3, 4, 5].map((i) => <span key={i} className="rl">{i}</span>)}
      </div>
      <div className="flex justify-between text-[11px] muted ps-6"><span>{impactLabel}</span><span>{likelihoodLabel} ↑</span></div>
    </div>
  );
}
