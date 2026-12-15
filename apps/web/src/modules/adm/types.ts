/** M02 organization & configuration DTOs (backend: Epms.Modules.Adm). */

export interface OrgStatsDto { activeUsers: number; units: number; locations: number; jobTitles: number; groups: number; lastHrSync: string | null }
export interface OrgUnitDto {
  id: string; code: string; nameEn: string; nameAr: string; parentId: string | null; parentCode: string | null; headUserId: string | null;
  headNameEn: string | null; headNameAr: string | null; headVacant: boolean; people: number; source: string; active: boolean; sort: number; version: number;
}
export interface OrgPersonDto { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string; jobTitleEn: string | null; jobTitleAr: string | null }
export interface OrgUnitDetailDto { unit: OrgUnitDto; head: OrgPersonDto | null; people: number; members: OrgPersonDto[]; children: number; documents: number }
export interface SaveOrgUnitRequest { code: string; nameEn: string; nameAr: string; parentId: string | null; headUserId: string | null; sort?: number | null }
export interface LocationDto { id: string; nameEn: string; nameAr: string; city: string | null; country: string | null; timeZone: string | null; people: number; source: string; active: boolean; version: number }
export interface JobTitleDto { id: string; nameEn: string; nameAr: string; people: number; source: string; active: boolean; version: number }
export interface GroupRule { orgUnitCodes: string[] | null; locationIds: string[] | null; jobTitles: string[] | null; employmentTypes: string[] | null }
export interface GroupDto { id: string; nameEn: string; nameAr: string; kind: 'static' | 'dynamic'; rule: GroupRule | null; members: number; source: string; active: boolean; version: number }
export interface GroupDetailDto { group: GroupDto; members: OrgPersonDto[] }

export interface DocumentTypeDto {
  code: string; nameEn: string; nameAr: string; icon: string; idPattern: string; parentTypeCodes: string[];
  contentTemplateId: string | null; workflowTemplateId: string | null; workflowTemplateMinorId: string | null; reviewMonths: number; retentionYears: number;
  publishRule: string; priorVersionsVisible: boolean; hrDisciplinaryLink: boolean; attestationDefault: boolean; metadataFieldKeys: string[];
  active: boolean; inUse: number; version: number;
}
export type SaveDocumentTypeRequest = Omit<DocumentTypeDto, 'active' | 'inUse' | 'version'>;
export interface PreviewIdDto { code: string; pattern: string }
export interface TemplateOption { id: string; nameEn: string; nameAr: string }
export interface TemplateOptionsDto { workflow: TemplateOption[]; content: TemplateOption[] }

export interface MetadataOption { value: string; en: string; ar: string }
export interface MetadataFieldDto {
  id: string; key: string; labelEn: string; labelAr: string; helpEn: string | null; helpAr: string | null; type: string;
  options: MetadataOption[]; required: boolean; appliesToTypeCodes: string[]; sort: number; active: boolean; inUse: number; version: number;
}
export interface SaveMetadataFieldRequest {
  key: string | null; labelEn: string; labelAr: string; helpEn: string | null; helpAr: string | null; type: string;
  options: MetadataOption[] | null; required: boolean; appliesToTypeCodes: string[] | null; sort?: number | null;
}
export interface CategoryDto { id: string; key: string; nameEn: string; nameAr: string; icon: string; tone: string; sort: number; active: boolean; documents: number; version: number }
export interface TagDto { id: string; value: string }
export interface ClassificationDto {
  key: string; labelEn: string; labelAr: string; descriptionEn: string; descriptionAr: string; publicUrlAllowed: boolean;
  watermark: boolean; readLogged: boolean; noEmailContent: boolean; explicitAssignment: boolean; lockedFlags: string[]; documents: number; version: number;
}

export interface HolidayDto { id: string; nameEn: string; nameAr: string; from: string; to: string; recurringHijri: boolean; year: number; projected: boolean }
export interface CalendarDto { timeZone: string; workingDays: number[]; display: 'gregorian' | 'hijri' | 'both'; holidays: HolidayDto[]; year: number; version: number }
export interface ComputeDto { date: string; workingDay: boolean; textEn: string; textAr: string }
export interface ReminderStep { offsetDays: number; anchor: string; action: 'remind' | 'escalate' | 'flag'; target: string }
export interface ReminderPolicyDto { kind: string; steps: ReminderStep[]; repeatEveryDays: number | null; defaultDueDays: number | null; countWorkingDays: boolean; maxMonths: number | null; version: number }
export interface ScheduledStepDto { date: string; step: ReminderStep; repeat: boolean }

export interface BrandingDto {
  logoFileId: string | null; logoUrl: string | null; logoStatus: string | null; primaryColor: string; primaryColorDark: string; fontLatin: string; fontArabic: string;
  watermarkTextEn: string | null; watermarkTextAr: string | null; exportFooterEn: string | null; exportFooterAr: string | null; version: number;
  palette: string[]; latinFonts: string[]; arabicFonts: string[]; subdomain: string;
  /** External-portal override (G-M09-2); null = same as the tenant branding. */
  externalLogoFileId?: string | null; externalLogoUrl?: string | null; externalLogoStatus?: string | null; externalPrimaryColor?: string | null; externalPrimaryColorDark?: string | null;
}

export interface ConfigVersionDto {
  id: string; area: string; objectKey: string; versionNo: number; summaryEn: string; summaryAr: string; changedBy: string | null;
  changedByName: string | null; changedAt: string; restorable: boolean; rollbackOf: string | null; hasPrevious: boolean;
}
export interface DiffLineDto { op: ' ' | '+' | '-' | string; text: string }
export interface ConfigDiffDto { version: ConfigVersionDto; against: ConfigVersionDto | null; lines: DiffLineDto[] }
export interface RollbackPreviewDto { version: ConfigVersionDto; target: ConfigVersionDto; lines: DiffLineDto[] }

export interface ImportField { key: string; labelEn: string; labelAr: string; required: boolean }
export interface ImporterInfo { key: string; labelEn: string; labelAr: string; fields: ImportField[] }
export interface ImportCounts { create: number; update: number; unchanged: number; error: number; facts?: Record<string, string> | null; warning?: number }
export interface ImportJob {
  id: string; importerKey: string; status: string; mapping: Record<string, string | null> | null; counts: ImportCounts | null; committedRows: number;
  startedBy: string | null; startedAt: string; finishedAt: string | null; columns: string[];
}
export interface RowError { rowNo: number; column: string | null; code: string; message: string; level?: 'error' | 'warning' }
