import { describe, expect, it } from 'vitest';
import { allOf, anyOf, evaluate, holds, perm, permissionsForBundles, permissionKeys } from './index';

describe('permission rules', () => {
  const p = { 'doc.edit': ['own'], 'rpt.view': ['team'] } as const;
  it('checks key and scope', () => {
    expect(holds(p, 'doc.edit')).toBe(true);
    expect(holds(p, 'doc.edit', ['all'])).toBe(false);
    expect(holds(p, 'doc.edit', ['all', 'own'])).toBe(true);
    expect(holds(p, 'audit.view')).toBe(false);
  });
  it('combines rules', () => {
    expect(evaluate(p, anyOf(perm('audit.view'), perm('rpt.view', 'team')))).toBe(true);
    expect(evaluate(p, allOf(perm('doc.edit'), perm('audit.view')))).toBe(false);
  });
  it('unions bundles like the backend', () => {
    const s = permissionsForBundles(['compliance', 'employee']);
    expect(s['self.service']).toBeDefined();
    for (const k of Object.keys(s)) expect(permissionKeys).toContain(k);
  });
});
