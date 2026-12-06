/** Version records and compare results (M05, `/api/v1/ver`). */
export type VersionStatus = 'draft' | 'in_review' | 'approved' | 'published' | 'superseded' | 'retired' | 'archived';
export type ChangeClass = 'major' | 'minor';

export interface VersionInfo {
  id: string;
  documentId: string;
  status: VersionStatus;
  provisionalLabel: string;
  basedOnVersionId: string | null;
  basedOnLabel: string | null;
  authorId: string;
  coAuthorIds: string[];
  editors: string[];
  createdAt: string;
  lastSavedAt: string | null;
  version: number;
  label: string | null;
  displayLabel: string;
  changeClass: ChangeClass | null;
  changeSummaryEn: string | null;
  changeSummaryAr: string | null;
  whatChangedEn: string | null;
  whatChangedAr: string | null;
  whatChangedAiSourced: boolean;
  whatChangedConfirmed: boolean;
  restoredFromVersionId: string | null;
  contentHash: string | null;
  submitCount: number;
  submittedAt: string | null;
  approvedAt: string | null;
  publishedAt: string | null;
  effectiveDate: string | null;
  supersededAt: string | null;
  retiredAt: string | null;
  archivedAt: string | null;
}

export interface VersionPerson { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string }
export interface VersionItem { version: VersionInfo; author: VersionPerson | null; coAuthors: VersionPerson[]; canEditChangeInfo: boolean }
export interface VersionList { documentId: string; code: string; status: string; canRestore: boolean; seesDrafts: boolean; items: VersionItem[] }

export type DiffOp = 'eq' | 'ins' | 'del';
export interface DiffToken { op: DiffOp; text: string }
export type ClauseChange = 'added' | 'removed' | 'modified' | 'moved' | 'unchanged';
export interface ClauseDiff {
  stableKey: string;
  numberA: string | null;
  numberB: string | null;
  change: ClauseChange;
  heading: boolean;
  sectionKey: string | null;
  textA: string | null;
  textB: string | null;
  tokens: DiffToken[];
  movedFrom: string | null;
}
export interface DiffSummary { added: number; removed: number; modified: number; moved: number; unchanged: number; affectedSections: string[] }
export interface VersionComparison {
  aId: string;
  bId: string;
  language: 'en' | 'ar';
  mode: 'clauses' | 'document';
  clauses: ClauseDiff[];
  summary: DiffSummary;
  textA: string | null;
  textB: string | null;
  textTokens: DiffToken[] | null;
}

export interface ChangeInfoBody {
  changeClass: ChangeClass | null;
  summaryEn: string | null;
  summaryAr: string | null;
  whatChangedEn: string | null;
  whatChangedAr: string | null;
  whatChangedAiInteractionId: string | null;
  whatChangedConfirmed: boolean;
}
