import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { registerNavBadge } from '../../shell/badges';
import { ReportConcernAction } from './MyReports';

/** `/$page` screens of the speak-up module (M16), code-split. */
export const vioPages: Record<string, ComponentType> = {
  cases: lazy(() => import('./pages/CasesPage').then((m) => ({ default: m.CasesPage }))),
  'speakup-settings': lazy(() => import('./pages/SettingsPage').then((m) => ({ default: m.SettingsPage }))),
};

export const CasePage = lazy(() => import('./pages/CasePage').then((m) => ({ default: m.CasePage })));
export const FollowUpPage = lazy(() => import('./pages/SpeakUpPages').then((m) => ({ default: m.FollowUpPage })));
export const PublicReportPage = lazy(() => import('./pages/SpeakUpPages').then((m) => ({ default: m.PublicReportPage })));

registerNavBadge('cases.count', '/violations/cases/count');
registerDocumentPanel({ id: 'vio-report', area: 'action', order: 45, labelKey: 'vio.form.title', permission: perm('vio.report'), flag: 'violations', component: ReportConcernAction });
