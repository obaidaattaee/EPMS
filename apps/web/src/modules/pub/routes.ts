import { lazy } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { PublicationActions, PublicLinkPanel, ReattestContext } from './actions';
import { registerApprovalContext } from '../wf/slots';

/** Publishing screens (M09), code-split. */
export const PublishPage = lazy(() => import('./pages/PublishPage').then((m) => ({ default: m.PublishPage })));
export const PartnerLibraryPage = lazy(() => import('./pages/PartnerLibraryPage').then((m) => ({ default: m.PartnerLibraryPage })));
export const PublicDocumentPage = lazy(() => import('./pages/PublicDocumentPage').then((m) => ({ default: m.PublicDocumentPage })));

// Document header: Publish, Retire (+ undo chip) and Withdraw. The API enforces pub.publish_retire and the document state.
registerDocumentPanel({ id: 'pub-actions', area: 'action', order: 20, labelKey: 'pub.publish', permission: perm('pub.publish_retire'), component: PublicationActions });
// Side card: the public link (PUB-07), only while the tenant flag is on.
registerDocumentPanel({ id: 'pub-public', area: 'side', order: 90, labelKey: 'pub.pl.title', permission: perm('pub.publish_retire'), flag: 'pub.public', component: PublicLinkPanel });
// Approval task: "N people to re-attest" for a major change (G-M08-7).
registerApprovalContext({ id: 'pub-reattest', order: 20, component: ReattestContext });
