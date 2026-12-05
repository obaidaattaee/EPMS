import { lazy, type ComponentType } from 'react';

/** Identity & access screens, code-split per page. */
export const iamPages: Record<string, ComponentType> = {
  users: lazy(() => import('./pages/UsersPage').then((m) => ({ default: m.UsersPage }))),
  'user-import': lazy(() => import('./pages/UserImportPage').then((m) => ({ default: m.UserImportPage }))),
  roles: lazy(() => import('./pages/RolesPage').then((m) => ({ default: m.RolesPage }))),
  security: lazy(() => import('./pages/SecurityPage').then((m) => ({ default: m.SecurityPage }))),
  profile: lazy(() => import('./pages/ProfilePage').then((m) => ({ default: m.ProfilePage }))),
};
