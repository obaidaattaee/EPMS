import { useTranslation } from '@epms/i18n';
import type { AudienceLine, AudienceOptions } from './types';

export const PUB_KEY = ['pub'] as const;
/** Above this audience size publishing and retiring need an explicit confirmation (BR-24, SDC-20). */
export const MASS_THRESHOLD = 500;
export const ATTRS = ['all', 'org_unit', 'role', 'job_title', 'location', 'group', 'employment_type', 'user'] as const;
/** Restricted documents may only target named people and groups (BR-11). */
export const RESTRICTED_ATTRS = ['group', 'user'] as const;
export const FREQUENCIES = ['each_major', 'once', 'every_n_months'] as const;

/** Whole numbers in the UI language, Latin digits (the app's number style). */
export function useNum() {
  const { i18n } = useTranslation();
  const nf = new Intl.NumberFormat(i18n.language === 'ar' ? 'ar-u-nu-latn' : 'en');
  return (n: number) => nf.format(n);
}

/** Signed delta for a rule row: "+2,480" / "−46" (true minus sign). */
export function signed(n: number, fmt: (n: number) => string) {
  return n < 0 ? `−${fmt(-n)}` : `+${fmt(n)}`;
}

/** A line is complete when it names at least one value (Everyone needs none). */
export const lineComplete = (l: AudienceLine) => l.attr === 'all' || l.values.length > 0;

export const emptyLine = (mode: AudienceLine['mode'] = 'include', attr: AudienceLine['attr'] = 'org_unit'): AudienceLine =>
  ({ mode, attr, values: [], includeDescendants: true });

/** The pickable values of an attribute: value and bilingual label. People are picked separately (search). */
export function attrOptions(attr: AudienceLine['attr'], o: AudienceOptions, L: (en: string, ar: string | null) => string, t: (k: string) => string) {
  switch (attr) {
    case 'org_unit': return o.orgUnits.map((u) => ({ value: u.code!, label: L(u.nameEn, u.nameAr), parent: u.parentCode ?? null }));
    case 'role': return o.roles.map((r) => ({ value: r.id!, label: L(r.nameEn, r.nameAr), parent: null }));
    case 'job_title': return o.jobTitles.map((j) => ({ value: j.nameEn, label: L(j.nameEn, j.nameAr), parent: null }));
    case 'location': return o.locations.map((l) => ({ value: l.id!, label: L(l.nameEn, l.nameAr), parent: null }));
    case 'group': return o.groups.map((g) => ({ value: g.id!, label: L(g.nameEn, g.nameAr), parent: null }));
    case 'employment_type': return o.employmentTypes.map((e) => ({ value: e, label: t(`uimp.rules.et.${e}`), parent: null }));
    default: return [];
  }
}

/** The ISO day after an ISO day (calendar arithmetic in UTC, so no time zone can shift it). */
export function nextDay(day: string): string {
  const x = new Date(`${day}T00:00:00Z`);
  x.setUTCDate(x.getUTCDate() + 1);
  return x.toISOString().slice(0, 10);
}

/** "PRC-IT-0014" stays left-to-right inside Arabic text. */
export const ltr = (s: string) => `⁦${s}⁩`;

/** "v1.4" → "1.4": the label strings add their own prefix ("v1.4" in English, "الإصدار 1.4" in Arabic), as in the document header (G-M09-3). */
export const bareVersion = (label: string) => label.replace(/^v(?=\d)/i, '');

/** People who re-attest after approval (G-M08-7): the audience in force, only for a major change; null when nothing to show. */
export const reattestCount = (changeClass: string | null | undefined, audience: number | undefined): number | null =>
  changeClass === 'major' && audience && audience > 0 ? audience : null;
