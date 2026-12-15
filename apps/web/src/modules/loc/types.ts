/** M06 localization DTOs (backend: Epms.Modules.Loc). */
import type { JsonNode } from '@epms/editor';

export type Lang = 'en' | 'ar';
export type TranslationStatus = 'missing' | 'in_progress' | 'outdated' | 'current';
export type SyncState = 'untranslated' | 'current' | 'outdated' | 'ai_pending';
export type MasterChange = 'added' | 'modified' | 'removed';

export interface LanguageStatus {
  language: Lang; status: TranslationStatus; required: boolean; total: number; flagged: number; untranslated: number; aiPending: number; pct: number;
  translationId: string | null; markedCurrentAt: string | null;
}
export interface TranslationsOverview {
  documentId: string; code: string; versionId: string; versionLabel: string; versionStatus: string; masterLanguage: Lang; canEdit: boolean; locked: boolean;
  startable: Lang[]; languages: LanguageStatus[];
}
export interface GridCell {
  text: string; html: string; dir: 'ltr' | 'rtl'; lang: Lang;
  /** Inline rich text (marks, links, footnotes) of the cell (G-M06-2). */
  inline?: JsonNode[] | null;
}
export interface DiffToken { op: 'eq' | 'ins' | 'del'; text: string }
export interface GridRow {
  stableKey: string; number: string; heading: boolean; sectionKey: string | null; master: GridCell; translation: GridCell; state: SyncState;
  masterChange: MasterChange | null; masterDiffTokens: DiffToken[]; editedSinceFlag: boolean; resolution: string | null;
}
export interface TranslationGrid {
  translationId: string; documentId: string; code: string; versionId: string; versionLabel: string; versionStatus: string; masterLanguage: Lang; language: Lang;
  status: TranslationStatus; readOnly: boolean; locked: boolean; canEdit: boolean; etag: number; total: number; flagged: number; untranslated: number;
  aiPending: number; pct: number; rows: GridRow[];
}
export interface ReaderLanguage {
  lang: Lang; isFallback: boolean; isOutdated: boolean; notice: 'master_only' | 'translation_outdated' | null; masterLanguage: Lang; available: Lang[];
  outdatedKeys: string[];
}
