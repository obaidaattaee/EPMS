import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerEditorPanel } from '../authoring/slots';
import { registerApprovalContext } from '../wf/slots';
import { MappingImpactChips, MappingPanel } from './MappingPanel';

/** `/$page` screens owned by frameworks & mapping (M15), code-split. Detail pages have their own routes. */
export const cmpPages: Record<string, ComponentType> = {
  frameworks: lazy(() => import('./pages/FrameworksPage').then((m) => ({ default: m.FrameworksPage }))),
  coverage: lazy(() => import('./pages/CoveragePage').then((m) => ({ default: m.CoveragePage }))),
};

export const FrameworkPage = lazy(() => import('./pages/FrameworkPage').then((m) => ({ default: m.FrameworkPage })));
export const FrameworkImportPage = lazy(() => import('./pages/FrameworkImportPage').then((m) => ({ default: m.FrameworkImportPage })));
export const ControlPage = lazy(() => import('./pages/ControlPage').then((m) => ({ default: m.ControlPage })));

// The editor's Mapping tab (replaces M04's placeholder under the same id). Owners map their own documents; the API checks the scope.
registerEditorPanel({ id: 'mapping', area: 'side', order: 0, labelKey: 'aut.p.map', permission: perm('cmp.manage_mapping'), component: MappingPanel });

// Approval screen (M08): what approving this version changes in control coverage.
registerApprovalContext({ id: 'cmp-impact', order: 10, component: MappingImpactChips });
