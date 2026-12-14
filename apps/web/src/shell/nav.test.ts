import vm from 'node:vm';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import { bundleKeys, keysOf, permissionKeys, permissionsForBundles } from '@epms/permissions';
import en from '@epms/i18n/locales/en.json';
import { ALL_ITEMS, NAV, pageKeyForPath, visibleNav } from './nav';

/** Loads the mockup's role-based NAV (mockup/js/shell.js) without a browser: it is the reference the permission rules must reproduce. */
function mockupNav(): { g: string; items: { id: string; roles: string[] }[] }[] {
  const src = readFileSync(resolve(__dirname, '../../../../mockup/js/shell.js'), 'utf8');
  const stop = new Error('stop');
  const ctx: Record<string, unknown> = {
    window: { ROLES: [...bundleKeys] },
    document: { getElementById: () => ({ dataset: { page: 'tasks' } }), createElement: () => { throw stop; } },
    ls: { get: (_k: string, d: unknown) => d },
  };
  vm.createContext(ctx);
  try { vm.runInContext(src, ctx); } catch (e) { if (e !== stop) throw e; }
  return (ctx.window as { SHELL: { NAV: { g: string; items: { id: string; roles: string[] }[] }[] } }).SHELL.NAV;
}

const MOCK = mockupNav();
const flagsOn = { 'ai.assistant': true, exceptions: true, violations: true };
const ids = (groups: ReturnType<typeof visibleNav>) => groups.map((g) => `${g.labelKey}: ${g.items.map((i) => i.id).join(', ')}`);
const expectedFor = (role: string) => MOCK.map((g) => ({ g: g.g, items: g.items.filter((i) => i.roles.includes(role)).map((i) => i.id) }))
  .filter((g) => g.items.length).map((g) => `${g.g}: ${g.items.join(', ')}`);

describe('permission-driven navigation (M00-US-09, US-16)', () => {
  it('registry mirrors the mockup NAV order and ids', () => {
    expect(NAV.map((g) => g.labelKey)).toEqual(MOCK.map((g) => g.g));
    expect(NAV.map((g) => g.items.map((i) => i.id))).toEqual(MOCK.map((g) => g.items.map((i) => i.id)));
  });

  it.each(bundleKeys)('template %s sees exactly the mockup menu', (template) => {
    const visible = ids(visibleNav(permissionsForBundles([template]), flagsOn));
    expect(visible).toEqual(expectedFor(template));
    expect(visible).toMatchSnapshot();
  });

  it('the exceptions flag off hides the register and the rules (TEN-04)', () => {
    const p = permissionsForBundles(['compliance', 'policy_admin']);
    const on = ids(visibleNav(p, flagsOn)).join(' | ');
    const off = ids(visibleNav(p, { 'ai.assistant': true })).join(' | ');
    expect(on).toMatch(/exceptions/);
    expect(on).toMatch(/exception-rules/);
    expect(off).not.toMatch(/exceptions|exception-rules/);
  });

  it('employee: Work › My Tasks, Knowledge › Library (+ Assistant only with the flag), Me › Acknowledgments + Requests', () => {
    const p = permissionsForBundles(['employee']);
    expect(ids(visibleNav(p, {}))).toEqual(['g.work: tasks', 'g.knowledge: library', 'g.me: acknowledgments, requests']);
    expect(ids(visibleNav(p, flagsOn))).toEqual(['g.work: tasks', 'g.knowledge: library, assistant', 'g.me: acknowledgments, requests']);
  });

  it('follows permissions, not roles: employee + wf.review_approve also sees Approvals', () => {
    const p = { ...permissionsForBundles(['employee']), 'wf.review_approve': ['asg'] };
    expect(ids(visibleNav(p, {}))[0]).toBe('g.work: tasks, approvals');
  });

  it('no permissions → no menu at all (empty groups are hidden)', () => {
    expect(visibleNav({}, flagsOn)).toEqual([]);
  });

  it('every item declares a permission over real keys and a translated label', () => {
    for (const item of ALL_ITEMS) {
      for (const k of keysOf(item.permission)) expect(permissionKeys, `${item.id} → ${k}`).toContain(k);
      expect(en, item.labelKey).toHaveProperty([item.labelKey]);
    }
    for (const g of NAV) expect(en).toHaveProperty([g.labelKey]);
  });

  it('no item, rule or label references a role key', () => {
    const roles = new Set(bundleKeys);
    const json = JSON.stringify(NAV, (_k, v: unknown) => (typeof v === 'function' ? undefined : v));
    for (const r of roles) expect(json).not.toContain(`"${r}"`);
  });
});

describe('page key of a path', () => {
  it('a document code belongs to the Library; fixed pages under /documents belong to Documents', () => {
    expect(pageKeyForPath('/documents/POL-IT-0012')).toBe('document');
    expect(pageKeyForPath('/documents/import')).toBe('documents');
    expect(pageKeyForPath('/documents/questions')).toBe('documents');
    expect(pageKeyForPath('/documents')).toBe('documents');
    expect(pageKeyForPath('/tasks')).toBe('tasks');
  });
});
