import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { registerProfileSection } from '../iam/slots';
import { ChatLinksSection, OpenCourseAction } from './chat';

/** `/$page` screens owned by integrations & public API (M20). Integrations embeds M07's Email section. */
export const intPages: Record<string, ComponentType> = {
  integrations: lazy(() => import('./pages/IntegrationsPage').then((m) => ({ default: m.IntegrationsPage }))),
  'hr-sync': lazy(() => import('./pages/HrSyncPage').then((m) => ({ default: m.HrSyncPage }))),
};

/** `/link-chat?token=`: links a Teams/Slack account to the signed-in person (bare page, no sidebar). */
export const LinkChatPage = lazy(() => import('./chat').then((m) => ({ default: m.LinkChatPage })));

// Profile: the chat apps linked to my account.
registerProfileSection({ id: 'int-chat-links', order: 40, permission: perm('self.service'), component: ChatLinksSection });
// Document page: "Open course" when the document is linked to an LMS course (LTI 1.3).
registerDocumentPanel({ id: 'int-open-course', area: 'action', order: 30, labelKey: 'int.lms.open', permission: perm('self.service'), component: OpenCourseAction });
