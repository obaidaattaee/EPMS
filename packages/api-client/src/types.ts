// DTOs mirrored from the kernel OpenAPI (backend/src/Epms.Kernel/Api). Generated clients replace this in M20.
export interface TenantDto { id: string; slug: string; nameEn: string; nameAr: string; timeZone: string; defaultLanguage: string }
export interface MeDto {
  userId: string;
  displayName: string | null;
  roleLabels: string[];
  permissions: Record<string, string[]>;
  flags: Record<string, boolean>;
  tenant: TenantDto;
}
export interface DevIdentityDto { id: string; nameEn: string; nameAr: string; roles: string[] }
export type FileStatus = 'pending' | 'quarantined' | 'clean' | 'rejected';
