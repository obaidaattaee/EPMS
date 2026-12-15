import type { ChipTone } from '@epms/ui';

export const AUD_KEY = ['aud'] as const;

/** Short hash for tables (mockup `hashKey()`): first 6 … last 4. */
export const hashKey = (s: string) => (s.length > 12 ? `${s.slice(0, 6)}…${s.slice(-4)}` : s);

/** Action chip tones (M18 §7.1): read_restricted red, document green-dark, attestation green, workflow amber, config/role violet, export teal, else grey. */
export function actionTone(action: string, family: string): ChipTone {
  if (action.includes('read_restricted')) return 'red';
  switch (family) {
    case 'document': return 'dark';
    case 'attestation': return 'green';
    case 'workflow': return 'amber';
    case 'config': case 'role': case 'user': case 'sso': case 'security': return 'violet';
    case 'export': return 'teal';
    case 'operator': return 'navy';
    default: return 'grey';
  }
}

/** The before → after diff as two aligned columns of lines: changed keys of flat objects, or the whole JSON. */
export function diffLines(before: unknown, after: unknown): { key: string; from: string | null; to: string | null; changed: boolean }[] {
  const isObj = (v: unknown): v is Record<string, unknown> => !!v && typeof v === 'object' && !Array.isArray(v);
  const show = (v: unknown) => (v === undefined ? null : JSON.stringify(v));
  if (!isObj(before) && !isObj(after)) return before === null && after === null ? [] : [{ key: '', from: show(before), to: show(after), changed: show(before) !== show(after) }];
  const b = isObj(before) ? before : {}, a = isObj(after) ? after : {};
  const keys = [...new Set([...Object.keys(b), ...Object.keys(a)])].sort();
  return keys.map((k) => ({ key: k, from: k in b ? show(b[k]) : null, to: k in a ? show(a[k]) : null, changed: show(b[k]) !== show(a[k]) }));
}

export const SCOPES = ['documents', 'framework', 'campaign', 'org_unit', 'user'] as const;
export const CONTENTS = ['versions', 'approvals', 'attestations', 'exceptions', 'mappings', 'audit_extract'] as const;

export const fmtBytes = (n: number, loc: string) => {
  const f = new Intl.NumberFormat(loc, { maximumFractionDigits: 1 });
  return n >= 1_048_576 ? `${f.format(n / 1_048_576)} MB` : n >= 1024 ? `${f.format(n / 1024)} KB` : `${f.format(n)} B`;
};

/** "~2.3k" style approximate totals. */
export const approx = (n: number, loc: string) => (n >= 1000 ? `~${new Intl.NumberFormat(loc, { maximumFractionDigits: 1 }).format(n / 1000)}k` : String(n));
