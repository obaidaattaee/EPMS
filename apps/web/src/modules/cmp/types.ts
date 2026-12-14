/** M15 API shapes (frameworks, controls, mappings, coverage). Mirrors backend/src/Modules/Epms.Modules.Cmp records. */
export type CoverageLevel = 'full' | 'partial' | 'none';
export type FrameworkKind = 'regulatory' | 'internal';

export interface DomainInfo { id: string; code: string; nameEn: string | null; nameAr: string | null; sort: number; controls: number; mapped: number }
export interface FrameworkInfo {
  id: string; key: string; short: string; nameEn: string | null; nameAr: string | null; authorityEn: string | null; authorityAr: string | null; version: string;
  kind: FrameworkKind; color: string; active: boolean; predecessorId: string | null; controls: number; mapped: number; full: number; partial: number; pct: number;
  domains: DomainInfo[];
}
export interface FrameworkList { items: FrameworkInfo[]; canManage: boolean }
export interface FrameworkDetail { framework: FrameworkInfo; predecessorVersion: string | null; importedAt: string | null; canManage: boolean; canMap: boolean }
export interface ControlInfo {
  id: string; frameworkId: string; frameworkShort: string; domainId: string; code: string; titleEn: string | null; titleAr: string | null;
  textEn: string | null; textAr: string | null; status: 'active' | 'removed_in_new_version'; coverage: CoverageLevel; viaEquivalence: boolean;
}
export interface ControlRow {
  id: string; code: string; titleEn: string | null; titleAr: string | null; domainId: string; status: string; coverage: CoverageLevel; viaEquivalence: boolean;
  pending: boolean; documents: string[];
}
export interface DocRef { id: string; code: string; titleEn: string | null; titleAr: string | null }
export interface ChangeRow { id: string; change: 'added' | 'changed' | 'removed'; code: string; titleEn: string | null; titleAr: string | null; diff: Record<string, unknown[]> | null; impacted: DocRef[] }
export interface ChangeLog { fromVersion: string | null; toVersion: string; importedAt: string | null; items: ChangeRow[] }

export interface MappingInfo {
  id: string; controlId: string; controlCode: string; controlTitleEn: string | null; controlTitleAr: string | null; frameworkId: string; frameworkShort: string;
  frameworkColor: string; documentId: string; clauseStableKey: string | null; clauseNumber: string | null; coverage: 'full' | 'partial'; mappedBy: string;
  mappedAt: string; aiSuggested: boolean; note: string | null; externalRefs: string[];
}
export interface MappingRow { mapping: MappingInfo; documentCode: string; documentTitleEn: string | null; documentTitleAr: string | null; orphaned: boolean; canEdit: boolean }
export interface MappingList { items: MappingRow[]; canMap: boolean }
export interface ClauseOption { key: string; number: string; text: string; sectionKey: string | null }
export interface MappingImpact { controlCode: string; frameworkShort: string; from: CoverageLevel; to: CoverageLevel }

export interface HeatCell { domainId: string; nameEn: string | null; nameAr: string | null; controls: number; mapped: number; pct: number }
export interface HeatRow { frameworkId: string; short: string; nameEn: string | null; nameAr: string | null; color: string; pct: number; cells: HeatCell[] }
export interface GapControl { id: string; code: string; titleEn: string | null; titleAr: string | null; frameworkId: string; frameworkShort: string }
export interface CoverageGaps { controls: GapControl[]; documents: DocRef[] }
export interface TrendPoint { date: string; pct: number }
export interface CoverageSummary { gaps: number; equivalences: number; newSuggestions: number; aiEnabled: boolean; canMap: boolean }
export interface EquivalenceSide { controlId: string; code: string; titleEn: string | null; titleAr: string | null; frameworkId: string; frameworkShort: string }
export interface EquivalenceRow { id: string; a: EquivalenceSide; b: EquivalenceSide; basisEn: string | null; basisAr: string | null }
export interface EquivalenceList { items: EquivalenceRow[]; frameworks: { id: string; short: string; color: string }[]; canManage: boolean; countsAsCoverage: boolean }
export interface SuggestionRow {
  id: string; documentId: string; documentCode: string; documentTitleEn: string | null; documentTitleAr: string | null; clauseNumber: string | null;
  excerptEn: string | null; excerptAr: string | null; controlId: string; controlCode: string; controlTitleEn: string | null; controlTitleAr: string | null;
  frameworkShort: string; confidence: number; model: string; status: 'new' | 'accepted' | 'dismissed'; canDecide: boolean;
}

export interface ControlDocumentRow {
  mappingId: string; documentId: string; code: string; titleEn: string | null; titleAr: string | null; version: string | null; status: string;
  approvedOn: string | null; nextReview: string | null; attestationPct: number | null; coverage: 'full' | 'partial'; clauseNumber: string | null;
  aiSuggested: boolean; externalRefs: string[]; canEdit: boolean;
}
export interface ControlPage {
  control: ControlInfo; frameworkName: string; frameworkNameAr: string | null; frameworkColor: string; frameworkActive: boolean; domainNameEn: string | null;
  domainNameAr: string | null; pending: boolean; documents: ControlDocumentRow[]; equivalents: EquivalenceSide[]; canExport: boolean; canMap: boolean; canManage: boolean;
}

export type ImportFormat = 'xlsx' | 'csv' | 'oscal';
export type ImportMode = 'new' | 'update' | 'version';
export interface ImportIssue { rowNo: number; field: string | null; code: string; blocking: boolean }
export interface PreviewRow { rowNo: number; code: string | null; domain: string | null; titleEn: string | null; titleAr: string | null; status: string }
export interface ValidationReport { total: number; valid: number; duplicates: number; missingArabic: number; errors: number; domains: number; issues: ImportIssue[]; preview: PreviewRow[]; canSave: boolean }
export interface ImportJob {
  id: string; format: ImportFormat; mode: ImportMode; fileName: string; status: 'uploaded' | 'mapped' | 'validated' | 'saved'; headers: string[];
  columnMap: Record<string, string | null> | null; suggested: Record<string, string | null> | null; rows: number; targetFrameworkId: string | null; targetName: string | null;
  report: ValidationReport | null; changes: { added: number; changed: number; removed: number; fromVersion: string | null } | null; suggestedName: string | null;
  suggestedVersion: string | null; resultFrameworkId: string | null; savedControls: number | null; savedDomains: number | null;
}
