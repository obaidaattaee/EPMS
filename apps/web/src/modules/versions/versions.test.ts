import { describe, expect, it } from 'vitest';
import { nextNumber } from './panels';
import { defaultPair, isFrozen, shortLabel, versionDate } from './lib';
import type { VersionInfo } from './types';

const v = (id: string, status: VersionInfo['status'], extra: Partial<VersionInfo> = {}) =>
  ({ id, status, displayLabel: `v${id}`, createdAt: '2026-01-01T00:00:00Z', publishedAt: null, approvedAt: null, submittedAt: null, ...extra }) as VersionInfo;

describe('version numbering preview', () => {
  it('counts from the base published version like the server', () => {
    expect(nextNumber('major', '3.1')).toBe('4.0');
    expect(nextNumber('minor', '3.1')).toBe('3.2');
    expect(nextNumber('minor', 'v2.9')).toBe('2.10');
  });
  it('starts a never-published document at 1.0 and has no minor first version', () => {
    expect(nextNumber('major', null)).toBe('1.0');
    expect(nextNumber('minor', null)).toBeNull();
  });
});

describe('version helpers', () => {
  it('picks the version in force against the newest one by default', () => {
    const items = [v('4.0', 'in_review'), v('3.1', 'published'), v('3.0', 'superseded')].map((version) => ({ version }));
    expect(defaultPair(items)).toEqual(['3.1', '4.0']);
  });
  it('falls back to the two newest when the newest is the published one', () => {
    const items = [v('3.1', 'published'), v('3.0', 'superseded')].map((version) => ({ version }));
    expect(defaultPair(items)).toEqual(['3.0', '3.1']);
    expect(defaultPair([{ version: v('1.0', 'draft') }])).toEqual([undefined, '1.0']);
  });
  it('knows frozen statuses, short labels and the date a version is known by', () => {
    expect(isFrozen(v('1', 'superseded'))).toBe(true);
    expect(isFrozen(v('1', 'in_review'))).toBe(false);
    expect(shortLabel(v('3.1', 'published'))).toBe('3.1');
    expect(versionDate(v('1', 'published', { publishedAt: '2026-05-01T00:00:00Z' }))).toBe('2026-05-01T00:00:00Z');
  });
});
