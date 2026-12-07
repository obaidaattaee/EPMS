import type { DiffSummary } from '../versions/types';

/** Workflow DTOs (M08 §6, `/api/v1/wf`). */

export type NodeKind = 'step' | 'parallel' | 'condition';
export type Rule = 'all' | 'any' | 'quorum';
export type AssigneeType = 'user' | 'role' | 'head' | 'group';
export type Decision = 'approve' | 'reject' | 'return' | 'info';

export interface AssigneeSpec { type: AssigneeType; userId?: string | null; roleId?: string | null; unit?: string | null; groupId?: string | null }
export interface EscalationSpec { type: 'line_manager' | 'role' | 'chain'; roleId?: string | null; chain?: string[] | null; reassign?: boolean }
export interface ConditionSpec { field: string; op: string; value: string }

export interface WfNode {
  id: string;
  kind: NodeKind;
  nameEn: string;
  nameAr: string;
  assignee?: AssigneeSpec | null;
  fallback?: AssigneeSpec | null;
  slaDays?: number;
  escalateAfterDays?: number | null;
  escalation?: EscalationSpec | null;
  rule?: Rule;
  quorumN?: number | null;
  branches?: WfNode[] | null;
  condition?: ConditionSpec | null;
  yes?: WfNode[] | null;
  no?: WfNode[] | null;
}

export interface WfGraph { nodes: WfNode[] }

export interface Selector {
  docTypes?: string[] | null;
  changeClasses?: string[] | null;
  classifications?: string[] | null;
  riskRatings?: string[] | null;
  riskMin?: number | null;
  riskMax?: number | null;
  fastTrack?: boolean | null;
}

export interface TemplateRow {
  id: string; key: string; nameEn: string; nameAr: string; subjectKind: string; status: 'draft' | 'active' | 'retired'; version: number; draftDirty: boolean;
  glyphs: ('s' | 'p' | 'c')[]; selector: Selector; inFlight: number; priority: number; updatedAt: string;
}

export interface TemplateDraft {
  id: string; key: string; nameEn: string; nameAr: string; subjectKind: string; status: string; currentVersion: number; draftVersion: number; draftDirty: boolean;
  priority: number; graph: WfGraph; selector: Selector; restartFrom: 'first' | 'returning_step'; fastTrack: boolean; fastTrackExec: WfNode | null; inFlight: number;
  inFlightOnCurrent: number; sodPolicyOn: boolean; updatedAt: string;
}

export interface GraphError { nodeId: string | null; code: string }

export interface SimulatedPerson { id: string; nameEn: string; nameAr: string | null; delegatedFrom: string | null; source: string }
export interface SimulatedUnit { nodeId: string; nameEn: string; nameAr: string; slaDays: number; people: SimulatedPerson[]; unassignable: boolean }
export interface SimulatedStep { nodeId: string; kind: NodeKind; nameEn: string; nameAr: string; rule: Rule; quorumN: number | null; slaDays: number; units: SimulatedUnit[] }
export interface SimulationResult {
  subject: string; titleEn: string; titleAr: string; steps: SimulatedStep[]; conditions: { nodeId: string; nameEn: string; nameAr: string; outcome: boolean }[];
  estimatedWorkingDays: number; estimatedDue: string;
}

export interface Named { id: string; key?: string; code?: string; nameEn: string; nameAr: string }
export interface DesignerOptions {
  roles: (Named & { key: string })[];
  groups: (Named & { kind: string; active: boolean })[];
  units: (Named & { code: string; active: boolean })[];
  fields: { key: string; labelEn: string; labelAr: string; type: string; options: { value: string; labelEn: string; labelAr: string }[]; active: boolean }[];
  docTypes: { code: string; nameEn: string; nameAr: string }[];
  sodPolicyOn: boolean;
  canManageSod: boolean;
}

export interface Person { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string; jobTitleEn: string | null; jobTitleAr: string | null }

export interface InboxTaskRow {
  taskId: string; code: string; instanceId: string; documentCode: string; label: string | null; titleEn: string; titleAr: string; fastTrack: boolean;
  stepNameEn: string; stepNameAr: string; stepNo: number; stepCount: number; changeClass: string | null; author: Person | null; dueAt: string | null; mine: boolean;
  paused: boolean; delegatedFrom: Person | null;
}
export interface InboxRow {
  id: string; code: string; titleEn: string; titleAr: string; subtitle: string | null; requesterId: string | null; riskLabel: string | null; dueAt: string | null;
  link: string;
}
export interface InboxResult {
  items: InboxTaskRow[];
  kpis: { pending: number; dueSoon: number; overdue: number; avgTurnaroundDays: number | null; prevAvgTurnaroundDays: number | null; spark: (number | null)[] };
  tabs: { key: string; count: number }[];
  extra: InboxRow[] | null;
}

export interface TrackerTask {
  taskId: string; code: string; assignee: Person | null; delegatedFrom: Person | null; status: string; decision: Decision | null; decidedAt: string | null;
  comment: string | null; sodDisabled: boolean; escalationLevel: number; dueAt: string | null; createdAt: string; decidedRole: string | null; endReason: string | null;
  hash: string | null;
}
export interface TrackerUnit { nodeId: string; nameEn: string; nameAr: string; tasks: TrackerTask[] }
export interface TrackerStep {
  seq: number; nodeId: string; kind: NodeKind; nameEn: string; nameAr: string; status: string; outcome: boolean | null; rule: Rule; quorumN: number | null;
  startedAt: string | null; dueAt: string | null; completedAt: string | null; units: TrackerUnit[];
}
export interface CommentView { id: string; author: Person | null; body: string; clauseKey: string | null; mentions: string[]; createdAt: string }
export interface SubjectView {
  kind: string; subjectId: string; documentId: string | null; displayId: string; titleEn: string; titleAr: string; label: string | null; changeClass: string | null;
  summaryEn: string | null; summaryAr: string | null; whatChangedEn: string | null; whatChangedAr: string | null; whatChangedAiSourced: boolean; whatChangedConfirmed: boolean;
  compareWithId: string | null; compareWithLabel: string | null; masterLanguage: 'en' | 'ar'; languages: string[]; classification: string | null; diff: DiffSummary | null;
}
export interface TaskView {
  taskId: string; code: string; status: string; decision: Decision | null; dueAt: string | null; assignee: Person | null; delegatedFrom: Person | null; mine: boolean;
  canDecide: boolean; readOnly: boolean; sodBlocked: boolean; sodPolicyOn: boolean; canAdmin: boolean; isAuthor: boolean; instanceId: string; instanceStatus: string;
  fastTrack: boolean; justification: string | null; startedAt: string; startedBy: Person | null; templateNameEn: string; templateNameAr: string; templateVersion: number;
  stepNo: number; stepCount: number; stepNameEn: string; stepNameAr: string; plannedEffectiveDate: string | null; subject: SubjectView; steps: TrackerStep[];
  comments: CommentView[]; languages: string[];
}
export interface ContentClause { stableKey: string; number: string; text: string; heading: boolean }

export interface SubmissionPreview {
  versionId: string; masterLanguage: 'en' | 'ar'; changeClass: string | null; changeSummaryEn: string | null; changeSummaryAr: string | null;
  suggestedChangeClass: string | null; blockers: string[]; templateId: string | null; templateNameEn: string | null; templateNameAr: string | null;
  route: SimulationResult | null;
}

export interface DelegationView {
  id: string; from: Person | null; to: Person | null; startsOn: string; endsOn: string; templateIds: string[] | null; note: string | null; active: boolean; createdAt: string;
}

export interface LatestApproval { instanceId: string; status: string; endReason: string | null; taskCode: string | null }
