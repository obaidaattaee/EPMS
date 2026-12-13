import { lazy, type ComponentType } from 'react';
import { perm } from '@epms/permissions';
import { registerDocumentPanel } from '../lib/slots';
import { registerAttachmentBadge } from '../lib/reading';
import { registerDocTypeSection } from '../adm/slots';
import { AcknowledgePanel, AttachmentOpenedBadge } from './panel';
import { DisciplinarySection } from './settings';

/** Attestation screens (M10), code-split. */
export const CampaignPage = lazy(() => import('./pages/CampaignPage').then((m) => ({ default: m.CampaignPage })));

/** `/$page` screens owned by the attestation module. */
export const attPages: Record<string, ComponentType> = {
  acknowledgments: lazy(() => import('./pages/AcknowledgmentsPage').then((m) => ({ default: m.AcknowledgmentsPage }))),
  campaigns: lazy(() => import('./pages/CampaignsPage').then((m) => ({ default: m.CampaignsPage }))),
  team: lazy(() => import('./pages/TeamPage').then((m) => ({ default: m.TeamPage }))),
};

// Document page side column: "Acknowledge this policy" (renders its own card, nothing without an open request).
registerDocumentPanel({ id: 'att-ack', area: 'side', order: 5, labelKey: 'att.p.title', permission: perm('att.attest'), component: AcknowledgePanel, bare: true });
// Attachments tab: Opened / Not opened chips.
registerAttachmentBadge(AttachmentOpenedBadge);
// Document-type modal (M02): HR disciplinary link settings.
registerDocTypeSection({ id: 'att-disciplinary', order: 10, component: DisciplinarySection });
