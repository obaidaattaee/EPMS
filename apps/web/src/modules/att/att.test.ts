import { describe, expect, it } from 'vitest';
import { mmss, pctColor, pctTone, STATUS_TONE } from './lib';
import { mergeProgress, type AttestationPanel } from './types';

describe('attestation helpers', () => {
  it('formats reading time as m:ss', () => {
    expect(mmss(0)).toBe('0:00');
    expect(mmss(70)).toBe('1:10');
    expect(mmss(180)).toBe('3:00');
    expect(mmss(59.9)).toBe('0:59');
  });

  it('colours completion by the 85 / 70 thresholds', () => {
    expect(pctTone(85)).toBe('success');
    expect(pctTone(84)).toBe('warning');
    expect(pctTone(70)).toBe('warning');
    expect(pctTone(69)).toBe('danger');
    expect(pctColor(90)).toBe('var(--success)');
    expect(pctColor(10)).toBe('var(--danger)');
  });

  it('has a chip tone for every status', () => {
    expect(Object.keys(STATUS_TONE).sort()).toEqual(['assigned', 'cancelled', 'completed', 'declined', 'in_progress', 'overdue']);
    expect(STATUS_TONE.overdue).toBe('red');
  });
});

describe('heartbeat merge', () => {
  const panel: AttestationPanel = {
    id: 'a1', status: 'assigned', versionLabel: 'v1.0', assignedAt: '', dueAt: '', daysLeft: 3, overdue: false,
    requirements: { scroll: true, minSeconds: 60, attachments: true, attachmentList: [{ id: 'f1', name: 'A.pdf', opened: false }, { id: 'f2', name: 'B.pdf', opened: false }] },
    progress: { scrollPct: 0, activeSeconds: 0, attachmentsOpened: 0, attachmentsTotal: 2 },
    quiz: { required: false, passed: false, score: null, passMark: 80, attemptsLeft: null, attemptsUsed: 0 },
    missing: ['scroll', 'time', 'attachments'], canAcknowledge: false,
    statements: [{ language: 'en', text: 'I confirm…', hash: 'h' }], completedAt: null, language: null, versionId: 'v1',
  };

  it('updates progress, status, gate and opened attachments, and keeps the rest', () => {
    const merged = mergeProgress(panel, {
      status: 'in_progress', progress: { scrollPct: 100, activeSeconds: 60, attachmentsOpened: 1, attachmentsTotal: 2 },
      missing: ['attachments'], canAcknowledge: false, attachmentsOpened: ['f2'],
    });
    expect(merged.status).toBe('in_progress');
    expect(merged.progress.scrollPct).toBe(100);
    expect(merged.missing).toEqual(['attachments']);
    expect(merged.requirements.attachmentList.map((x) => x.opened)).toEqual([false, true]);
    expect(merged.statements).toBe(panel.statements);
    expect(panel.requirements.attachmentList[1]?.opened).toBe(false); // the original is not mutated
  });
});
