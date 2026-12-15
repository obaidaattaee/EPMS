/** M19 tenant-side shapes (subscription, onboarding, operator access, domains, tenant switch). */
export type QuotaKind = 'users' | 'storage' | 'ai_tokens' | 'documents';
export interface Quota { kind: QuotaKind; used: number; limit: number | null; pct: number }
export interface Subscription {
  plan: { id: string; code: string; nameEn: string; nameAr: string; descriptionEn: string; descriptionAr: string };
  edition: 'shared' | 'dedicated' | 'onprem'; region: string; renewsAt: string | null;
  features: { key: string; enabled: boolean }[];
  quotas: Quota[];
  trend: { month: string; activeUsers: number; storageBytes: number }[];
}
export interface QuotaStatus { quotas: { kind: QuotaKind; pct: number; blocked: boolean }[] }

export type StepKey = 'admin' | 'languages' | 'branding' | 'sso' | 'org_data' | 'frameworks';
export interface OnboardingStep { key: StepKey; status: 'pending' | 'done' | 'skipped'; auto: boolean; completedAt: string | null; skipReason: string | null }
export interface Onboarding { tenantNameEn: string; tenantNameAr: string; admin: { name: string; email: string } | null; done: number; total: number; pct: number; steps: OnboardingStep[] }

export type AccessStatus = 'pending' | 'approved' | 'denied' | 'expired' | 'revoked';
export interface OperatorAccessRow {
  id: string; operatorName: string; reason: string; ticketRef: string | null; windowHours: number; status: AccessStatus; active: boolean;
  requestedAt: string; startsAt: string | null; endsAt: string | null;
}

export type DomainStatus = 'pending_dns' | 'issuing' | 'active' | 'failed';
export interface Domains {
  subdomain: string; host: string; customDomain: string | null; customDomainStatus: DomainStatus | null;
  records: { type: 'CNAME' | 'TXT'; name: string; value: string }[]; failureReason: string | null;
}
export interface MyTenant { slug: string; nameEn: string; nameAr: string; current: boolean; url: string }
