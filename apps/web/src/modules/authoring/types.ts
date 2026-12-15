/** M04 authoring DTOs (backend: Epms.Modules.Authoring.Application). */
import type { JsonNode } from '@epms/editor';
import type { LifecycleStatus } from '@epms/ui';
import type { Classification } from '../lib/types';

export interface PersonRef { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string }

export interface EditorDocument {
  id: string; code: string; typeCode: string; titleEn: string | null; titleAr: string | null; status: LifecycleStatus; classification: Classification;
  masterLanguage: 'en' | 'ar'; owner: PersonRef | null; departmentCode: string; categoryId: string; reviewFrequencyMonths: number | null;
  effectiveDate: string | null; frameworkIds: string[]; custom: Record<string, unknown>; currentVersionLabel: string | null; version: number;
  /** Languages the document is maintained in (master first); a second one is added in Edit details (G-M06-1). */
  languages?: ('en' | 'ar')[] | null;
}
export interface EditorVersion {
  id: string; label: string; status: string; basedOnLabel: string | null; author: PersonRef | null; coAuthors: PersonRef[]; editors: string[]; lastSavedAt: string | null;
}
export type FileScanStatus = 'pending' | 'quarantined' | 'clean' | 'rejected';
export interface SourceFileView { fileId: string; name: string; contentType: string; size: number; status: FileScanStatus; previewUrl: string | null; convertible: boolean }
export interface EditorVariant {
  id: string; language: 'en' | 'ar'; isMaster: boolean; content: JsonNode; sourceMode: 'editor' | 'uploaded'; source: SourceFileView | null;
  wordCount: number; clauseCount: number; savedAt: string | null; savedBy: PersonRef | null; etag: number; collabEpoch: number;
}
export interface ClauseInfo { stableKey: string; number: string; isHeading: boolean; sectionKey: string; textPlain: string; html: string; aiSuggested: boolean }
export interface SubmitCheck { key: string; ok: boolean }
/** "Changed by {editor} · {time}" for a clause changed in this version (G-M05-2). */
export interface ClauseChangeInfo { stableKey: string; changedBy: PersonRef | null; changedAt: string }
export interface EditorView {
  document: EditorDocument; version: EditorVersion; variant: EditorVariant; clauses: ClauseInfo[]; canEdit: boolean; canManage: boolean;
  /** Editors, and reviewers with an open approval task on the version (G-M04-2): may add inline comments. */
  canComment?: boolean;
  /** Clauses changed in this version and who changed each last (G-M05-2). */
  clauseChanges?: ClauseChangeInfo[];
  readOnlyReason: string | null; flags: Record<string, boolean>; collabUrl: string; collabDocument: string; submitChecks: SubmitCheck[]; maxAttachmentMb: number; allowDocxConvert: boolean;
}
export interface CollabToken { token: string; documentName: string; url: string; expiresAt: string; color: string }

export interface DraftMeta {
  titleEn: string | null; titleAr: string | null; categoryId: string | null; departmentCode: string | null; ownerId: string | null; classification: Classification;
  masterLanguage: 'en' | 'ar'; reviewFrequencyMonths: number | null; frameworkIds: string[]; custom: Record<string, unknown>;
}
export type StartMode = 'template' | 'upload' | 'clone' | 'framework' | 'ai';
export interface CreateDraftRequest {
  typeCode: string; meta: DraftMeta; start: StartMode; sourceFileId?: string | null; cloneOfDocumentId?: string | null; copyAttachments?: boolean; aiPrompt?: string | null;
  /** "From a framework template": the framework key, or "key/domain" for one domain. */
  frameworkTemplateId?: string | null;
}
/** GET /aut/framework-templates/{key}: the domains a framework template would create (AUT-09). */
export interface FrameworkTemplateDto {
  key: string; short: string; nameEn: string | null; nameAr: string | null; controls: number; maxControls: number;
  domains: { code: string; nameEn: string | null; nameAr: string | null; controls: number }[];
}
export interface DraftCreated { documentId: string; code: string; versionId: string }

export interface CommentDto { id: string; author: PersonRef | null; body: string; createdAt: string; editedAt: string | null; canEdit: boolean; canDelete: boolean; mentions: PersonRef[] }
export interface ThreadDto {
  id: string; clauseKey: string | null; clauseNumber: string | null; quote: string | null; status: 'open' | 'resolved'; detached: boolean; createdBy: PersonRef | null;
  createdAt: string; resolvedBy: PersonRef | null; resolvedAt: string | null; comments: CommentDto[];
}

export interface AttachmentDto {
  id: string; fileId: string; name: string; titleEn: string | null; titleAr: string | null; kind: string; size: number; contentType: string;
  status: FileScanStatus; downloadUrl: string | null; rejectReason: string | null; addedAt: string;
}

export interface ExportStatus { id: string; status: 'queued' | 'running' | 'done' | 'failed'; fileId: string | null; downloadUrl: string | null; error: string | null }
export interface PreviewResult { url: string | null; status: string }
export interface ConvertResult { html: string; warnings: string[] }

export interface TemplateSection { key: string; titleEn: string; titleAr: string; guidanceEn: string | null; guidanceAr: string | null; mandatory: boolean; sort?: number }
export interface TemplateInfo { id: string; typeCode: string; nameEn: string; nameAr: string; version: number; sections: TemplateSection[] }
export interface TemplateTypeRow {
  typeCode: string; nameEn: string; nameAr: string; icon: string; templateId: string | null; version: number | null; sections: number; mandatory: number; updatedAt: string | null;
}
export interface AutSettings { maxAttachmentMb: number; autosaveCeilingS: number; allowDocxConvert: boolean; version: number }
