/** M03 library DTOs (backend: Epms.Modules.Lib). */
import type { LifecycleStatus } from '@epms/ui';

export interface PersonRef { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string; active: boolean }
export interface CategoryRef { id: string; key: string; nameEn: string; nameAr: string; icon: string; tone: string }
export type Classification = 'public' | 'internal' | 'confidential' | 'restricted';

export interface DocumentListItem {
  id: string; code: string; typeCode: string; titleEn: string | null; titleAr: string | null; summaryEn: string | null; summaryAr: string | null;
  category: CategoryRef | null; owner: PersonRef | null; departmentCode: string; classification: Classification; status: LifecycleStatus;
  versionLabel: string | null; effectiveDate: string | null; nextReviewDate: string | null; overdue: boolean; translationStatus: string;
  attestationRequired: boolean; favourite: boolean; frameworkIds: string[]; languages: string[]; canEdit: boolean; canDelete: boolean;
  missingRequiredMetadata: boolean; version: number;
}
export interface DocumentLink { id: string; code: string; typeCode: string; titleEn: string | null; titleAr: string | null; status: LifecycleStatus; category: CategoryRef | null }
export interface RelatedDocument { relationId: string; kind: string; direction: 'in' | 'out'; label: string; document: DocumentLink; canRemove: boolean }
export interface CustomFieldValue { key: string; labelEn: string; labelAr: string; type: string; value: unknown; displayEn: string | null; displayAr: string | null; required: boolean }
export interface DocumentDetail {
  document: DocumentListItem; parent: DocumentLink | null; children: DocumentLink[]; related: RelatedDocument[]; custom: CustomFieldValue[];
  assignment: { users: PersonRef[]; groupIds: string[] } | null; views: number; reviewFrequencyMonths: number | null; masterLanguage: string;
  tags: string[]; canManageRelations: boolean; canSetAssignment: boolean;
}
export interface PublishedClause { stableKey: string; number: string; heading: boolean; textEn: string | null; textAr: string | null }
export interface PublishedAttachment { fileId: string; name: string; text: string }
export interface PublishedContent { documentId: string; versionLabel: string | null; clauses: PublishedClause[]; attachments: PublishedAttachment[] }

export interface TypeRef { code: string; nameEn: string; nameAr: string; icon: string }
export interface DepartmentRef { code: string; nameEn: string; nameAr: string }
export interface FrameworkRef { id: string; code: string; nameEn: string; nameAr: string }
export interface ClassificationRef { key: Classification; labelEn: string; labelAr: string }
export interface LibCatalog {
  types: TypeRef[]; categories: CategoryRef[]; departments: DepartmentRef[]; classifications: ClassificationRef[]; frameworks: FrameworkRef[];
  owners: PersonRef[]; abilities: { viewDrafts: boolean; edit: boolean; import: boolean; publishRetire: boolean };
}

export interface SearchHit {
  id: string; code: string; typeCode: string; titleEn: string | null; titleAr: string | null; titleHtml: string | null; status: LifecycleStatus;
  versionLabel: string | null; departmentCode: string; category: CategoryRef | null; snippetHtml: string | null;
  clause: { number: string; stableKey: string } | null; attachmentName: string | null; relevance: number;
}
export interface FacetBucket { key: string; count: number }
/** `degraded`: full-text search was down; these are title, summary and ID matches from the database (no facets or snippets). */
export interface SearchResult { items: SearchHit[]; nextCursor: string | null; total: number; facets: Record<string, FacetBucket[]>; degraded?: boolean }
export interface Suggestion { id: string; code: string; titleEn: string | null; titleAr: string | null; status: LifecycleStatus }

export interface SavedView { id: string; screen: string; name: string; query: Record<string, string>; isDefault: boolean; createdAt: string }
export interface RecentItem { document: DocumentListItem; viewedAt: string }
export interface CreatedDocument { id: string; code: string }

/** `/search` URL state: the query and the selected facets. */
export interface SearchParams { q?: string; type?: string[]; cat?: string[]; lang?: string[]; modal?: string }
