import { describe, expect, it } from 'vitest';
import { policyErrorText, policyFieldErrors, policyServerErrors } from './lib';

const ok = { pwMinLength: 12, lockoutAttempts: 5, sessionTimeoutMin: 30, maxConcurrentSessions: 3 };
const t = (k: string, o?: Record<string, unknown>) => `${k} ${JSON.stringify(o)}`;

describe('security policy field errors (FS-M01-3)', () => {
  it('flags each out-of-range value on its own field', () => {
    expect(policyFieldErrors(ok)).toEqual({});
    expect(policyFieldErrors({ ...ok, pwMinLength: 3, sessionTimeoutMin: 45 })).toEqual({ pwMinLength: 'range:8:64', sessionTimeoutMin: 'choice:15,30,60,120' });
    expect(policyFieldErrors({ ...ok, lockoutAttempts: 21, maxConcurrentSessions: 0 })).toEqual({ lockoutAttempts: 'range:3:20', maxConcurrentSessions: 'range:1:10' });
  });

  it('maps the API errors map to the fields, falling back to the known rule', () => {
    expect(policyServerErrors({ pwMinLength: ['range:8:64'], lockoutAttempts: ['3–20'], ipAllowlist: ['line 2'] }))
      .toEqual({ pwMinLength: 'range:8:64', lockoutAttempts: 'range:3:20' });
  });

  it('turns a rule into a translated sentence', () => {
    expect(policyErrorText(t, 'range:8:64')).toBe('sec.err.range {"min":"8","max":"64"}');
    expect(policyErrorText(t, 'choice:15,30,60,120')).toBe('sec.err.choice {"list":"15, 30, 60, 120"}');
  });
});
