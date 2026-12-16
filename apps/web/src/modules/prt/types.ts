/** Employee portal API shapes (/api/v1/prt, M12 §6). */
export type TaskType = 'attest' | 'approve' | 'review' | 'exc' | 'publish' | 'info_request' | 'case';
export type TaskStatus = 'open' | 'due_soon' | 'overdue' | 'paused';

export interface TaskItem {
  key: string; type: TaskType | string; objectId: string; code: string; titleEn: string | null; titleAr: string | null; subEn: string | null; subAr: string | null;
  due: string | null; status: TaskStatus; icon: string; tone: string; href: string; cta: string;
}
export interface TasksResult { items: TaskItem[]; tabs: { type: string; count: number }[]; partial: string[] }

export interface HeroStat { key: string; value: number; percent: boolean; href: string; tone: string }
export interface UserCampaign { campaignId: string; nameEn: string; nameAr: string | null; done: number; total: number; due: string | null; overdue: boolean }
export interface HomeResult {
  today: string; calendar: string; greeting: 'morning' | 'afternoon' | 'evening'; nameEn: string; nameAr: string | null; attention: number; overdue: number;
  stats: HeroStat[]; ring: { pct: number; done: number; total: number }; campaigns: UserCampaign[]; partial: string[];
}

export type AckStateKey = 'done' | 'todo' | 'overdue' | 'declined';
export interface AckState { documentId: string; state: AckStateKey; dueAt: string; completedAt: string | null }

export interface QuestionPerson { id: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string }
export type QuestionStatus = 'open' | 'answered' | 'closed';
export interface Question {
  id: string; documentId: string; documentCode: string; titleEn: string; titleAr: string | null; clauseKey: string | null; clauseNumber: string | null;
  body: string; language: 'en' | 'ar'; status: QuestionStatus; createdAt: string; asker: QuestionPerson | null; answer: string | null;
  answeredBy: QuestionPerson | null; answeredAt: string | null; promoted: boolean; canAnswer: boolean; canPromote: boolean; requiresArabic: boolean;
}
