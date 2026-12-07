import { describe, expect, it } from 'vitest';
import { attrOptions, emptyLine, lineComplete, ltr, MASS_THRESHOLD, nextDay, RESTRICTED_ATTRS, signed } from './lib';
import type { AudienceOptions } from './types';

const fmt = (n: number) => new Intl.NumberFormat('en').format(n);
const options: AudienceOptions = {
  orgUnits: [{ code: 'IT', nameEn: 'Information Technology', nameAr: 'تقنية المعلومات', parentCode: null }, { code: 'IT-INF', nameEn: 'Infrastructure', nameAr: null, parentCode: 'IT' }],
  roles: [{ id: 'r1', nameEn: 'Employee', nameAr: 'موظف' }],
  jobTitles: [{ nameEn: 'Engineer', nameAr: 'مهندس' }],
  locations: [{ id: 'l1', nameEn: 'Riyadh HQ', nameAr: 'المقر الرئيسي' }],
  groups: [{ id: 'g1', nameEn: 'IT contractors', nameAr: 'متعاقدو التقنية' }],
  employmentTypes: ['employee', 'intern', 'external'],
};
const L = (en: string, ar: string | null) => ar ?? en;

describe('rule rows', () => {
  it('shows signed deltas with a true minus sign and grouped thousands', () => {
    expect(signed(2480, fmt)).toBe('+2,480');
    expect(signed(-46, fmt)).toBe('−46');
    expect(signed(0, fmt)).toBe('+0');
  });

  it('treats Everyone as complete without values and any other line only with a value', () => {
    expect(lineComplete({ mode: 'include', attr: 'all', values: [], includeDescendants: true })).toBe(true);
    expect(lineComplete(emptyLine())).toBe(false);
    expect(lineComplete({ ...emptyLine('exclude', 'employment_type'), values: ['intern'] })).toBe(true);
  });

  it('starts a new line as an org unit with sub-units included', () => {
    expect(emptyLine()).toEqual({ mode: 'include', attr: 'org_unit', values: [], includeDescendants: true });
  });

  it('offers the values of each attribute with bilingual labels; people are searched, not listed', () => {
    const t = (k: string) => `t:${k}`;
    expect(attrOptions('org_unit', options, L, t)).toEqual([
      { value: 'IT', label: 'تقنية المعلومات', parent: null }, { value: 'IT-INF', label: 'Infrastructure', parent: 'IT' },
    ]);
    expect(attrOptions('group', options, L, t)).toEqual([{ value: 'g1', label: 'متعاقدو التقنية', parent: null }]);
    expect(attrOptions('job_title', options, L, t)[0]!.value).toBe('Engineer');
    expect(attrOptions('employment_type', options, L, t).map((o) => o.label)).toEqual(['t:uimp.rules.et.employee', 't:uimp.rules.et.intern', 't:uimp.rules.et.external']);
    expect(attrOptions('user', options, L, t)).toEqual([]);
    expect(attrOptions('all', options, L, t)).toEqual([]);
  });

  it('limits Restricted documents to people and groups, and confirms above 500', () => {
    expect([...RESTRICTED_ATTRS]).toEqual(['group', 'user']);
    expect(MASS_THRESHOLD).toBe(500);
  });
});

describe('timing', () => {
  it('schedules for the next calendar day, across month and year ends and leap days', () => {
    expect(nextDay('2026-12-07')).toBe('2026-12-08');
    expect(nextDay('2026-12-31')).toBe('2027-01-01');
    expect(nextDay('2028-02-28')).toBe('2028-02-29');
    expect(nextDay('2027-02-28')).toBe('2027-03-01');
  });

  it('isolates document codes as LTR runs inside Arabic text', () => {
    expect(ltr('PRC-IT-0014')).toBe('⁦PRC-IT-0014⁩');
  });
});
