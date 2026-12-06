import { lazy } from 'react';
import { anyOf, perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { registerEditorPanel } from '../authoring/slots';
import { ChangeInfoPanel, ChangeMarkers, DocumentVersionsTab } from './panels';

/** Version history and compare (M05), code-split. */
export const VersionsPage = lazy(() => import('./pages/VersionsPage').then((m) => ({ default: m.VersionsPage })));

// The API filters versions by VER-06; the tab is there for everyone who can open the document.
registerDocumentPanel({ id: 'versions', area: 'tab', order: 20, labelKey: 'ver.tab', component: DocumentVersionsTab });
registerEditorPanel({ id: 'change-info', area: 'side', order: 60, labelKey: 'ver.ci.tab', permission: anyOf(perm('doc.edit'), perm('doc.view_drafts')), component: ChangeInfoPanel });
registerEditorPanel({ id: 'ver-marks', area: 'action', order: 0, labelKey: 'ver.tab', component: ChangeMarkers });
