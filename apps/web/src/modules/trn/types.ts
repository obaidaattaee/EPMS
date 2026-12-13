/** M11 API shapes (/api/v1/trn). */
export type QuestionType = 'single' | 'multi' | 'tf';

export interface BuilderOption { id: string | null; textEn: string; textAr: string | null; isCorrect: boolean }
export interface BuilderQuestion {
  id: string | null; type: QuestionType; textEn: string; textAr: string | null; clauseKey: string | null; inBank: boolean;
  source: 'human' | 'ai'; aiModel: string | null; pending: boolean; acceptedAt: string | null; options: BuilderOption[];
}
export interface QuizSettings { passMark: number; attemptsAllowed: number | null; randomize: boolean; drawFromBank: boolean; drawCount: number | null }
export interface QuizBuilder {
  document: { id: string; code: string; title: string; ownerId: string };
  version: { id: string; label: string; status: string };
  editable: boolean; lockedReason: string | null; newerDraft: { versionId: string; label: string } | null;
  requiresArabic: boolean; canStats: boolean;
  quiz: (QuizSettings & { status: 'draft' | 'ready'; frozen: boolean; version: number; updatedAt: string }) | null;
  ready: boolean;
  errors: { settings: string[]; questions: Record<string, string[]> };
  questions: BuilderQuestion[];
  clauses: { key: string; number: string; text: string }[];
  copyFrom: { versionId: string; label: string | null; questions: number } | null;
}

export interface ServedQuestion { id: string; type: QuestionType; text: string; fallback: boolean; options: { id: string; text: string }[] }
export interface AttemptStart {
  attemptId: string; preview: boolean; language: 'en' | 'ar'; passMark: number; attemptsUsed: number; attemptsAllowed: number | null; attemptsLeft: number | null;
  document: { code: string; title: string }; version: string; questions: ServedQuestion[];
}
export interface AttemptResult {
  score: number; passed: boolean; passMark: number; attemptsLeft: number | null; final: boolean; preview: boolean;
  review: { questionId: string; correct: boolean; correctOptionIds: string[]; chosen: string[] }[] | null;
}

export interface QuizStats {
  document: { code: string; title: string }; version: string;
  attempts: number; people: number; passRate: number | null; averageScore: number | null; finalFailures: number; passMark: number;
  questions: { id: string; text: string; clauseKey: string | null; served: number; correctPct: number | null }[];
  mostMissed: string | null; canGrant: boolean;
  failures: { userId: string; name: string; orgUnit: string | null; attempts: number; lastScore: number | null; at: string }[];
}

export interface LearningView {
  versionId: string; language: 'en' | 'ar'; fallback: boolean;
  summary: { text: string; source: string; ai: boolean } | null;
  highlights: { items: string[]; source: string; ai: boolean } | null;
  faqs: { id: string; question: string; answer: string; promoted: boolean }[];
  training: { id: string; title: string; url: string; kind: string; requiredBeforeAck: boolean; completedAt: string | null }[];
}

export interface AidBlock { id: string; en: string; ar: string | null; source: string; aiModel: string | null; pending: boolean; acceptedAt: string | null }
export interface AidList { id: string; en: string[]; ar: string[]; source: string; aiModel: string | null; pending: boolean; acceptedAt: string | null }
export interface LmsLinkDto { id: string; titleEn: string; titleAr: string | null; url: string; kind: 'url' | 'lti13'; requiredBeforeAck: boolean }
export interface LearningEditor {
  versionId: string; version: string; requiresArabic: boolean;
  summary: AidBlock | null; summaryDraft: AidBlock | null; highlights: AidList | null; highlightsDraft: AidList | null;
  faqs: { id: string; qEn: string; qAr: string | null; aEn: string; aAr: string | null; source: string }[];
  links: LmsLinkDto[];
  limits: { summary: number; highlights: number; highlight: number; faqs: number };
}
