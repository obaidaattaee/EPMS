import { useCallback } from 'react';
import { useTranslation } from '@epms/i18n';
import { ApiError } from '@epms/api-client';
import { toast, type ChipTone } from '@epms/ui';
import type { UserStatus } from './types';

/** Picks the Arabic or English variant for the UI language. */
export function useBilingual() {
  const { i18n } = useTranslation();
  const ar = i18n.language === 'ar';
  return useCallback((en: string | null | undefined, arText: string | null | undefined) => (ar && arText ? arText : en ?? arText ?? ''), [ar]);
}

export const STATUS_TONE: Record<UserStatus, ChipTone> = { active: 'green', invited: 'sky', suspended: 'amber', deactivated: 'slate' };

/** "Today" / "n days ago" / "Never". */
export function useLastActive() {
  const { t } = useTranslation();
  return useCallback((iso: string | null) => {
    if (!iso) return t('iam.never');
    const days = Math.floor((Date.now() - new Date(iso).getTime()) / 86_400_000);
    return days <= 0 ? t('iam.today') : days === 1 ? t('iam.yesterday') : t('iam.daysAgo', { n: days });
  }, [t]);
}

/** "now" / "n min ago" / "n h ago" / "n d ago". */
export function useAgo() {
  const { t } = useTranslation();
  return useCallback((iso: string) => {
    const min = Math.floor((Date.now() - new Date(iso).getTime()) / 60_000);
    if (min < 1) return t('prof.now');
    if (min < 60) return t('prof.agoMin', { n: min });
    if (min < 1440) return t('prof.agoH', { n: Math.floor(min / 60) });
    return t('prof.agoD', { n: Math.floor(min / 1440) });
  }, [t]);
}

/** Shows an API failure as a toast: the server's problem title in the UI language, or a generic message. */
export function useApiErrorToast() {
  const { t } = useTranslation();
  return useCallback((err: unknown) => {
    const msg = err instanceof ApiError && err.message && !err.message.startsWith('HTTP ') ? err.message : t('dk.toastErr');
    toast.error(msg);
  }, [t]);
}

/** Broadest first. */
export const SCOPE_ORDER = ['all', 'team', 'cases', 'config_events', 'view', 'asg', 'aud', 'own_docs', 'own'] as const;

/** Numeric security-policy fields and their allowed values (same rules as the API, FS-M01-3). */
const POLICY_RULES = {
  pwMinLength: 'range:8:64',
  lockoutAttempts: 'range:3:20',
  sessionTimeoutMin: 'choice:15,30,60,120',
  maxConcurrentSessions: 'range:1:10',
} as const;
export type PolicyNumericField = keyof typeof POLICY_RULES;

/** Spec ("range:min:max" / "choice:a,b") → true when the value is allowed. */
function allowed(spec: string, v: number): boolean {
  const [kind, a, b] = spec.split(':');
  if (kind === 'choice') return (a ?? '').split(',').map(Number).includes(v);
  return Number.isInteger(v) && v >= Number(a) && v <= Number(b);
}

/** Client check before saving: field → rule spec for every out-of-range value. */
export function policyFieldErrors(form: Record<PolicyNumericField, number>): Partial<Record<PolicyNumericField, string>> {
  const out: Partial<Record<PolicyNumericField, string>> = {};
  for (const [f, spec] of Object.entries(POLICY_RULES) as [PolicyNumericField, string][]) if (!allowed(spec, form[f])) out[f] = spec;
  return out;
}

/** The API's field errors (validation_failed) → field → rule spec, for the numeric policy fields. */
export function policyServerErrors(fieldErrors: Record<string, string[]>): Partial<Record<PolicyNumericField, string>> {
  const out: Partial<Record<PolicyNumericField, string>> = {};
  for (const f of Object.keys(POLICY_RULES) as PolicyNumericField[]) {
    const first = fieldErrors[f]?.[0];
    if (first) out[f] = /^(range|choice):/.test(first) ? first : POLICY_RULES[f];
  }
  return out;
}

/** Rule spec → the sentence shown under the field. */
export function policyErrorText(t: (k: string, o?: Record<string, unknown>) => string, spec: string): string {
  const [kind, a, b] = spec.split(':');
  return kind === 'choice' ? t('sec.err.choice', { list: (a ?? '').split(',').join(', ') }) : t('sec.err.range', { min: a, max: b });
}
