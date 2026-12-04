import { describe, expect, test } from 'vitest';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { parse } from 'yaml';
import templates from '../role-templates.json';
import catalogue from '../catalogue.json';

interface Row { key: string; srs?: string; cells: string[] }
interface Matrix { roles: string[]; cells: Record<string, string>; matrix: Row[]; extensions: Row[] }

const matrix = parse(readFileSync(fileURLToPath(new URL('../../../docs/srs-permission-matrix.yaml', import.meta.url)), 'utf8')) as Matrix;
const tpl = templates.templates as Record<string, Record<string, string>>;

describe('role templates equal SRS §10 (docs/srs-permission-matrix.yaml)', () => {
  test('the ten SRS roles, in order', () => {
    expect(matrix.roles).toEqual(Object.keys(tpl));
  });

  test.each([...matrix.matrix, ...matrix.extensions].map((r) => [r.key, r] as const))('%s matches cell by cell', (_key, row) => {
    expect(row.cells).toHaveLength(matrix.roles.length);
    matrix.roles.forEach((role, i) => {
      const cell = row.cells[i]!;
      const expected = cell === '–' ? undefined : matrix.cells[cell];
      if (cell !== '–') expect(expected, `unknown SRS cell "${cell}"`).toBeDefined();
      expect(tpl[role]![row.key], `${role} × ${row.key}`).toBe(expected);
    });
  });

  test('templates grant nothing outside the matrix', () => {
    const known = new Set([...matrix.matrix, ...matrix.extensions].map((r) => r.key));
    for (const [role, t] of Object.entries(tpl))
      for (const key of Object.keys(t)) expect(known.has(key), `${role} grants unlisted ${key}`).toBe(true);
  });

  test('every catalogue key is in the matrix', () => {
    const known = new Set([...matrix.matrix, ...matrix.extensions].map((r) => r.key));
    expect(templates.permissions.filter((k) => !known.has(k))).toEqual([]);
  });
});


describe('permission catalogue', () => {
  const byKey = new Map(catalogue.permissions.map((p) => [p.key, p]));
  test('covers exactly the permission keys, each in a known group with EN/AR text', () => {
    expect([...byKey.keys()].sort()).toEqual([...templates.permissions].sort());
    const groups = new Set(catalogue.groups.map((g) => g.key));
    for (const p of catalogue.permissions) {
      expect(groups.has(p.group), p.key).toBe(true);
      for (const t of [p.label, p.description]) { expect(t).toHaveLength(2); expect(t.every((s) => s.trim().length > 0), p.key).toBe(true); }
    }
  });
  test('every template scope is allowed by the catalogue and has a label', () => {
    for (const [role, perms] of Object.entries(tpl))
      for (const [key, scope] of Object.entries(perms)) {
        expect(byKey.get(key)!.scopes, `${role} × ${key}`).toContain(scope);
        expect(Object.keys(catalogue.scopeLabels)).toContain(scope);
      }
  });
});
