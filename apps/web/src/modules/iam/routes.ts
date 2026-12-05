import { lazy, type ComponentType } from 'react';

/** Identity & access screens, code-split per page. */
export const iamPages: Record<string, ComponentType> = {
  users: lazy(() => import('./pages/UsersPage').then((m) => ({ default: m.UsersPage }))),
};
