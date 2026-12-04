/**
 * Permission model shared by the web app and tests (SDC-23). Access is always a permission key plus
 * an optional set of allowed scopes. Role templates are seed data only: nothing in the UI branches on them.
 */
import data from '../role-templates.json';

export type Scope = string;
/** Permission key → the scopes the user holds it at. */
export type PermissionSet = Readonly<Record<string, readonly Scope[]>>;

/** A declarative access rule: one permission (optionally limited to scopes), or any/all of nested rules. */
export type Rule =
  | { perm: string; scopes?: readonly Scope[] }
  | { anyOf: readonly Rule[] }
  | { allOf: readonly Rule[] };

export function holds(perms: PermissionSet, key: string, scopes?: readonly Scope[]): boolean {
  const held = perms[key];
  if (!held || held.length === 0) return false;
  return !scopes || scopes.some((s) => held.includes(s));
}

export function evaluate(perms: PermissionSet, rule: Rule): boolean {
  if ('perm' in rule) return holds(perms, rule.perm, rule.scopes);
  if ('anyOf' in rule) return rule.anyOf.some((r) => evaluate(perms, r));
  return rule.allOf.every((r) => evaluate(perms, r));
}

export const perm = (key: string, ...scopes: Scope[]): Rule => (scopes.length ? { perm: key, scopes } : { perm: key });
export const anyOf = (...rules: Rule[]): Rule => ({ anyOf: rules });
export const allOf = (...rules: Rule[]): Rule => ({ allOf: rules });

/** Every key a rule mentions (used by tests to prove rules only reference real permission keys). */
export function keysOf(rule: Rule): string[] {
  if ('perm' in rule) return [rule.perm];
  return ('anyOf' in rule ? rule.anyOf : rule.allOf).flatMap(keysOf);
}

export interface DevIdentity { id: string; nameEn: string; nameAr: string; roles: string[] }

export const permissionKeys: readonly string[] = data.permissions;
export const devIdentities: readonly DevIdentity[] = data.devIdentities;
const templates = data.templates as unknown as Record<string, Record<string, Scope>>;

/** Union of seed bundles, exactly like the backend's RoleTemplates.Union (tests and the dev identity picker only). */
export function permissionsForBundles(bundles: readonly string[]): PermissionSet {
  const out: Record<string, Scope[]> = {};
  for (const b of bundles) {
    for (const [key, scope] of Object.entries(templates[b] ?? {})) {
      const list = (out[key] ??= []);
      if (!list.includes(scope)) list.push(scope);
    }
  }
  return out;
}

export const bundleKeys: readonly string[] = Object.keys(templates);
