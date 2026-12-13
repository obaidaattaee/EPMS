import { lazy, type ComponentType } from 'react';
import { anyOf, perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { registerNavBadge } from '../../shell/badges';
import { MyOverdueFlag, OwnerQuestionsButton, QuickActions } from './panel';

/** Employee portal screens (M12), code-split. My Tasks is the home of every tenant role. */
export const TasksPage = lazy(() => import('./pages/TasksPage').then((m) => ({ default: m.TasksPage })));
export const OwnerQuestionsPage = lazy(() => import('./pages/QuestionsPages').then((m) => ({ default: m.OwnerQuestionsPage })));

/** Who opens the owner inbox: document owners (authors hold doc.edit) and policy administration; the API filters to the questions they may answer. */
export const ownerInboxRule = anyOf(perm('doc.edit'), perm('pub.publish_retire'));

/** `/$page` screens owned by the portal. */
export const prtPages: Record<string, ComponentType> = {
  requests: lazy(() => import('./pages/QuestionsPages').then((m) => ({ default: m.RequestsPage }))),
};

// Sidebar badge on My Tasks: everything waiting for me across modules.
registerNavBadge('tasks.count', '/prt/tasks/count');
// Document page: quick actions under the acknowledge panel, and my overdue flag in the header.
registerDocumentPanel({ id: 'prt-quick', area: 'side', order: 20, labelKey: 'prt.qa.title', permission: perm('self.service'), component: QuickActions, bare: true });
registerDocumentPanel({ id: 'prt-overdue', area: 'flag', order: 5, labelKey: 'prt.doc.myOverdue', permission: perm('att.attest'), component: MyOverdueFlag });
registerDocumentPanel({ id: 'prt-owner-questions', area: 'action', order: 40, labelKey: 'prt.doc.questions', permission: ownerInboxRule, component: OwnerQuestionsButton });
