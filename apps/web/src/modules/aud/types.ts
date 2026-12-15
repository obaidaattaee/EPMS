export interface Actor { id: string; name: string; initials: string; color: string; type: string }
export interface AuditRow {
  id: string; seq: number; at: string; actor: Actor | null; actorType: string; action: string; family: string; objectType: string; objectId: string;
  objectLabel: string | null; ip: string | null; hash: string; cold: boolean;
}
export interface AuditPage { items: AuditRow[]; nextCursor: string | null; approxTotal: number; capped: boolean }
export interface AuditDetail {
  id: string; seq: number; at: string; actor: Actor | null; actorType: string; action: string; family: string; objectType: string; objectId: string;
  objectLabel: string | null; before: unknown; after: unknown; ip: string | null; userAgent: string | null; device: string | null; traceId: string | null;
  prevHash: string | null; hash: string; hashValid: boolean; openLink: string | null;
}
export interface AuditStatus {
  ok: boolean; eventCount: number; lastVerifiedAt: string | null; firstBrokenSeq: number | null; lastAnchor: { date: string; hash: string } | null;
  siemStreaming: boolean; verifiedThroughSeq: number; configEventsOnly: boolean; retentionYears: number;
}
export interface Volume { days: number; points: { date: string; count: number }[] }
export interface ExportFile { name: string; url: string | null; size: number }
export interface ExportLog { id: string; kind: string; status: 'queued' | 'running' | 'done' | 'failed' | 'expired'; requestedAt: string; expiresAt: string; rowCount: number | null; sizeBytes: number; files: ExportFile[]; error: string | null }
export interface Anchor { date: string; headSeq: number; headHash: string; anchorHash: string; prevAnchorHash: string | null; objectLockUntil: string; createdAt: string }
export interface Person { id: string; name: string; initials: string; color: string; external: boolean }
export interface Grant {
  id: string; grantee: Person | null; requestedBy: Person | null; approver: Person | null; classification: string; orgUnits: string[]; documentIds: string[];
  frameworks: string[]; reason: string; status: 'pending' | 'approved' | 'rejected' | 'active' | 'expired' | 'revoked'; days: number; startsAt: string | null;
  endsAt: string | null; requestedAt: string; decidedAt: string | null; decisionNote: string | null; canApprove: boolean; canRevoke: boolean;
}
export interface GrantList { items: Grant[]; maxDays: number; canRequest: boolean; canApprove: boolean }
export interface ActiveElevation { active: boolean; endsAt: string | null; grants: number }
export type ScopeType = 'documents' | 'framework' | 'control' | 'campaign' | 'org_unit' | 'user';
export type Content = 'versions' | 'approvals' | 'attestations' | 'exceptions' | 'mappings' | 'audit_extract';
export interface Pack {
  id: string; name: string; scopeType: ScopeType; scopeRefs: string[]; from: string; to: string; contents: Content[]; language: 'en' | 'ar' | 'both'; preset: string | null;
  status: 'queued' | 'running' | 'done' | 'failed' | 'expired'; progress: number; error: string | null; requestedBy: Person | null; createdAt: string; finishedAt: string | null;
  expiresAt: string; sizeBytes: number; manifestSha256: string | null; mine: boolean; pdfUrl: string | null; zipUrl: string | null;
}
export interface Preset { key: string; scopeType: ScopeType; contents: Content[]; language: string }
