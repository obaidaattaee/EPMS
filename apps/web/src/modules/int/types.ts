/** Integrations & public API (M20) DTOs: `/api/v1/int/*`. */

export type ConnectorKind =
  | 'teams' | 'slack' | 'sharepoint' | 'gdrive' | 'servicenow' | 'jira' | 'lms_lti' | 'docusign' | 'siem_syslog' | 'siem_webhook' | 'bi_feed' | 'grc';
export type ConnectorStatus = 'not_connected' | 'connected' | 'error' | 'disabled';

export interface ConnectorDto {
  kind: ConnectorKind; status: ConnectorStatus; config: Record<string, unknown>; secretsSet: string[]; secretFields: string[];
  lastOkAt: string | null; lastError: string | null; inPlan: boolean; availableInDeployment: boolean; updatedAt: string | null;
}
export interface TestResult { ok: boolean; code: string | null; message: string | null }
export interface ConnectorTestDto extends TestResult { connector: ConnectorDto }

export interface ApiScopeDto { key: string; resource: string; access: 'read' | 'write' }
export interface PersonRef { id: string; name: string }
export interface ApiClientDto {
  id: string; name: string; clientId: string; secretLast4: string; scopes: string[]; createdAt: string; createdBy: PersonRef | null;
  rotatedAt: string | null; revokedAt: string | null; lastUsedAt: string | null; calls30d: number;
}
export interface ApiClientSecretDto { client: ApiClientDto; secret: string }

export interface WebhookDto {
  id: string; url: string; events: string[]; active: boolean; createdAt: string; delivered14d: number; failed14d: number;
  successRate: number | null; lastDeliveryAt: string | null;
}
export interface WebhookListDto { items: WebhookDto[]; catalogue: string[] }
export interface WebhookSecretDto { webhook: WebhookDto; secret: string }
export type DeliveryStatus = 'pending' | 'delivered' | 'failed' | 'dead';
export interface DeliveryDto {
  id: string; eventId: string; eventType: string; attempt: number; status: DeliveryStatus; httpStatus: number | null; latencyMs: number | null;
  createdAt: string; deliveredAt: string | null; nextAttemptAt: string | null; lastError: string | null;
}
export interface WebhookStatsDto { days: { date: string; delivered: number; failed: number }[] }

export type HrSourceKind = 'sftp_csv' | 'api' | 'scim';
export interface HrSourceDto {
  id: string; kind: HrSourceKind; vendor: string; scheduleCron: string | null; mapping: Record<string, string>; config: Record<string, unknown>;
  secretsSet: string[]; enabled: boolean; safetyThresholdPct: number;
}
export interface HrSourceTestDto extends TestResult { preview: { columns: string[]; rows: string[][] } | null }
export type HrRunStatus = 'running' | 'success' | 'partial' | 'failed' | 'awaiting_confirmation';
export interface HrRunDto {
  id: string; trigger: 'schedule' | 'manual' | 'upload'; startedAt: string; finishedAt: string | null; status: HrRunStatus;
  records: number; joiners: number; movers: number; leavers: number; warnings: number; errors: number; sourceLabel: string | null;
}
export type HrEvent = 'join' | 'move' | 'leave' | 'update' | 'noop';
export type HrItemStatus = 'success' | 'failed' | 'overridden' | 'skipped';
export interface HrItemDto {
  id: string; runId: string; at: string; employeeNo: string; name: string; user: PersonRef | null; event: HrEvent;
  diff: Record<string, { from: string | null; to: string | null }>; effectKey: string | null; effectParams: Record<string, string | number>;
  status: HrItemStatus; errorCode: string | null; overrideBy: PersonRef | null; overrideAt: string | null;
}
export interface HrWeeklyDto { weeks: { weekStart: string; joiners: number; movers: number; leavers: number }[] }

export interface ScimTokenDto { id: string; name: string; last4: string; createdAt: string; expiresAt: string | null; revokedAt: string | null; lastUsedAt: string | null; allowAdoption?: boolean }
export interface ScimTokenListDto { baseUrl: string; lastCallAt: string | null; items: ScimTokenDto[] }

export type DirectoryKind = 'ldap' | 'entra' | 'okta' | 'google';
export type RunStatus = 'running' | 'success' | 'partial' | 'failed';
export interface DirRunDto {
  id: string; trigger: string; dryRun: boolean; startedAt: string; finishedAt: string | null; status: RunStatus;
  created: number; updated: number; deactivated: number; errors: number;
}
export interface DirectoryRules {
  groupRoles: { group: string; roleKey: string }[]; groupGroups: { group: string; groupName: string }[];
  defaultRoleKey: string | null; deactivateOnRemoval: boolean; scopeFilter: string | null;
}
export interface DirectorySchedule { mode: 'manual' | 'hourly' | 'daily'; at: string | null }
export interface DirectoryDto {
  id: string; kind: DirectoryKind; name: string; status: ConnectorStatus; config: Record<string, unknown>; secretsSet: string[];
  mapping: Record<string, string>; rules: DirectoryRules; schedule: DirectorySchedule; federation: boolean; lastSyncAt: string | null; lastRun: DirRunDto | null;
}
export interface DirectoryListDto { items: DirectoryDto[]; kinds: { kind: DirectoryKind; availableInDeployment: boolean }[] }
export interface DirectoryTestDto extends TestResult { sampleUsers: number | null }
export interface ProxyDto { proxyUrl: string | null; allowList: string[]; noProxy: string[]; airGapped: boolean }
