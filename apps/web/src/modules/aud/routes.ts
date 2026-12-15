import { lazy, type ComponentType } from 'react';

/** `/$page` screens owned by audit and evidence (M18). */
export const audPages: Record<string, ComponentType> = {
  audit: lazy(() => import('./pages/AuditPage').then((m) => ({ default: m.AuditLogPage }))),
  'elevated-access': lazy(() => import('./pages/AuditPage').then((m) => ({ default: m.ElevatedAccessPage }))),
  evidence: lazy(() => import('./pages/EvidencePage').then((m) => ({ default: m.EvidencePage }))),
};
