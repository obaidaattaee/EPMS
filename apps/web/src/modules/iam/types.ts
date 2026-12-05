// Mirrors of the Iam module DTOs (backend/src/Modules/Epms.Modules.Iam/Application).
import type { MeUserDto, RoleRefDto, UnitDto } from '@epms/api-client';

export type { MeUserDto, RoleRefDto, UnitDto };

export interface LoginProviderDto { alias: string; displayName: string; kind: string }
export interface LoginOptionsDto { slug: string; nameEn: string; nameAr: string; region: string; ssoConfigured: boolean; providers: LoginProviderDto[]; localAccounts: boolean }

export type UserStatus = 'invited' | 'active' | 'suspended' | 'deactivated';
export type AuthSource = 'sso' | 'scim' | 'hr' | 'local';

export interface UserDto {
  id: string; nameEn: string; nameAr: string | null; email: string; unit: UnitDto | null;
  jobTitleEn: string | null; jobTitleAr: string | null; managerId: string | null;
  status: UserStatus; authSource: AuthSource; employmentType: string; mfaEnrolled: boolean;
  lastActiveAt: string | null; createdAt: string; roles: RoleRefDto[]; managedByIdp: boolean; version: number;
}
export interface UserStatsDto { active: number; external: number; mfaCoveragePct: number; leavers30d: number; invited: number; suspended: number; total: number }
export interface InviteUserRequest { nameEn: string; nameAr?: string | null; email: string; orgUnitCode?: string | null; roles?: string[]; external?: boolean }
export interface UpdateUserRequest { nameEn?: string | null; nameAr?: string | null; email?: string | null; orgUnitCode?: string | null; roles?: string[] | null; status?: string | null }
export interface EffectiveSource { roleId: string; roleKey: string; nameEn: string; nameAr: string; scope: string }
export interface EffectivePermission { key: string; scopes: string[]; sources: EffectiveSource[] }

export interface RoleDto {
  id: string; key: string; nameEn: string; nameAr: string; descriptionEn: string | null; descriptionAr: string | null;
  templateKey: string | null; isTemplateBased: boolean; differsFromTemplate: boolean; clonedFrom: string | null;
  sortOrder: number; userCount: number; permissions: Record<string, string>; version: number;
}
export interface RoleTemplateDto { key: string; nameEn: string; nameAr: string; descriptionEn: string; descriptionAr: string; version: number; permissions: Record<string, string> }
export interface SaveRoleRequest { nameEn: string; nameAr: string; descriptionEn?: string | null; descriptionAr?: string | null; permissions?: Record<string, string> | null; cloneFrom?: string | null; cloneTemplate?: string | null }
export interface GrantDiff { permission: string; from: string | null; to: string | null }
export interface RoleChangePreview { usersAffected: number; changes: GrantDiff[] }

export interface CatalogueGroup { key: string; labelEn: string; labelAr: string }
export interface CataloguePermission { key: string; group: string; labelEn: string; labelAr: string; descriptionEn: string; descriptionAr: string; scopes: string[] }
export interface PermissionCatalogueDto { groups: CatalogueGroup[]; permissions: CataloguePermission[]; scopeLabels: Record<string, [string, string]> }

export interface SodPolicyDto { blockSelfApproval: boolean; changedBy: string | null; changedAt: string | null; reason: string | null; canEdit: boolean; version: number }
export interface SecurityPolicyDto {
  pwMinLength: number; pwHistory: number; lockoutAttempts: number; lockoutMinutes: number; mfaRequiredLocal: boolean;
  mfaRequiredExternal: boolean; blockReusedPasswords: boolean; notifyNewDevice: boolean; localAccountsEnabled: boolean;
  sessionTimeoutMin: number; maxConcurrentSessions: number; ipAllowlist: string[]; version: number; callerIp: string | null; callerIpAllowed: boolean;
}
export interface SaveSecurityPolicyRequest {
  pwMinLength: number; lockoutAttempts: number; mfaRequiredLocal: boolean; mfaRequiredExternal: boolean; blockReusedPasswords: boolean;
  notifyNewDevice: boolean; sessionTimeoutMin: number; maxConcurrentSessions: number; ipAllowlist: string; localAccountsEnabled: boolean;
}
export interface GroupRoleMapping { group: string; roleId: string }
export interface IdpDto { id: string; kind: 'saml' | 'oidc'; displayName: string; keycloakAlias: string; status: 'active' | 'disabled'; withScim: boolean; metadataUrl: string | null; certExpiresAt: string | null; users: number; groupRoleMappings: GroupRoleMapping[]; version: number }
export interface SaveIdpRequest { kind: string; displayName: string; metadataUrl?: string | null; metadataXml?: string | null; discoveryUrl?: string | null; clientId?: string | null; clientSecret?: string | null; withScim: boolean; groupRoleMappings?: GroupRoleMapping[]; keycloakAlias?: string | null }

export interface SessionDto { id: string; authMethod: string; deviceLabel: string | null; userAgent: string | null; ip: string | null; city: string | null; createdAt: string; lastSeenAt: string; current: boolean }
