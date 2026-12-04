// DTOs mirrored from the kernel OpenAPI (backend/src/Epms.Kernel/Api). Generated clients replace this in M20.
export interface TenantDto { id: string; slug: string; nameEn: string; nameAr: string; timeZone: string; defaultLanguage: string }
export interface UnitDto { code: string; en: string; ar: string | null }
export interface RoleRefDto { id: string; key: string; nameEn: string; nameAr: string; templateKey: string | null; baseline: boolean }
export interface MeUserDto {
  id: string; nameEn: string; nameAr: string | null; email: string; jobTitleEn: string | null; jobTitleAr: string | null;
  unit: UnitDto | null; managerId: string | null; managerNameEn: string | null; managerNameAr: string | null;
  authSource: 'sso' | 'scim' | 'hr' | 'local'; mfaEnrolled: boolean; isExternal: boolean; managedByIdp: boolean;
}
export interface MePreferencesDto { preferredLanguage: 'en' | 'ar'; calendarPref: 'gregorian' | 'hijri' | 'both'; themePref: 'light' | 'dark' | 'system' }
/** GET /api/v1/me (M01). Keeps M00's fields and adds the directory user, roles, preferences and the CSRF token. */
export interface MeDto {
  userId: string;
  displayName: string | null;
  displayNameAr: string | null;
  roleLabels: string[];
  roles: RoleRefDto[];
  permissions: Record<string, string[]>;
  flags: Record<string, boolean>;
  tenant: TenantDto;
  user: MeUserDto | null;
  preferences: MePreferencesDto;
  authMethod: string | null;
  csrfToken: string | null;
  devAuth: boolean;
}
export interface DevIdentityDto { id: string; nameEn: string; nameAr: string; roles: string[] }
export type FileStatus = 'pending' | 'quarantined' | 'clean' | 'rejected';
