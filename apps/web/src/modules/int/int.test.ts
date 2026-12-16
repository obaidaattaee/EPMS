import { describe, expect, it } from 'vitest';
import en from '../../../../../packages/i18n/src/locales/en.json';
import ar from '../../../../../packages/i18n/src/locales/ar.json';
import {
  BI_DATASETS, CONNECTOR_FIELDS, CONNECTOR_ORDER, DIRECTORY_FIELDS, DIRECTORY_KINDS, HR_MAPPING_FIELDS, HR_SOURCE_FIELDS, MAPPING_FIELDS, OVERRIDE_FIELDS,
  cronToSchedule, effectText, launchHref, eventSelected, eventTree, filledSecrets, formatRate, groupScopes, groupState, queryString, scheduleLabel, scheduleToCron, successTone,
  toggleEvent, toggleGroup,
} from './lib';

const has = (k: string) => k in en || `${k}_other` in en;

describe('integration helpers', () => {
  it('colours the webhook success chip: green above 98 %, amber otherwise, grey with no deliveries', () => {
    expect(successTone(99.8)).toBe('green');
    expect(successTone(98)).toBe('amber');
    expect(successTone(97.1)).toBe('amber');
    expect(successTone(null)).toBe('grey');
    expect(successTone(undefined)).toBe('grey');
    expect(formatRate(99.84, 'en')).toBe('99.8%');
    expect(formatRate(null, 'en')).toBeNull();
  });

  it('maps a sync-log effect to its text, falling back to the error code and then a generic line', () => {
    expect(effectText('onboarding_assigned', { count: 14, days: 14 }, null, has)).toEqual({ key: 'int.hr.effect.onboarding_assigned', params: { count: 14, days: 14 } });
    expect(effectText('manager_not_found', {}, 'manager_not_found', has)).toEqual({ key: 'int.hr.effect.manager_not_found', params: { count: 0 } });
    expect(effectText(null, {}, 'org_unit_not_found', has).key).toBe('int.hr.effect.org_unit_not_found');
    expect(effectText('access_removed', {}, null, (k) => k === 'int.hr.effect.access_removed' || k === 'int.hr.effect.access_removed_plain').key).toBe('int.hr.effect.access_removed_plain');
    expect(effectText('access_removed', { count: 2 }, null, (k) => k.startsWith('int.hr.effect.access_removed')).key).toBe('int.hr.effect.access_removed');
    expect(effectText('something_new', {}, null, has)).toEqual({ key: 'int.hr.effect.other', params: { code: 'something_new' } });
    expect(effectText(null, {}, null, has)).toEqual({ key: 'int.hr.effect.other', params: { code: '—' } });
  });

  it('groups webhook events by prefix and handles wildcards', () => {
    const tree = eventTree(['exception.approved', 'document.published', 'exception.created', 'exception.*', '*', 'document.retired']);
    expect(tree).toEqual([{ prefix: 'document', events: ['document.published', 'document.retired'] }, { prefix: 'exception', events: ['exception.approved', 'exception.created'] }]);
    const exc = tree[1]!;
    expect(eventSelected(['exception.*'], 'exception.created')).toBe(true);
    expect(eventSelected(['*'], 'document.published')).toBe(true);
    expect(eventSelected(['exception.approved'], 'exception.created')).toBe(false);
    expect(groupState(['exception.approved'], exc)).toBe('some');
    expect(groupState(['exception.*'], exc)).toBe('all');
    expect(groupState(['document.published'], exc)).toBe('none');
    // Checking a group replaces its single events with the wildcard; unchecking clears it.
    expect(toggleGroup(['exception.approved', 'document.published'], 'exception')).toEqual(['document.published', 'exception.*']);
    expect(toggleGroup(['exception.*', 'document.published'], 'exception')).toEqual(['document.published']);
    // Unticking one event of a wildcard group keeps the others.
    expect(toggleEvent(['exception.*'], 'exception.created', exc)).toEqual(['exception.approved']);
    expect(toggleEvent([], 'exception.created', exc)).toEqual(['exception.created']);
    expect(toggleEvent(['exception.created'], 'exception.created', exc)).toEqual([]);
  });

  it('groups API scopes by resource, read before write', () => {
    expect(groupScopes([
      { key: 'documents.write', resource: 'documents', access: 'write' }, { key: 'cases.write', resource: 'cases', access: 'write' },
      { key: 'documents.read', resource: 'documents', access: 'read' },
    ])).toEqual([
      { resource: 'cases', scopes: [{ key: 'cases.write', resource: 'cases', access: 'write' }] },
      { resource: 'documents', scopes: [{ key: 'documents.read', resource: 'documents', access: 'read' }, { key: 'documents.write', resource: 'documents', access: 'write' }] },
    ]);
  });

  it('labels schedules and round-trips the HR cron', () => {
    expect(scheduleLabel(null)).toEqual({ key: 'int.sched.manual' });
    expect(scheduleLabel({ mode: 'hourly', at: null })).toEqual({ key: 'int.sched.hourly' });
    expect(scheduleLabel({ mode: 'daily', at: '06:00' })).toEqual({ key: 'int.sched.daily', params: { time: '06:00' } });
    expect(cronToSchedule('0 6 * * *')).toEqual({ mode: 'daily', at: '06:00' });
    expect(cronToSchedule('30 2 * * *')).toEqual({ mode: 'daily', at: '02:30' });
    expect(cronToSchedule('0 0 6 * * *')).toEqual({ mode: 'daily', at: '06:00' });
    expect(cronToSchedule('15 * * * *')).toEqual({ mode: 'hourly', at: null });
    expect(cronToSchedule(null)).toEqual({ mode: 'manual', at: null });
    expect(cronToSchedule('0 6 * * 1-5')).toEqual({ mode: 'custom', at: '0 6 * * 1-5' });
    expect(scheduleToCron({ mode: 'daily', at: '06:00' })).toBe('0 6 * * *');
    expect(scheduleToCron({ mode: 'hourly', at: null })).toBe('0 * * * *');
    expect(scheduleToCron({ mode: 'manual', at: null })).toBeNull();
  });

  it('sends only typed secrets and skips blank filters', () => {
    expect(filledSecrets({ botToken: 'x', signingSecret: '  ' })).toEqual({ botToken: 'x' });
    expect(queryString({ runId: '', event: 'join', status: undefined })).toBe('?event=join');
    expect(queryString({})).toBe('');
  });

  it('opens LMS launch paths on the API', () => {
    expect(launchHref('/int/lms/launch/abc')).toBe('/api/v1/int/lms/launch/abc');
    expect(launchHref('int/lms/launch/abc')).toBe('/api/v1/int/lms/launch/abc');
    expect(launchHref('/api/v1/int/lms/launch/abc')).toBe('/api/v1/int/lms/launch/abc');
    expect(launchHref('https://lms.example.com/x')).toBe('https://lms.example.com/x');
  });

  it('has EN and AR text for every connector, field, option, directory, mapping field and state', () => {
    const keys = [
      ...CONNECTOR_ORDER.flatMap((k) => [`int.app.${k}`, `int.app.${k}D`]),
      ...Object.values(CONNECTOR_FIELDS).flat().map((f) => `int.f.${f.key}`),
      ...Object.values(DIRECTORY_FIELDS).flat().map((f) => `int.f.${f.key}`),
      ...Object.values(HR_SOURCE_FIELDS).flat().map((f) => `int.f.${f.key}`),
      ...BI_DATASETS.map((d) => `int.opt.datasets.${d}`), 'int.opt.target.sftp', 'int.opt.target.s3',
      ...DIRECTORY_KINDS.flatMap((k) => [`int.dir.k.${k}`, `int.dir.k.${k}D`]),
      ...[...MAPPING_FIELDS, ...HR_MAPPING_FIELDS, ...OVERRIDE_FIELDS].map((f) => `int.map.${f}`),
      ...['connected', 'not_connected', 'error', 'disabled'].map((s) => `int.status.${s}`),
      ...['pending', 'delivered', 'failed', 'dead'].map((s) => `int.dl.${s}`),
      ...['running', 'success', 'partial', 'failed', 'awaiting_confirmation'].flatMap((s) => [`int.run.${s}`, `int.hr.last.${s}`]),
      ...['join', 'move', 'leave', 'update', 'noop'].map((e) => `int.hr.e.${e}`),
      ...['success', 'failed', 'overridden', 'skipped'].map((s) => `int.hr.st.${s}`),
      ...['sftp_csv', 'api', 'scim'].flatMap((k) => [`int.hr.kind.${k}`, `int.hr.kind.${k}D`]),
      ...['apps', 'api', 'hooks', 'directories', 'email'].flatMap((s) => [`int.s.${s}`, `int.s.${s}D`]),
      ...['onboarding_assigned', 'audience_updated', 'access_removed', 'ownership_moved', 'manager_not_found', 'org_unit_not_found', 'invalid_row', 'profile_updated', 'noop'].map((k) => `int.hr.effect.${k}`),
    ];
    for (const k of keys) {
      expect(en, k).toHaveProperty([k]);
      expect(ar, k).toHaveProperty([k]);
    }
  });
});
