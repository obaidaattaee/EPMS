import type { ComponentType } from 'react';

/**
 * Approval-task context slot (M08 §7.4, used by M15 §7.7 "Control mapping impact"): extra read-only context shown under the change summary.
 * Registered at module load (a module's `routes.ts`); each panel renders nothing when it has nothing to say.
 */
/** `changeClass` of the version under review (minor / major), when the subject is a document version. */
export interface ApprovalContextProps { documentId: string; changeClass?: string | null }
export interface ApprovalContextPanel { id: string; order: number; component: ComponentType<ApprovalContextProps> }

const panels = new Map<string, ApprovalContextPanel>();

export function registerApprovalContext(panel: ApprovalContextPanel) { panels.set(panel.id, panel); }
export function approvalContextPanels(): ApprovalContextPanel[] { return [...panels.values()].sort((a, b) => a.order - b.order || a.id.localeCompare(b.id)); }
