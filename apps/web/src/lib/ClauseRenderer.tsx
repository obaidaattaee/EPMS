import type { ReactNode } from 'react';
import { cn } from '@epms/ui';

/** One numbered row: from the API's clause projection or from `project()` over editor JSON (@epms/editor). */
export interface ClauseRow { key: string; number: string; heading: boolean; text: string; lang?: string }

/**
 * Read-only numbered clauses (M04 contract for M05 version diffs, M06 side-by-side translation, M10 acknowledgment reading,
 * M15 mapping badges and M22 AI views). Each clause gets the id `c{number}` (deep links), keeps its stable key in `data-key`,
 * and `aside` lets the caller add something per clause (a diff marker, a mapping chip) without forking the renderer.
 */
export function ClauseRenderer({ rows, highlight, aside, className, testId }: {
  rows: ClauseRow[];
  /** Number of the clause to flash (deep link target). */
  highlight?: string | null;
  aside?: (row: ClauseRow) => ReactNode;
  className?: string;
  testId?: string;
}) {
  return (
    <article className={cn('max-w-[820px]', className)} data-testid={testId}>
      {rows.map((c) => {
        const id = `c${c.number}`;
        const extra = aside?.(c);
        return c.heading
          ? <h3 key={c.key} id={id} data-key={c.key} lang={c.lang} dir="auto" className="text-[16px] font-bold mt-6 first:mt-0 scroll-mt-24">{c.number}. {c.text}{extra}</h3>
          : (
            <p key={c.key} id={id} data-key={c.key} lang={c.lang} dir="auto"
              className={cn('mt-3 leading-7 scroll-mt-24 rounded-lg px-2 -mx-2 transition-colors', highlight === id && 'bg-[var(--feature)]')}>
              <b className="me-2 num">{c.number}</b>{c.text}{extra}
            </p>
          );
      })}
    </article>
  );
}
