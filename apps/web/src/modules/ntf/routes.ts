import { lazy, type ComponentType } from 'react';

/** Notification screens (M07), code-split per page. Integrations moved to M20 (modules/int) and embeds the Email section. */
export const ntfPages: Record<string, ComponentType> = {
  notifications: lazy(() => import('./pages/NotificationsPage').then((m) => ({ default: m.NotificationsPage }))),
  templates: lazy(() => import('./pages/TemplatesPage').then((m) => ({ default: m.TemplatesPage }))),
};
