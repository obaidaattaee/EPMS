/** M07 notification DTOs (backend: Epms.Modules.Notifications/Application/Services.cs). */
export interface InboxItemDto {
  id: string; eventKey: string; category: string; titleEn: string; titleAr: string; icon: string; tone: string; deepLink: string; createdAt: string; read: boolean;
}
export interface InboxPageDto { items: InboxItemDto[]; nextCursor: string | null; unread: number; all: number; mentions: number }
export type InboxFilter = 'all' | 'unread' | 'mentions';

export interface PreferenceCellDto { channel: string; enabled: boolean; locked: boolean }
export interface PreferenceRowDto { category: string; mandatory: boolean; frequency: 'immediate' | 'digest'; channels: PreferenceCellDto[] }
export interface PreferenceMatrixDto { channels: string[]; rows: PreferenceRowDto[]; language: 'en' | 'ar' }
export interface PreferenceUpdate { category: string; frequency: string; channels: Record<string, boolean> }

export interface TemplateListItemDto {
  eventKey: string; category: string; mandatory: boolean; channels: string[]; languages: string[]; deliveryRate: number | null; sent30d: number;
}
export interface TemplateDetailDto {
  eventKey: string; channel: string; category: string; version: number; isDefault: boolean; subjectEn: string; subjectAr: string; bodyEn: string; bodyAr: string;
  placeholders: string[]; updatedAt: string | null; updatedByName: string | null;
}
export interface TemplateText { subjectEn: string; subjectAr: string; bodyEn: string; bodyAr: string }
export interface PreviewDto { lang: 'en' | 'ar'; dir: 'ltr' | 'rtl'; subject: string; html: string }

export type DeliveryStatus = 'queued' | 'sent' | 'delivered' | 'bounced' | 'failed' | 'suppressed';
export interface DeliveryRowDto {
  id: string; createdAt: string; eventKey: string; recipientName: string; recipientEmail: string; channel: string; language: string; status: DeliveryStatus;
  error: string | null; attempts: number;
}
export interface DeliveryLogDto { items: DeliveryRowDto[]; total: number; bounceRate7d: number; bounceAlert: boolean }

export interface DnsRecordDto { type: string; host: string; value: string }
export interface SenderDomainDto {
  domain: string | null; spfOk: boolean; dkimOk: boolean; verifiedAt: string | null; checkedAt: string | null; fromAddress: string; records: DnsRecordDto[];
}
