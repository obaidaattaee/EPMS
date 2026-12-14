export type CaseStatus = 'new' | 'triage' | 'investigating' | 'closed_sub' | 'closed_unsub';
export type Severity = 'low' | 'medium' | 'high' | 'critical';

export interface Category { id: string; key: string; nameEn: string; nameAr: string; name: string; active: boolean; sort: number }
export interface DocumentOption { id: string; code: string; title: string }
export interface Receipt { key: string; keyHint: string; anonymous: boolean }
export interface MyReport { key: string; ref: string; categoryId: string; categoryEn: string; categoryAr: string; documentCode: string | null; submittedAt: string; status: CaseStatus }
export interface PersonRef { id: string; name: string; initials: string; avatarColor: string }
export interface CaseRow {
  id: string; ref: string; key: string; categoryId: string; category: string; documentCode: string | null; anonymous: boolean;
  severity: Severity | null; openedAt: string; status: CaseStatus; investigator: PersonRef | null;
}
export interface CaseKpis {
  total: number; open: number; new: number; avgDaysToClose: number | null; substantiatedPct: number | null; closedLast12: number;
  byStatus: Record<CaseStatus, number>;
}
export interface Member { userId: string; name: string; initials: string; avatarColor: string; role: 'lead' | 'member' }
export interface CaseMessage { id: string; side: 'team' | 'reporter'; body: string; at: string; author: string | null }
export interface CaseNote { id: string; body: string; at: string; author: PersonRef }
export interface CaseEvidence { id: string; name: string; size: number; status: string; side: 'reporter' | 'team'; at: string }
export interface CaseHistory { from: CaseStatus | null; to: CaseStatus; at: string; by: string | null; reason: string | null }
export interface CaseDetail {
  id: string; ref: string; key: string; anonymous: boolean; reporterName: string | null; categoryId: string; category: string;
  documentCode: string | null; documentTitle: string | null; description: string; status: CaseStatus; severity: Severity | null;
  openedAt: string; closedAt: string | null; finding: string | null; investigator: PersonRef | null; team: Member[];
  messages: CaseMessage[]; notes: CaseNote[]; evidence: CaseEvidence[]; history: CaseHistory[]; nextStatuses: CaseStatus[];
  canAssign: boolean; canTransition: boolean; itsmEnabled: boolean; itsmRef: string | null; version: number;
}
export interface VioSettings {
  anonymousEnabled: boolean; externalEnabled: boolean; reporterSeesOutcome: boolean; intakeTeam: PersonRef[];
  itsmFields: string[]; availableItsmFields: string[]; itsmConfigured: boolean;
}
export interface ReporterCase {
  keyHint: string; categoryEn: string; categoryAr: string; documentCode: string | null; status: CaseStatus | 'closed'; steps: string[];
  openedAt: string; messages: { id: string; side: 'team' | 'reporter'; body: string; at: string }[]; evidence: { id: string; name: string; at: string }[];
}
export interface SpeakUpInfo { tenantEn: string; tenantAr: string; anonymousEnabled: boolean }
