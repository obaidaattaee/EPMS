import { useCallback } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { EyeOff, Globe, Lock, Star } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Chip, IconButton, toast, cn, type ChipTone } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../iam/lib';
import { DynIcon } from '../adm/icons';
import type { CategoryRef, Classification, DocumentLink, DocumentListItem, LibCatalog } from './types';

/** Lookups for filters and labels (types, categories, departments, frameworks, owners) in one cached call. */
export function useCatalog() {
  return useApiQuery<LibCatalog>(['lib', 'catalog'], '/lib/catalog', { staleTime: 300_000 });
}

/** Label helpers backed by the catalog: type, department and framework names in the UI language. */
export function useLabels() {
  const L = useBilingual();
  const cat = useCatalog().data;
  return {
    L,
    type: (code: string) => { const x = cat?.types.find((t) => t.code === code); return x ? L(x.nameEn, x.nameAr) : code; },
    dept: (code: string) => { const x = cat?.departments.find((d) => d.code === code); return x ? L(x.nameEn, x.nameAr) : code; },
    framework: (id: string) => cat?.frameworks.find((f) => f.id === id)?.code ?? id,
    title: (d: { titleEn: string | null; titleAr: string | null }) => L(d.titleEn, d.titleAr),
  };
}

/** Query string from a filter object, skipping empty values. */
/** The lifecycle statuses the Documents workspace filters by. */
export const DOC_STATUSES = ['draft', 'in_review', 'approved', 'published', 'under_revision', 'retired', 'archived'] as const;

/** `?status=` on the Documents workspace (dashboard drill-throughs, FS-M17-3): a known lifecycle status, otherwise no filter. */
/** RFC 4180 CSV with a UTF-8 BOM (Excel opens Arabic correctly); cells starting with = + - @ are prefixed with ' (formula injection). */
export function toCsv(header: readonly string[], rows: readonly (readonly (string | number | null | undefined)[])[]): string {
  const cell = (v: string | number | null | undefined) => {
    let s = v === null || v === undefined ? '' : String(v);
    if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`;
    return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };
  return '\uFEFF' + [header, ...rows].map((r) => r.map(cell).join(',')).join('\r\n') + '\r\n';
}

/** Every page of a document list (G-M12-7 export), up to `max` rows. */
export async function fetchAllDocuments(path: string, max = 5000): Promise<DocumentListItem[]> {
  const out: DocumentListItem[] = [];
  let cursor: string | null = null;
  const sep = path.includes('?') ? '&' : '?';
  do {
    const page: { items: DocumentListItem[]; nextCursor: string | null } = await api.get(`${path}${sep}limit=200${cursor ? `&cursor=${encodeURIComponent(cursor)}` : ''}`);
    out.push(...page.items);
    cursor = page.nextCursor;
  } while (cursor && out.length < max);
  return out.slice(0, max);
}

/** G-M13-5: a next review within 30 days (not yet overdue) gets the amber marker in the Documents list. */
export function reviewDueSoon(day: string, today: Date = new Date(), withinDays = 30): boolean {
  const due = new Date(`${day}T23:59:59`);
  const ms = due.getTime() - today.getTime();
  return ms >= 0 && ms <= withinDays * 86_400_000;
}

/** Attestation completion colour (M17 thresholds): below 60 red, below 75 amber, else green. */
export const attestTone = (pct: number) => (pct < 60 ? 'c-danger' : pct < 75 ? 'c-warning' : 'c-success');

export function statusFromSearch(search: { status?: unknown }): string {
  return typeof search.status === 'string' && (DOC_STATUSES as readonly string[]).includes(search.status) ? search.status : '';
}

export function qs(params: Record<string, string | number | boolean | null | undefined | string[]>) {
  const u = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v === null || v === undefined || v === '' || v === false) continue;
    if (Array.isArray(v)) v.forEach((x) => u.append(k, x)); else u.set(k, String(v));
  }
  const s = u.toString();
  return s ? `?${s}` : '';
}

export const CLS_TONE: Record<Classification, ChipTone> = { public: 'teal', internal: 'navy', confidential: 'amber', restricted: 'red' };

export function ClassificationChip({ value }: { value: Classification }) {
  const { t } = useTranslation();
  const Icon = value === 'restricted' ? Lock : value === 'confidential' ? EyeOff : value === 'public' ? Globe : null;
  return <Chip tone={CLS_TONE[value]} dot={false} icon={Icon ? <Icon /> : undefined} data-cls={value}>{t(`lib.cls.${value}`)}</Chip>;
}

export function CategoryTile({ category, size }: { category: CategoryRef | null; size?: 'sm' }) {
  return <span className={cn('tile', size, category?.tone ?? 't-slate')} aria-hidden><DynIcon name={category?.icon ?? 'file-text'} /></span>;
}

/** The reader's link to a document page. */
export function DocLink({ doc, className, title, hash, children }: { doc: Pick<DocumentLink, 'code'>; className?: string; title?: string; hash?: string; children: React.ReactNode }) {
  return <Link to="/documents/$code" params={{ code: doc.code }} hash={hash} className={className} title={title} onClick={(e) => e.stopPropagation()}>{children}</Link>;
}

/** ☆ toggle (aria-pressed); refreshes every library list. */
export function FavouriteButton({ id, title, on }: { id: string; title: string; on: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const toggle = useCallback(async () => {
    try {
      if (on) await api.delete(`/lib/me/favourites/${id}`); else await api.post(`/lib/me/favourites/${id}`);
      toast.success(t(on ? 'lib.fav.removed' : 'lib.fav.added'));
      await qc.invalidateQueries({ queryKey: ['lib'] });
    } catch (e) { onError(e); }
  }, [on, id, qc, t, onError]);
  return (
    <IconButton label={t(on ? 'lib.fav.remove' : 'lib.fav.add', { title })} aria-pressed={on} onClick={(e) => { e.stopPropagation(); void toggle(); }} data-testid={`fav-${id}`}>
      <Star className={cn(on && 'c-gold')} style={on ? { fill: 'currentColor' } : undefined} aria-hidden />
    </IconButton>
  );
}
