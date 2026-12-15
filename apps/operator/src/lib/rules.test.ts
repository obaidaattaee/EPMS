import { describe, expect, it } from 'vitest';
import { checkSubdomain, isEmail } from './subdomain';
import { matchRoute, sectionOf } from './router';
import { confirmNameMatches, terminationSteps } from '../pages/TenantPage';
import { featuredPlanId, included } from '../pages/PlansPage';
import { stepErrors } from '../pages/NewTenantPage';
import { PLANS } from '../test-utils';

describe('subdomain rule (M19 §5)', () => {
  it('accepts lowercase letters, digits and hyphens, 3–30 long', () => {
    expect(checkSubdomain('acme')).toBe('ok');
    expect(checkSubdomain('acme-2')).toBe('ok');
    expect(checkSubdomain('ab')).toBe('invalid');
    expect(checkSubdomain('Acme')).toBe('invalid');
    expect(checkSubdomain('-acme')).toBe('invalid');
    expect(checkSubdomain('acme-')).toBe('invalid');
    expect(checkSubdomain('a'.repeat(31))).toBe('invalid');
    expect(checkSubdomain('acme.io')).toBe('invalid');
  });
  it('rejects the reserved words', () => {
    for (const w of ['www', 'api', 'admin', 'operator']) expect(checkSubdomain(w)).toBe('reserved');
  });
  it('checks e-mail shape', () => {
    expect(isEmail('admin@acme.com')).toBe(true);
    expect(isEmail('admin@acme')).toBe(false);
  });
});

describe('terminate confirmation (M19-US-04)', () => {
  it('needs the exact name, case included', () => {
    expect(confirmNameMatches('Acme Industries', 'Acme Industries')).toBe(true);
    expect(confirmNameMatches('acme industries', 'Acme Industries')).toBe(false);
    expect(confirmNameMatches('Acme Industries ', 'Acme Industries')).toBe(false);
    expect(confirmNameMatches('', '')).toBe(false);
  });
  it('maps server step states to the tracker', () => {
    expect(terminationSteps(null, 30).map((s) => s.state)).toEqual(['cur', 'todo', 'todo', 'todo']);
    const term = { steps: [{ key: 'export', status: 'done' }, { key: 'retention', status: 'active' }, { key: 'purge', status: 'blocked' }, { key: 'certificate', status: 'pending' }] };
    expect(terminationSteps(term as never, 30).map((s) => s.state)).toEqual(['done', 'cur', 'rej', 'todo']);
  });
});

describe('routes', () => {
  it('matches the console paths and keeps Tenants active for detail and wizard', () => {
    expect(matchRoute('/')).toEqual({ id: 'tenants' });
    expect(matchRoute('/tenants/new')).toEqual({ id: 'tenant-new' });
    expect(matchRoute('/tenants/0190a1b2-0000-7000-8000-000000000001')).toEqual({ id: 'tenant', tenantId: '0190a1b2-0000-7000-8000-000000000001' });
    expect(matchRoute('/tenants/<script>')).toEqual({ id: 'notFound' });
    expect(sectionOf({ id: 'tenant', tenantId: 'x' })).toBe('tenants');
    expect(sectionOf({ id: 'tenant-new' })).toBe('tenants');
  });
});

describe('plans', () => {
  it('a checklist row is included only when all its features are on', () => {
    expect(included(PLANS[0]!, ['exceptions', 'violations'])).toBe(true);
    expect(included(PLANS[0]!, ['ai.assistant', 'ai.authoring'])).toBe(false);
    expect(included(PLANS[0]!, [])).toBe(true);
  });
  it('features the plan with the most tenants', () => { expect(featuredPlanId(PLANS)).toBe('p-ent'); });
});

describe('wizard step validation', () => {
  const base = { nameEn: '', nameAr: '', legalEntity: '', primaryContactEmail: '', defaultLanguage: 'en' as const, region: '', edition: 'shared' as const, planId: '', subdomain: '', adminEmail: '' };
  it('requires name and legal entity first, then region, plan, an available subdomain and an admin e-mail', () => {
    expect(Object.keys(stepErrors(0, base, 'idle'))).toEqual(['nameEn', 'legalEntity']);
    expect(stepErrors(1, base, 'idle').region).toBeDefined();
    expect(stepErrors(2, base, 'idle').planId).toBeDefined();
    expect(stepErrors(3, { ...base, adminEmail: 'a@b.co' }, 'taken').subdomain).toBe('op.new.taken');
    expect(stepErrors(3, { ...base, adminEmail: 'a@b.co' }, 'available')).toEqual({});
  });
});
