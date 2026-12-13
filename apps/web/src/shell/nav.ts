import { evaluate, type PermissionSet } from '@epms/permissions';
import { workNav } from '../modules/work/nav';
import { knowledgeNav } from '../modules/knowledge/nav';
import { meNav } from '../modules/me/nav';
import { authoringNav } from '../modules/authoring/nav';
import { complianceNav } from '../modules/compliance/nav';
import { casesNav } from '../modules/cases/nav';
import { setupNav } from '../modules/setup/nav';
import { orgNav } from '../modules/org/nav';
import type { NavGroup, NavItem } from './nav-types';

/** Typed nav registry, in sidebar order. Each module owns its `nav.ts`. */
export const NAV: readonly NavGroup[] = [workNav, knowledgeNav, meNav, authoringNav, complianceNav, casesNav, setupNav, orgNav];

export const ALL_ITEMS: readonly NavItem[] = NAV.flatMap((g) => g.items);

export const canSee = (item: NavItem, perms: PermissionSet, flags: Readonly<Record<string, boolean>>) =>
  evaluate(perms, item.permission) && (!item.flag || flags[item.flag] === true);

/** Items the user can access; groups with no visible items are dropped. */
export function visibleNav(perms: PermissionSet, flags: Readonly<Record<string, boolean>>): NavGroup[] {
  return NAV.map((g) => ({ ...g, items: g.items.filter((i) => canSee(i, perms, flags)) })).filter((g) => g.items.length > 0);
}

/** The nav item that owns a path segment (directly or via `also`). */
export const itemForPage = (page: string) => ALL_ITEMS.find((i) => i.id === page || i.also?.includes(page));

/** Fixed pages under /documents that belong to Documents, not to a document code. */
const DOCUMENT_PAGES = new Set(['import', 'questions']);

/** The page key of a path: the first segment, except a document page (`/documents/{code}`), which belongs to the Library ("document"). */
export function pageKeyForPath(pathname: string): string {
  const [, first = '', second = ''] = pathname.split('/');
  return first === 'documents' && second && !DOCUMENT_PAGES.has(second) ? 'document' : first;
}
