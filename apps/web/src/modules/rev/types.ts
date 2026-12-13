/** M13 Review and Lifecycle API shapes (`/api/v1/reviews`). */
export interface ReviewPerson { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string }

export type ReviewOutcome = 'no_change' | 'minor' | 'major' | 'retire';

export interface ReviewRow {
  documentId: string; code: string; titleEn: string; titleAr: string | null; typeCode: string; status: string; owner: ReviewPerson | null;
  departmentCode: string; departmentEn: string | null; departmentAr: string | null; frequencyMonths: number; nextReviewDate: string; daysLeft: number;
  /** none · d{n} (the n-day reminder went out) · due · escalated */
  stage: string; cycleId: string | null; escalated: boolean; pendingOutcome: ReviewOutcome | null; revisionVersionId: string | null;
  canRecord: boolean; lastRemindedAt: string | null;
}

export interface ReviewList { items: ReviewRow[]; total: number; nextCursor: string | null; today: string; canRemind: boolean }

export interface ReviewKpis {
  due30: number; due90: number; overdue: number; overdueDelta: number; onTimeRate: number | null; onTimeCount: number; onTimeTrend: number[];
  /** The tenant's reminder offsets in days (M02 rule), largest first. */
  offsets: number[]; escalateAfterDays: number;
}

export interface CalendarDay { date: string; count: number; overdueCount: number }

export interface ReviewCycle {
  id: string; documentId: string; dueDate: string; status: 'open' | 'completed' | 'cancelled'; stage: string; outcome: ReviewOutcome | null;
  pendingOutcome: ReviewOutcome | null; notes: string | null; decidedBy: ReviewPerson | null; decidedAt: string | null; completedAt: string | null;
  revisionVersionId: string | null; retirementId: string | null; escalatedTo: ReviewPerson[]; openedAt: string; onTime: boolean;
}

export interface ReviewSchedule {
  frequencyMonths: number; frequencySource: 'type_default' | 'override'; overrideReason: string | null; anchorDate: string; nextReviewDate: string;
  daysLeft: number; typeDefaultMonths: number;
}

export interface DocumentReview {
  documentId: string; code: string; titleEn: string; titleAr: string | null; status: string; owner: ReviewPerson | null;
  schedule: ReviewSchedule | null; openCycle: ReviewCycle | null; history: ReviewCycle[]; canRecord: boolean; canConfigure: boolean; canRemind: boolean;
}

export interface OutcomeResult {
  cycle: ReviewCycle; documentCode: string; revisionVersionId: string | null; retirementId: string | null; undoUntil: string | null;
  nextReviewDate: string | null; frequencyMonths: number;
}

export interface RemindResult { sent: number; alreadyReminded: number; skipped: number }

export type HoldScope = 'document' | 'document_type' | 'org_unit' | 'tenant';

export interface LegalHold {
  id: string; nameEn: string; nameAr: string | null; matterRef: string | null; scopeType: HoldScope; scopeRef: string | null;
  scopeNameEn: string | null; scopeNameAr: string | null; reason: string; placedBy: ReviewPerson | null; placedAt: string;
  releasedBy: ReviewPerson | null; releasedAt: string | null; releaseReason: string | null; itemsHeld: number; active: boolean;
}

export interface HoldList { items: LegalHold[]; kpis: { active: number; itemsPreserved: number; purgesSkipped: number; releasedThisYear: number }; canManage: boolean }
