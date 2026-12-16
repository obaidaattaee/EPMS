/** M09 publishing DTOs (backend: Epms.Modules.Pub). */

export type AudienceMode = 'include' | 'exclude';
export type AudienceAttr = 'all' | 'org_unit' | 'role' | 'job_title' | 'location' | 'group' | 'employment_type' | 'user';
export interface AudienceLine { mode: AudienceMode; attr: AudienceAttr; values: string[]; includeDescendants: boolean }
export interface ReadProof { scrollToEnd: boolean; minReadingSeconds: number | null; openAttachments: boolean }

export interface NamedOption { id?: string; code?: string; nameEn: string; nameAr: string | null; parentCode?: string | null }
export interface AudienceOptions {
  orgUnits: NamedOption[]; roles: NamedOption[]; jobTitles: NamedOption[]; locations: NamedOption[]; groups: NamedOption[]; employmentTypes: string[];
}

export interface PublishDraft {
  document: {
    id: string; code: string; titleEn: string | null; titleAr: string | null; typeCode: string; classification: string; status: string;
    ownerId: string; nextReviewDate: string | null; masterLanguage: string; languages: string[];
  };
  version: { id: string; label: string | null; changeClass: string | null; status: string; effectiveDate: string | null };
  current: { id: string; label: string | null } | null;
  previous: { id: string; rules: AudienceLine[]; dynamic: boolean } | null;
  scheduled: { id: string; effectiveAt: string } | null;
  translation: { rule: string; allowed: boolean; blockingLanguages: string[]; bannerLanguages: string[] };
  defaults: {
    attestationRequired: boolean; attestationMandatory: boolean; dueDays: number; frequency: string; frequencyMonths: number;
    readingSeconds: number; words: number; attachments: number; silentAllowed: boolean; rules: AudienceLine[];
  };
  timeZone: string; today: string; calendarDisplay: string;
  options: AudienceOptions;
  campaigns: { id: string; nameEn: string; nameAr: string | null }[];
  /** The version's knowledge check (M11); attempts null = unlimited. */
  quiz: { ready: boolean; questions: number; passMark: number; attempts: number | null } | null;
  channels: string[];
}

export interface AudiencePreview {
  total: number;
  perRule: { index: number; delta: number }[];
  byOrgUnit: { unitCode: string | null; nameEn: string; nameAr: string; count: number }[];
}

export interface ValidationResult {
  blockers: string[]; audienceCount: number; massConfirmRequired: boolean; masterOnlyBanner: boolean; bannerLanguages: string[];
  effectiveAt: string; acknowledgeBy: string;
}
export interface PublishResponse {
  publicationId: string; status: string; audienceCount: number; effectiveAt: string; supersededVersionId: string | null; supersededLabel: string | null;
  materialising: boolean;
}
export interface PublicationInfo {
  id: string; documentId: string; versionId: string; versionLabel: string; languages: string[]; status: string; effectiveAt: string;
  publishedAt: string | null; audienceCount: number; silent: boolean; materialising: boolean; retirementPending: boolean;
}

export interface DocumentPubStatus {
  current: { id: string; versionLabel: string; publishedAt: string | null; masterOnlyBanner: boolean; languages: string[]; audience: number } | null;
  scheduled: { id: string; versionLabel: string; effectiveAt: string } | null;
  retirement: { id: string; state: 'pending' | 'scheduled' | 'retired' | 'undone'; undoUntil: string; effectiveOn: string; reason: string; retiredAt: string | null } | null;
  affected: number; canPublish: boolean; canRetire: boolean; canWithdraw: boolean;
  /** A committed retirement waiting for its effective day can still be cancelled (pub.publish_retire). */
  canCancelRetirement?: boolean;
  publicLink: { slug: string; url: string } | null; publicAllowed: boolean;
}
export interface RetireResult { retirementId: string; undoUntil: string; affectedPeople: number }

export interface ExternalDocument {
  id: string; code: string; titleEn: string | null; titleAr: string | null; typeCode: string; status: string; currentVersionLabel: string | null;
  effectiveDate: string | null;
}
