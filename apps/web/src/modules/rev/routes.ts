import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { ReviewSummaryPanel } from './panel';

/** `/$page` screens owned by the review and lifecycle module (M13), code-split. */
export const revPages: Record<string, ComponentType> = {
  reviews: lazy(() => import('./pages/ReviewsPage').then((m) => ({ default: m.ReviewsPage }))),
  'legal-holds': lazy(() => import('./pages/LegalHoldsPage').then((m) => ({ default: m.LegalHoldsPage }))),
};

// Document page side column: review summary (renders nothing when the reader has no review scope on the document).
registerDocumentPanel({ id: 'rev-summary', area: 'side', order: 20, labelKey: 'rev.p.title', permission: perm('review.view'), component: ReviewSummaryPanel, bare: true });
