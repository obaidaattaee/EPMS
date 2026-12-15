import { lazy } from 'react';
import { anyOf, perm } from '@epms/permissions';
import { registerEditorPanel } from '../authoring/slots';
import { registerOutdatedClauseLink, registerReaderLanguage } from '../lib/slots';
import { OutdatedClauseLink, TranslationAction, TranslationApprovalContext, useLocReaderLanguage } from './components';
import { registerApprovalContext } from '../wf/slots';

/** Translation editor (M06 §7.1), code-split. */
export const TranslatePage = lazy(() => import('./pages/TranslatePage').then((m) => ({ default: m.TranslatePage })));

// Editor header: "AR: 2 out of date" and the Translation button (the grid itself checks edit or review rights).
registerEditorPanel({ id: 'translation', area: 'action', order: 10, labelKey: 'loc.translation', permission: anyOf(perm('doc.edit'), perm('doc.view_drafts')), component: TranslationAction });
// Document page: reader language, notice A / banner B and the per-clause "Updated in English — view" link (LOC-05).
registerReaderLanguage(useLocReaderLanguage);
registerOutdatedClauseLink(OutdatedClauseLink);
// Approval task: "Arabic translation: out of date (n)" under the change summary (G-M06-3).
registerApprovalContext({ id: 'loc-translations', order: 5, component: TranslationApprovalContext });
