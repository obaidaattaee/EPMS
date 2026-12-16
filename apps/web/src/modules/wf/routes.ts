import { lazy, type ComponentType } from 'react';
import { anyOf, perm } from '@epms/permissions';
import { registerEditorPanel } from '../authoring/slots';
import { registerProfileSection, registerUserSection } from '../iam/slots';
import { registerNavBadge } from '../../shell/badges';
import { DelegationsSection, SubmitAction } from './actions';

/** Workflow screens (M08), code-split. */
export const ApprovalPage = lazy(() => import('./pages/ApprovalPage').then((m) => ({ default: m.ApprovalPage })));
export const WorkflowDesignerPage = lazy(() => import('./pages/WorkflowDesignerPage').then((m) => ({ default: m.WorkflowDesignerPage })));

/** `/$page` screens owned by the workflow module. */
export const wfPages: Record<string, ComponentType> = {
  approvals: lazy(() => import('./pages/ApprovalsPage').then((m) => ({ default: m.ApprovalsPage }))),
  workflows: lazy(() => import('./pages/WorkflowsPage').then((m) => ({ default: m.WorkflowsPage }))),
};

// Editor header: Submit for approval (the gate and doc.submit scope are checked by the API).
registerEditorPanel({ id: 'wf-submit', area: 'action', order: 90, labelKey: 'wf.sub.button', permission: perm('doc.submit'), component: SubmitAction });
// Profile: my delegations (own; the API scopes the list).
registerProfileSection({ id: 'wf-delegations', order: 20, permission: anyOf(perm('wf.review_approve'), perm('exc.approve')), component: DelegationsSection });
// Sidebar badge on Approvals: my open tasks.
registerNavBadge('approvals.count', '/wf/tasks/mine/count');
// Users › user drawer: an administrator manages that person's delegations (G-M08-6; the API allows anyone's with config.org).
registerUserSection({ id: 'wf-delegations', order: 20, permission: perm('config.org'), component: DelegationsSection });
