import { lazy, type ComponentType } from 'react';

/** Organization & configuration screens (M02), code-split per page. */
export const admPages: Record<string, ComponentType> = {
  org: lazy(() => import('./pages/OrgPage').then((m) => ({ default: m.OrgPage }))),
  'doc-types': lazy(() => import('./pages/DocTypesPage').then((m) => ({ default: m.DocTypesPage }))),
  metadata: lazy(() => import('./pages/MetadataPage').then((m) => ({ default: m.MetadataPage }))),
  reminders: lazy(() => import('./pages/RemindersPage').then((m) => ({ default: m.RemindersPage }))),
  branding: lazy(() => import('./pages/BrandingPage').then((m) => ({ default: m.BrandingPage }))),
  'config-history': lazy(() => import('./pages/ConfigHistoryPage').then((m) => ({ default: m.ConfigHistoryPage }))),
  'import-center': lazy(() => import('./pages/ImportCenterPage').then((m) => ({ default: m.ImportCenterPage }))),
};
