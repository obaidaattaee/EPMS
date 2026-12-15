export type PeriodKey = '30d' | 'qtr' | 'ytd';
export type ScopeKind = 'org' | 'team' | 'own';

export interface TrendDto { dir: 'up' | 'down' | 'flat'; delta: number; tone: 'good' | 'bad' | 'neutral' }
export interface KpiDto { key: string; /** null: nothing measured in the period (shown as —). */ value: number | null; unit: 'count' | 'pct' | 'days' | 'hours'; trend: TrendDto | null; spark: number[]; href: string }
export interface PersonRef { id: string; name: string; initials: string; color: string }
export interface DashboardCaps { remind: boolean; schedule: boolean; export: boolean; frameworks: boolean; exceptions: boolean; ai: boolean; analytics: boolean; weights: boolean }
export interface SummaryDto {
  scope: { kind: ScopeKind; available: ScopeKind[]; tenantName: string; unitName: string | null };
  period: PeriodKey; index: number; indexTrend: number | null;
  weights: { attestation: number; reviews: number; coverage: number; sla: number };
  hero: { key: 'attestation' | 'reviews' | 'coverage' | 'sla'; value: number }[];
  kpis: KpiDto[]; caps: DashboardCaps;
}
export interface TrendSeries { months: string[]; attestation: (number | null)[]; coverage: (number | null)[]; target: number }
export interface StatusCount { status: string; count: number }
export interface DepartmentBar { key: string; label: string; completed: number; inProgress: number; overdue: number; total: number; completedPct: number; inProgressPct: number; overduePct: number }
export interface FrameworkReadiness { id: string; short: string; name: string; color: string; mapped: number; controls: number; pct: number; gaps: number; domains: { name: string; pct: number }[] }
export interface Pipeline { draft: number; inReview: number; approved: number; published: number; avgDaysToApprove: number | null; stepsWithinSlaPct: number; fastTrackInFlight: number; sodDisabled: boolean; selfApproved: number }
export interface RiskMatrixDto { hidden: boolean; cells: { likelihood: number; impact: number; count: number }[] }
export interface ActivityItem { id: string; at: string; actor: PersonRef | null; verb: string; objectType: string; objectId: string; label: string | null; icon: string; tone: string }
export interface AttentionRow { documentId: string; code: string; title: string; issue: 'review_overdue' | 'attestation_below_70' | 'translation_outdated'; due: string | null; owner: PersonRef | null; department: string; rate: number | null }

export type Cell = string | number | boolean | null;
export interface WidgetDto { key: string; columns: string[]; rows: Cell[][]; meta?: Record<string, unknown> | null }
export interface SectionDto { section: string; kpis: KpiDto[]; widgets: WidgetDto[]; sodDisabled: boolean; selfApproved: number; ai: boolean; hidden: boolean }
export interface DrillDto { section: string; widget: string; key: string; columns: string[]; rows: Cell[][]; total: number; page: number; pageSize: number; link: string | null }

export interface DatasetField { key: string; labelEn: string; labelAr: string; type: string; groupable: boolean; measure: boolean }
export interface DatasetDefinition { key: string; labelEn: string; labelAr: string; fields: DatasetField[]; scopeRuleEn: string; flag: string | null }
export interface DatasetResult { source: string; groupBy: string; fields: string[]; rows: Record<string, Cell>[]; truncated: boolean }
export interface ScheduleSummary { id: string; cadence: 'weekly' | 'monthly'; weekday: number | null; dayOfMonth: number | null; at: string; format: string; active: boolean; recipients: number; nextRunAt: string; lastRunAt: string | null; lastStatus: string | null }
export interface SavedReport {
  id: string; name: string; nameEn: string | null; nameAr: string | null; source: string; groupBy: string; fields: string[]; filters: Record<string, string>;
  chart: 'bar' | 'line' | 'doughnut' | 'table'; tone: string; owner: PersonRef | null; sharedWith: string[]; schedule: ScheduleSummary | null; lastRunAt: string | null; canEdit: boolean;
}
export interface Recipient { kind: 'user' | 'group'; id: string; name: string; detail: string | null }
export interface ExportJob { id: string; target: string; format: string; status: 'queued' | 'running' | 'ready' | 'failed'; fileName: string | null; rowCount: number | null; downloadUrl: string | null; error: string | null }
