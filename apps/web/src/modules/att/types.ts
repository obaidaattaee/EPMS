/** API shapes of /api/v1/att (M10 §6). */
export type AttStatus = 'assigned' | 'in_progress' | 'overdue' | 'completed' | 'declined' | 'cancelled';

/** A heartbeat's answer (POST /att/{id}/progress): merged into the panel. */
export interface ProgressResult {
  status: AttStatus; progress: AttestationPanel['progress']; missing: string[]; canAcknowledge: boolean; attachmentsOpened: string[];
}

/** Applies a heartbeat answer to the panel the page already has. */
export function mergeProgress(panel: AttestationPanel, r: ProgressResult): AttestationPanel {
  const opened = new Set(r.attachmentsOpened);
  return {
    ...panel, status: r.status, progress: r.progress, missing: r.missing, canAcknowledge: r.canAcknowledge,
    requirements: { ...panel.requirements, attachmentList: panel.requirements.attachmentList.map((x) => ({ ...x, opened: opened.has(x.id) })) },
  };
}

export interface AttestationPanel {
  id: string; status: AttStatus; versionLabel: string; assignedAt: string; dueAt: string; daysLeft: number; overdue: boolean;
  requirements: { scroll: boolean; minSeconds: number | null; attachments: boolean; attachmentList: { id: string; name: string; opened: boolean }[] };
  progress: { scrollPct: number; activeSeconds: number; attachmentsOpened: number; attachmentsTotal: number };
  quiz: { required: boolean; passed: boolean; score: number | null; passMark: number; attemptsLeft: number | null; attemptsUsed: number };
  missing: string[]; canAcknowledge: boolean;
  statements: { language: 'en' | 'ar'; text: string; hash: string }[];
  completedAt: string | null; language: string | null; versionId: string;
}

export interface MyItem {
  id: string; documentCode: string; titleEn: string | null; titleAr: string | null; versionLabel: string; status: AttStatus; assignedAt: string; dueAt: string;
  daysLeft: number; completedAt: string | null; language: string | null; quizScore: number | null; offline: boolean; campaignId: string | null; late: boolean;
}
export interface MySummary { completed: number; pending: number; overdue: number; completionPct: number; perMonth: { month: string; count: number }[] }

export interface CampaignStack { acknowledged: number; readFully: number; opened: number; total: number }
export interface CampaignCard {
  id: string; nameEn: string; nameAr: string | null; status: 'active' | 'completed' | 'cancelled'; kind: 'fixed' | 'rolling'; documents: number; people: number;
  startsOn: string; dueOn: string | null; rollingDays: number | null; pct: number; stack: CampaignStack; overdue: number;
}
export interface CampaignList {
  kpis: { active: number; acknowledgedActive: number; acknowledgedTrend: number; sparkline: number[]; averagePct: number; overduePeople: number; overdueTrend: number };
  items: CampaignCard[]; canManage: boolean;
}
export interface CampaignDetail {
  campaign: CampaignCard;
  documents: { id: string; code: string; titleEn: string | null; titleAr: string | null }[];
  funnel: { assigned: number; opened: number; readFully: number; acknowledged: number };
  biggestDrop: 'opened' | 'read' | 'ack' | null;
  daily: { day: string; count: number; cumulativePct: number }[];
  byDepartment: { unitCode: string | null; nameEn: string; nameAr: string; completed: number; inProgress: number; overdue: number; pct: number }[];
  nonCompleters: { userId: string; nameEn: string; nameAr: string | null; initials: string; avatarColor: string; unitEn: string | null; unitAr: string | null; done: number; total: number; status: AttStatus }[];
  nonCompletersTotal: number; canManage: boolean;
}

export interface TeamMember {
  id: string; nameEn: string; nameAr: string | null; jobTitleEn: string | null; jobTitleAr: string | null; initials: string; avatarColor: string;
  progressPct: number; open: number; overdue: number; lastActive: string | null;
}
export interface TeamView {
  kpis: { people: number; averagePct: number; fullyCompliant: number; overdue: number; dueThisWeek: number; overdueTrend: number };
  members: TeamMember[]; total: number;
  byDocument: { code: string; titleEn: string | null; titleAr: string | null; pct: number; completed: number; total: number }[];
}

export interface EligibleDocument { id: string; code: string; titleEn: string | null; titleAr: string | null; typeCode: string; classification: string }
export interface DisciplinarySetting { typeCode: string; enabled: boolean; thresholdDays: number; channel: 'notification' | 'webhook' | 'hr_integration'; webhookUrl: string | null; hasSecret: boolean; version: number }
