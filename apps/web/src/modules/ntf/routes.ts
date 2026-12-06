import { lazy, type ComponentType } from 'react';

/** Notification screens (M07), code-split per page. */
export const ntfPages: Record<string, ComponentType> = {
  notifications: lazy(() => import('./pages/NotificationsPage').then((m) => ({ default: m.NotificationsPage }))),
  templates: lazy(() => import('./pages/TemplatesPage').then((m) => ({ default: m.TemplatesPage }))),
  integrations: lazy(() => import('./pages/IntegrationsPage').then((m) => ({ default: m.IntegrationsPage }))),
};
