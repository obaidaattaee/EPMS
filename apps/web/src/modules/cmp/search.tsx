import { useMemo } from 'react';
import { Link } from '@tanstack/react-router';
import { ShieldCheck } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { perm } from '@epms/permissions';
import { Card, CardHeader } from '@epms/ui';
import { useSession } from '../../lib/session';
import { CMP_KEY, CoverageChip } from './lib';
import type { ControlInfo } from './types';

/** Who finds controls in global search: the same people who open control pages (M15 §7). */
export const CONTROL_SEARCH_RULE = perm('cmp.manage_mapping', 'all', 'view');

/** "A.8.24 · Use of cryptography (ISO 27001)" in the UI language. */
export function controlLabel(c: Pick<ControlInfo, 'code' | 'titleEn' | 'titleAr' | 'frameworkShort'>, lang: string): string {
  const title = (lang === 'ar' ? c.titleAr ?? c.titleEn : c.titleEn ?? c.titleAr) ?? '';
  return `${c.code}${title ? ` · ${title}` : ''} (${c.frameworkShort})`;
}

/** Controls whose code or title matches (G-M15-1, M15 §3: global search finds a control code). */
export function useControlSearch(q: string, limit = 8, enabled = true) {
  const { can } = useSession();
  const on = enabled && q.trim().length >= 2 && can(CONTROL_SEARCH_RULE);
  const res = useApiQuery<{ items: ControlInfo[] }>([...CMP_KEY, 'control-search', q.trim(), limit], `/controls/search?limit=${limit}&q=${encodeURIComponent(q.trim())}`,
    { enabled: on, staleTime: 30_000 });
  return useMemo(() => (on ? res.data?.items ?? [] : []), [on, res.data]);
}

/** The "Controls" card on the search results page. */
export function ControlResults({ q }: { q: string }) {
  const { t, i18n } = useTranslation();
  const items = useControlSearch(q, 10);
  if (!items.length) return null;
  return (
    <Card className="mb-4" data-testid="search-controls">
      <CardHeader icon={<ShieldCheck />} title={t('cmp.search.title')} count={`· ${items.length}`} />
      <ul className="divide-y divide-[var(--border)]">
        {items.map((c) => (
          <li key={c.id}>
            <Link to="/controls/$code" params={{ code: c.id }} className="flex items-center gap-3 px-4 py-3 hover:bg-[var(--surface-2)] focus-visible:bg-[var(--surface-2)]">
              <span className="min-w-0 flex-1 truncate" dir="auto"><span className="id me-1">{c.code}</span>{(i18n.language === 'ar' ? c.titleAr ?? c.titleEn : c.titleEn ?? c.titleAr) ?? ''}</span>
              <span className="muted text-[12px] shrink-0">{c.frameworkShort}</span>
              <CoverageChip level={c.coverage} via={c.viaEquivalence} />
            </Link>
          </li>
        ))}
      </ul>
    </Card>
  );
}
