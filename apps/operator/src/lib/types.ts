/** Operator API shapes (M19 contract). */
export type TenantStatus = 'provisioning' | 'active' | 'trial' | 'suspended' | 'terminating' | 'purged';
export type Edition = 'shared' | 'dedicated' | 'onprem';

export interface OperatorMe { id: string; name: string; email: string; permissions: string[]; csrfToken: string | null }
export interface Region { key: string; nameEn: string; nameAr: string; cityEn: string; cityAr: string; noteEn: string; noteAr: string }

export interface TenantRow {
  id: string; slug: string; host: string; nameEn: string; nameAr: string; region: string; edition: Edition;
  planId: string; planCode: string; planNameEn: string; planNameAr: string; status: TenantStatus;
  activeUsers: number; documents: number; storageBytes: number; aiTokens: number; health: number; createdAt: string;
}
export interface Paged<T> { items: T[]; nextCursor: string | null; total?: number }

export interface Stats {
  tenants: number; users: number; uptime30d: number; aiTokensMonth: number;
  usersByRegion: { region: string; users: number }[];
  tenantsByEdition: { edition: Edition; tenants: number }[];
  platformUsers: { month: string; users: number }[];
}

export type ProvisionStepKey = 'kms' | 'identity' | 'database' | 'search' | 'invitation';
export interface Provisioning { tenantId: string; status: TenantStatus; steps: { key: ProvisionStepKey; status: 'pending' | 'done' | 'failed' }[] }

export interface Feature { key: string; enabled: boolean; planEnabled: boolean; overridden: boolean; reason: string | null }
export type TermStepKey = 'export' | 'retention' | 'purge' | 'certificate';
export interface Termination {
  status: 'exporting' | 'retention' | 'purging' | 'purged' | 'blocked'; requestedAt: string; retentionDays: number; purgeAfter: string | null;
  legalHold: boolean; exportReady: boolean; certificateReady: boolean; purgedAt: string | null;
  steps: { key: TermStepKey; status: 'pending' | 'active' | 'done' | 'blocked' }[];
}
export interface RegionMigration { id: string; fromRegion: string; toRegion: string; reason: string; requestedBy: string; approvedBy: string | null; status: string; requestedAt: string }
export interface TenantDetail {
  tenant: TenantRow & {
    legalEntity: string; primaryContactEmail: string; subdomain: string; customDomain: string | null; customDomainStatus: string | null;
    defaultLanguage: string; languages: string[]; trialEndsAt: string | null;
  };
  kpis: { activeUsers: number; documents: number; storageBytes: number; aiTokensMonth: number; activeUsersTrend: number[] };
  dau: { day: string; users: number }[];
  features: Feature[];
  termination: Termination | null;
  regionMigrations: RegionMigration[];
}

export interface Plan {
  id: string; code: 'business' | 'enterprise' | 'government' | string; version: number; nameEn: string; nameAr: string; descriptionEn: string; descriptionAr: string;
  userLimit: number | null; storageGb: number; aiTokensMonth: number; maxFrameworks: number | null; isActive: boolean; tenants: number;
  features: Record<string, boolean>;
}
export type PlanInput = Omit<Plan, 'id' | 'version' | 'tenants' | 'isActive'>;

export type AccessStatus = 'pending' | 'approved' | 'denied' | 'expired' | 'revoked';
export interface AccessRequest {
  id: string; tenantId: string; tenantSlug: string; tenantNameEn: string; tenantNameAr: string; reason: string; ticketRef: string | null;
  windowHours: 2 | 4 | 8; status: AccessStatus; active: boolean; requestedBy: string; requestedAt: string; decidedAt: string | null;
  startsAt: string | null; endsAt: string | null; remainingMinutes: number | null;
}

export type DayStatus = 'up' | 'degraded' | 'down';
export interface Health {
  status: 'operational' | 'degraded' | 'outage'; uptime90d: number; checkedAt: string; regions: string[];
  services: { key: string; status: DayStatus; p95Ms: number; uptimePct: number; days: { day: string; status: DayStatus }[] }[];
  latency: { hour: string; api: number; search: number }[]; sloMs: number;
  incidents: { id: string; service: string; severity: 'degraded' | 'outage'; titleEn: string; titleAr: string | null; startedAt: string; durationMinutes: number }[];
}

/** Feature keys shown as switches on the tenant page (M19 §7.1 b). */
export const DETAIL_FLAGS = ['ai.assistant', 'ai.authoring', 'exceptions', 'violations', 'portal.external', 'docs.public', 'siem.streaming'] as const;
/** The plan checklist rows (M19 §7.1 d) and the feature keys each needs. */
export const PLAN_CHECKLIST: { key: string; features: string[] }[] = [
  { key: 'core', features: [] },
  { key: 'frameworks', features: [] },
  { key: 'excVio', features: ['exceptions', 'violations'] },
  { key: 'ai', features: ['ai.assistant', 'ai.authoring'] },
  { key: 'portal', features: ['portal.external'] },
  { key: 'hosting', features: ['hosting.dedicated'] },
  { key: 'byok', features: ['byok'] },
];
