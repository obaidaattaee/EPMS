import { lazy, type ComponentType } from 'react';

/** `/$page` screens owned by reporting (M17), code-split (ECharts loads only here). */
export const rptPages: Record<string, ComponentType> = {
  dashboard: lazy(() => import('./pages/DashboardPage').then((m) => ({ default: m.DashboardPage }))),
  analytics: lazy(() => import('./pages/AnalyticsPage').then((m) => ({ default: m.AnalyticsPage }))),
  reports: lazy(() => import('./pages/ReportsPage').then((m) => ({ default: m.ReportsPage }))),
};
