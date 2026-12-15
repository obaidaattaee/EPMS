/** M14 exceptions: shapes of `/api/v1/exceptions` (ExcRow, ExcDetail, settings, routing rules). */
export type ExcStatus = 'draft' | 'pending' | 'approved' | 'rejected' | 'expired' | 'closed' | 'revoked';
export type RiskLevel = 'low' | 'medium' | 'high' | 'critical';

export interface ExcPerson { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string; jobTitleEn: string | null; jobTitleAr: string | null }

export interface ExcRow {
  id: string; code: string; titleEn: string | null; titleAr: string | null; documentCode: string; documentTitleEn: string | null; documentTitleAr: string | null;
  clauses: string[]; requester: ExcPerson | null; department: string | null; departmentEn: string | null; departmentAr: string | null;
  likelihood: number; impact: number; riskScore: number; riskLevel: RiskLevel; startDate: string; expiryDate: string; daysLeft: number; status: ExcStatus;
  compensatingControls: string[]; renewalOfCode: string | null; createdAt: string;
}
export interface ExcPage { items: ExcRow[]; total: number; nextCursor: string | null }

export interface ExcRouteTask {
  taskId: string; code: string; assignee: ExcPerson | null; delegatedFrom: ExcPerson | null; status: string; decision: string | null; dueAt: string | null; decidedAt: string | null;
}
export interface ExcRouteStep { nodeId: string; nameEn: string; nameAr: string; status: string; tasks: ExcRouteTask[] }
export interface ExcEvent { type: string; actor: ExcPerson | null; at: string; data: Record<string, unknown> | null }
export interface ExcActions { canDecide: boolean; myTaskId: string | null; canEdit: boolean; canSubmit: boolean; canRenew: boolean; canClose: boolean; canRevoke: boolean; readOnly: boolean }

export interface ExcDetail {
  row: ExcRow; justification: string; scopeText: string | null; scopeSystems: string[]; clauseList: { stableKey: string; number: string }[];
  documentId: string; documentOwner: ExcPerson | null; workflowName: string | null; workflowNameAr: string | null; sodAdjusted: boolean; sodPolicyOn: boolean;
  closedReason: string | null; closeNote: string | null; revokedReason: string | null; decidedAt: string | null; renewalCode: string | null; renewalStatus: ExcStatus | null;
  route: ExcRouteStep[]; events: ExcEvent[]; actions: ExcActions; requestedMonths: number; imported: boolean; approverEvidence: string | null;
  /** Supporting evidence (scanned files); `canAttach` while the requester's request is a draft or pending. */
  attachments: ExcAttachment[]; canAttach: boolean;
}

export interface ExcAttachment { fileId: string; name: string; contentType: string; size: number; addedBy: string; addedAt: string; canRemove: boolean }

export interface ExcKpis { active: number; pending: number; expiring30: number; expired: number; sparkActive: number[] }
export interface RiskCell { likelihood: number; impact: number; count: number }

export interface ExcSettings { maxMonths: number; expiryReminderDays: number[]; allowRenewal: boolean; durationChoices: number[]; sodPolicyOn: boolean; updatedAt: string | null; canEdit: boolean }
export interface TemplateStep { nameEn: string; nameAr: string }
export interface RoutingRule {
  id: string; documentTypeCode: string | null; riskLevel: RiskLevel; templateId: string; templateNameEn: string | null; templateNameAr: string | null; steps: TemplateStep[]; priority: number;
}
export interface TemplateOption { id: string; key: string; nameEn: string; nameAr: string; steps: TemplateStep[] }
export interface RulesView { rules: RoutingRule[]; templates: TemplateOption[]; types: { code: string; nameEn: string; nameAr: string }[]; canEdit: boolean }

export interface ClauseOption { stableKey: string; number: string; text: string; heading: boolean }
