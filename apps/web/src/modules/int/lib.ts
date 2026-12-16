import { allOf, anyOf, perm } from '@epms/permissions';
import type { ChipTone } from '@epms/ui';
import type { ApiScopeDto, ConnectorKind, ConnectorStatus, DeliveryStatus, DirectoryKind, DirectorySchedule, HrEvent, HrItemStatus, HrRunStatus, HrSourceKind, RunStatus } from './types';

export const INT_KEY = ['int'] as const;

/** Managing integrations: the coarse organization key or the M20 key (SDC-23: permissions, never role names). */
export const manageRule = anyOf(perm('config.org'), perm('integrations.manage'));
/** Directory connectors also provision people. */
export const directoryRule = allOf(manageRule, perm('users.import'));

export type FieldType = 'text' | 'url' | 'email' | 'number' | 'bool' | 'textarea' | 'secret' | 'select' | 'multi';
export interface FieldSpec { key: string; type: FieldType; options?: readonly string[]; required?: boolean; full?: boolean }

const s = (key: string): FieldSpec => ({ key, type: 'secret' });
const tx = (key: string, required = true): FieldSpec => ({ key, type: 'text', required });
const url = (key: string, required = true): FieldSpec => ({ key, type: 'url', required, full: true });

/** Grid order of the ready-made connectors (M20 §7.1), with Jira as the second ITSM card. */
export const CONNECTOR_ORDER: readonly ConnectorKind[] = ['teams', 'slack', 'sharepoint', 'gdrive', 'servicenow', 'jira', 'lms_lti', 'docusign', 'siem_syslog', 'siem_webhook', 'bi_feed', 'grc'];

export const BI_DATASETS = ['documents', 'attestations', 'exceptions', 'coverage'] as const;

/** Connection form per connector; `secret` fields are write-only. */
export const CONNECTOR_FIELDS: Record<ConnectorKind, readonly FieldSpec[]> = {
  teams: [tx('appId'), tx('azureTenantId'), s('appPassword')],
  slack: [tx('teamId'), tx('appId'), s('botToken'), s('signingSecret')],
  sharepoint: [tx('azureTenantId'), tx('clientId'), url('siteUrl'), s('clientSecret')],
  gdrive: [{ key: 'serviceAccountEmail', type: 'email', required: true }, { key: 'delegatedUser', type: 'email', required: true }, tx('folderId', false), { key: 'serviceAccountKey', type: 'secret', full: true }],
  servicenow: [url('instanceUrl'), tx('username'), tx('table'), s('password'), s('callbackSecret')],
  jira: [url('baseUrl'), { key: 'email', type: 'email', required: true }, tx('projectKey'), tx('issueType'), s('apiToken'), s('callbackSecret')],
  lms_lti: [url('issuer'), tx('clientId'), tx('deploymentId'), url('loginUrl'), url('launchUrl'), url('jwksUrl')],
  docusign: [tx('accountId'), url('baseUrl'), tx('integrationKey'), tx('userId'), { key: 'privateKey', type: 'secret', full: true }],
  siem_syslog: [tx('host'), { key: 'port', type: 'number', required: true }, { key: 'tls', type: 'bool' }, tx('appName', false), { key: 'caPem', type: 'textarea', full: true }],
  siem_webhook: [url('url'), s('hmacSecret')],
  bi_feed: [
    { key: 'target', type: 'select', options: ['sftp', 's3'], required: true }, tx('host', false), { key: 'port', type: 'number' }, tx('path', false), tx('username', false),
    tx('bucket', false), { key: 'hour', type: 'number', required: true }, s('password'), { key: 'datasets', type: 'multi', options: BI_DATASETS, full: true },
  ],
  grc: [url('baseUrl'), s('apiKey')],
};

export const DIRECTORY_KINDS: readonly DirectoryKind[] = ['ldap', 'entra', 'okta', 'google'];
export const DIRECTORY_FIELDS: Record<DirectoryKind, readonly FieldSpec[]> = {
  ldap: [tx('host'), { key: 'port', type: 'number', required: true }, { key: 'ldaps', type: 'bool' }, tx('bindDn'), s('bindPassword'), tx('baseDn'), tx('userFilter', false), tx('groupFilter', false)],
  entra: [tx('azureTenantId'), tx('clientId'), s('clientSecret'), tx('groupId', false)],
  okta: [url('orgUrl'), s('apiToken'), tx('groupId', false)],
  google: [{ key: 'adminEmail', type: 'email', required: true }, tx('domain'), tx('groupKey', false), { key: 'serviceAccountKey', type: 'secret', full: true }],
};
/** Sensible source attributes per directory (the admin can change them). */
export const MAPPING_FIELDS = ['email', 'nameEn', 'nameAr', 'employeeNo', 'orgUnitCode', 'jobTitleEn', 'managerEmail', 'employmentType'] as const;
export const DEFAULT_MAPPING: Record<DirectoryKind, Record<string, string>> = {
  ldap: { email: 'mail', nameEn: 'displayName', nameAr: '', employeeNo: 'employeeID', orgUnitCode: 'department', jobTitleEn: 'title', managerEmail: 'manager.mail', employmentType: 'employeeType' },
  entra: { email: 'mail', nameEn: 'displayName', nameAr: '', employeeNo: 'employeeId', orgUnitCode: 'department', jobTitleEn: 'jobTitle', managerEmail: 'manager.mail', employmentType: 'employeeType' },
  okta: { email: 'email', nameEn: 'displayName', nameAr: '', employeeNo: 'employeeNumber', orgUnitCode: 'department', jobTitleEn: 'title', managerEmail: 'managerId', employmentType: 'userType' },
  google: { email: 'primaryEmail', nameEn: 'name.fullName', nameAr: '', employeeNo: 'externalIds.organization', orgUnitCode: 'orgUnitPath', jobTitleEn: 'organizations.title', managerEmail: 'relations.manager', employmentType: 'organizations.type' },
};
export const DEFAULT_PORT: Partial<Record<string, number>> = { ldap: 636, siem_syslog: 6514 };

/** HR source: the connection fields per kind and the EPMS fields of the CSV / API mapping. */
export const HR_SOURCE_FIELDS: Record<HrSourceKind, readonly FieldSpec[]> = {
  sftp_csv: [tx('host'), { key: 'port', type: 'number' }, tx('path'), tx('username'), s('password')],
  api: [url('baseUrl'), s('apiKey')],
  scim: [],
};
export const HR_MAPPING_FIELDS = ['employeeNo', 'email', 'nameEn', 'nameAr', 'orgUnitCode', 'jobTitleEn', 'managerEmail', 'location', 'employmentType', 'status'] as const;
export const OVERRIDE_FIELDS = ['managerEmail', 'orgUnitCode', 'jobTitleEn', 'location'] as const;

export const CONNECTOR_TONE: Record<ConnectorStatus, ChipTone> = { connected: 'green', not_connected: 'grey', error: 'red', disabled: 'slate' };
export const DELIVERY_TONE: Record<DeliveryStatus, ChipTone> = { delivered: 'green', pending: 'sky', failed: 'amber', dead: 'red' };
export const RUN_TONE: Record<RunStatus | HrRunStatus, ChipTone> = { running: 'sky', success: 'green', partial: 'amber', failed: 'red', awaiting_confirmation: 'amber' };
export const HR_EVENT_TONE: Record<HrEvent, ChipTone> = { join: 'green', move: 'sky', leave: 'red', update: 'grey', noop: 'slate' };
export const HR_ITEM_TONE: Record<HrItemStatus, ChipTone> = { success: 'green', failed: 'red', overridden: 'violet', skipped: 'slate' };

/** Webhook success chip (M20 §7.1c): green above 98 %, amber otherwise, grey with no deliveries yet. */
export function successTone(rate: number | null | undefined): ChipTone {
  if (rate == null || Number.isNaN(rate)) return 'grey';
  return rate > 98 ? 'green' : 'amber';
}
/** "99.8 %" with at most one decimal; null when there were no deliveries. */
export const formatRate = (rate: number | null, loc: string) => (rate == null ? null : `${new Intl.NumberFormat(loc, { maximumFractionDigits: 1 }).format(rate)}%`);

/** The sync log's "Effect in EPMS" as an i18n key and its values; unknown effects fall back to the error code, then to a generic text. */
export function effectText(effectKey: string | null, params: Record<string, string | number>, errorCode: string | null, has: (key: string) => boolean): { key: string; params: Record<string, string | number> } {
  for (const k of [effectKey, errorCode]) {
    if (!k) continue;
    // Effects reported at run time carry no count (M10/M13 act on the M01 events afterwards): use the count-free wording when there is one.
    if (!('count' in params) && has(`int.hr.effect.${k}_plain`)) return { key: `int.hr.effect.${k}_plain`, params };
    if (has(`int.hr.effect.${k}`)) return { key: `int.hr.effect.${k}`, params: 'count' in params ? params : { ...params, count: 0 } };
  }
  return { key: 'int.hr.effect.other', params: { code: effectKey ?? errorCode ?? '—' } };
}

/** Webhook events grouped by prefix (`exception.approved` → `exception`), wildcards excluded, both sorted. */
export function eventTree(catalogue: readonly string[]): { prefix: string; events: string[] }[] {
  const groups = new Map<string, Set<string>>();
  for (const e of catalogue) {
    if (e === '*' || e.endsWith('.*')) continue;
    const i = e.indexOf('.');
    const prefix = i > 0 ? e.slice(0, i) : e;
    if (!groups.has(prefix)) groups.set(prefix, new Set());
    groups.get(prefix)!.add(e);
  }
  return [...groups.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([prefix, ev]) => ({ prefix, events: [...ev].sort() }));
}
const prefixOf = (e: string) => (e.includes('.') ? e.slice(0, e.indexOf('.')) : e);
/** An event is selected on its own or through its group's wildcard (`exception.*`) or `*`. */
export const eventSelected = (selected: readonly string[], event: string) => selected.includes(event) || selected.includes(`${prefixOf(event)}.*`) || selected.includes('*');
export function groupState(selected: readonly string[], group: { prefix: string; events: readonly string[] }): 'all' | 'some' | 'none' {
  if (selected.includes(`${group.prefix}.*`) || selected.includes('*')) return 'all';
  const n = group.events.filter((e) => selected.includes(e)).length;
  return n === 0 ? 'none' : 'some';
}
/** Checking a group subscribes to its wildcard (future events included); unchecking clears the group. */
export function toggleGroup(selected: readonly string[], prefix: string): string[] {
  const rest = selected.filter((e) => prefixOf(e) !== prefix && e !== '*');
  return selected.includes(`${prefix}.*`) || selected.includes('*') ? rest : [...rest, `${prefix}.*`];
}
/** Toggling one event inside a wildcard group expands the wildcard into the other events. */
export function toggleEvent(selected: readonly string[], event: string, group: { prefix: string; events: readonly string[] }): string[] {
  if (selected.includes(`${group.prefix}.*`)) return [...selected.filter((e) => e !== `${group.prefix}.*`), ...group.events.filter((e) => e !== event)];
  return selected.includes(event) ? selected.filter((e) => e !== event) : [...selected, event];
}

/** API scopes grouped by resource, read before write. */
export function groupScopes(scopes: readonly ApiScopeDto[]): { resource: string; scopes: ApiScopeDto[] }[] {
  const m = new Map<string, ApiScopeDto[]>();
  for (const sc of scopes) m.set(sc.resource, [...(m.get(sc.resource) ?? []), sc]);
  return [...m.entries()].sort(([a], [b]) => a.localeCompare(b))
    .map(([resource, list]) => ({ resource, scopes: [...list].sort((a, b) => (a.access === b.access ? a.key.localeCompare(b.key) : a.access === 'read' ? -1 : 1)) }));
}

/** Directory schedule as an i18n key + values. */
export function scheduleLabel(s: DirectorySchedule | null | undefined): { key: string; params?: Record<string, string> } {
  if (!s || s.mode === 'manual') return { key: 'int.sched.manual' };
  if (s.mode === 'hourly') return { key: 'int.sched.hourly' };
  return { key: 'int.sched.daily', params: { time: s.at ?? '00:00' } };
}
/** HR source cron (`M H * * *`, `0 * * * *`) read back as a schedule; anything else is shown as the raw expression. */
export function cronToSchedule(cron: string | null | undefined): DirectorySchedule | { mode: 'custom'; at: string } {
  if (!cron?.trim()) return { mode: 'manual', at: null };
  const p = cron.trim().split(/\s+/);
  const f = p.length === 6 ? p.slice(1) : p; // optional seconds field
  if (f.length !== 5 || f[2] !== '*' || f[3] !== '*' || f[4] !== '*') return { mode: 'custom', at: cron.trim() };
  if (/^\d{1,2}$/.test(f[0]!) && f[1] === '*') return { mode: 'hourly', at: null };
  if (/^\d{1,2}$/.test(f[0]!) && /^\d{1,2}$/.test(f[1]!)) return { mode: 'daily', at: `${f[1]!.padStart(2, '0')}:${f[0]!.padStart(2, '0')}` };
  return { mode: 'custom', at: cron.trim() };
}
export function scheduleToCron(s: DirectorySchedule): string | null {
  if (s.mode === 'manual') return null;
  if (s.mode === 'hourly') return '0 * * * *';
  const [h, m] = (s.at ?? '06:00').split(':').map((x) => Number(x) || 0);
  return `${m} ${h} * * *`;
}

/** Secrets the admin typed this time (blank = keep the stored one). */
export const filledSecrets = (values: Record<string, string>) => Object.fromEntries(Object.entries(values).filter(([, v]) => v.trim() !== ''));

/** Builds the query string of the sync-log filters, skipping blanks. */
export const queryString = (params: Record<string, string | undefined>) => {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v) q.set(k, v);
  const str = q.toString();
  return str ? `?${str}` : '';
};

/** LMS launch: an API path (`/int/lms/...` or `/api/v1/...`) opened on the app's origin; absolute URLs are used as given. */
export const launchHref = (launchUrl: string) => (launchUrl.startsWith('/api/') || /^https?:\/\//.test(launchUrl) ? launchUrl : `/api/v1${launchUrl.startsWith('/') ? '' : '/'}${launchUrl}`);
