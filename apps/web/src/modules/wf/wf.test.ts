import { describe, expect, it } from 'vitest';
import { allNodes, byDue, daysUntil, errorsByNode, errorsFromProblem, findNode, insertNode, mentionedIds, needsComment, newNode, nextId, removeNode, ruleLabel, segments, selectorTags, slaInfo, trackerState, updateNode, editEscalation, MAX_ESCALATION_LEVELS } from './lib';
import type { TrackerStep, WfGraph } from './types';

const NAMES = { step: ['Step', 'خطوة'] as [string, string], parallel: ['Parallel', 'متوازي'] as [string, string], condition: ['Condition?', 'شرط؟'] as [string, string] };
const g: WfGraph = {
  nodes: [
    { id: 's1', kind: 'step', nameEn: 'Unit head', nameAr: 'رئيس الوحدة' },
    { id: 'p1', kind: 'parallel', nameEn: 'Legal and security', nameAr: 'القانونية والأمن', rule: 'all', branches: [
      { id: 's2', kind: 'step', nameEn: 'Legal', nameAr: 'القانونية' }, { id: 's3', kind: 'step', nameEn: 'Security', nameAr: 'الأمن' }] },
    { id: 'c1', kind: 'condition', nameEn: 'Restricted?', nameAr: 'مقيد؟', yes: [{ id: 's4', kind: 'step', nameEn: 'CISO', nameAr: 'رئيس الأمن' }], no: [] },
  ],
};

describe('SLA labels', () => {
  const now = new Date(2026, 11, 7, 10, 0, 0);
  it('counts whole days and tones by urgency', () => {
    expect(slaInfo(new Date(2026, 11, 10, 23, 59).toISOString(), now)).toEqual({ key: 'wf.sla.dueIn', n: 3, tone: 'muted', overdue: false });
    expect(slaInfo(new Date(2026, 11, 9, 23, 59).toISOString(), now).tone).toBe('warning');
    expect(slaInfo(new Date(2026, 11, 7, 23, 59).toISOString(), now).key).toBe('wf.sla.today');
    expect(slaInfo(new Date(2026, 11, 3, 23, 59).toISOString(), now)).toEqual({ key: 'wf.sla.overdue', n: 4, tone: 'danger', overdue: true });
    expect(slaInfo(null, now).key).toBe('wf.sla.none');
  });
  it('is overdue later the same day', () => {
    expect(daysUntil(new Date(2026, 11, 7, 9, 0).toISOString(), now)).toBeLessThan(0);
  });
  it('sorts past SLA first and undated last', () => {
    const rows = [{ id: 'a', dueAt: '2026-12-09T20:59:59Z' }, { id: 'b', dueAt: null }, { id: 'c', dueAt: '2026-12-02T20:59:59Z' }];
    expect(byDue(rows).map((r) => r.id)).toEqual(['c', 'a', 'b']);
  });
});

describe('decisions', () => {
  it('requires a comment to reject or return only', () => {
    expect(needsComment('reject')).toBe(true);
    expect(needsComment('return')).toBe(true);
    expect(needsComment('approve')).toBe(false);
    expect(needsComment('info')).toBe(false);
    expect(needsComment('')).toBe(false);
  });
});

describe('graph editing', () => {
  it('walks every node depth first', () => expect(allNodes(g.nodes).map((n) => n.id)).toEqual(['s1', 'p1', 's2', 's3', 'c1', 's4']));
  it('updates a nested node', () => expect(findNode(updateNode(g, 's3', { slaDays: 5 }), 's3')?.slaDays).toBe(5));
  it('removes a nested node', () => expect(findNode(removeNode(g, 's4'), 's4')).toBeNull());
  it('inserts into the top lane and into a condition lane', () => {
    const top = insertNode(g, { parentId: null, lane: 'nodes' }, 1, { id: 's9', kind: 'step', nameEn: 'x', nameAr: 'س' });
    expect(top.nodes.map((n) => n.id)).toEqual(['s1', 's9', 'p1', 'c1']);
    const no = insertNode(g, { parentId: 'c1', lane: 'no' }, 0, { id: 's8', kind: 'step', nameEn: 'x', nameAr: 'س' });
    expect(findNode(no, 'c1')?.no?.map((n) => n.id)).toEqual(['s8']);
  });
  it('makes unused ids', () => {
    expect(nextId(g, 'step')).toBe('s5');
    expect(nextId(g, 'parallel')).toBe('p2');
  });
  it('gives a new parallel block two branch steps with distinct ids', () => {
    const p = newNode(g, 'parallel', NAMES);
    expect(p.branches?.map((b) => b.id)).toEqual(['s5', 's6']);
    expect(p.rule).toBe('all');
  });
  it('groups validation errors by node', () => {
    expect(errorsByNode([{ nodeId: 's1', code: 'missing_assignee' }, { nodeId: null, code: 'no_steps' }, { nodeId: 's1', code: 'sla_invalid' }]))
      .toEqual({ s1: ['missing_assignee', 'sla_invalid'], _: ['no_steps'] });
    expect(errorsFromProblem({ p1: ['quorum_exceeds_branches'], _: ['no_steps'] })).toEqual([{ nodeId: 'p1', code: 'quorum_exceeds_branches' }, { nodeId: null, code: 'no_steps' }]);
  });
});

describe('labels', () => {
  it('describes completion rules', () => {
    expect(ruleLabel('all', null, 2)).toEqual({ key: 'wf.rule.all' });
    expect(ruleLabel('quorum', 2, 3)).toEqual({ key: 'wf.rule.quorumOf', n: 2, total: 3 });
    expect(ruleLabel(undefined, null, 1)).toEqual({ key: 'wf.rule.any' });
  });
  it('turns a selector into tags', () => {
    expect(selectorTags({ docTypes: ['POL'], changeClasses: ['major'], riskMin: 10, fastTrack: true })).toEqual([
      { key: 'wf.sel.type', value: 'POL' }, { key: 'ver.cc.major' }, { key: 'wf.sel.riskMin', value: '10' }, { key: 'wf.sel.fast' }]);
  });
  it('splits the inbox step progress', () => expect(segments(2, 4)).toEqual(['done', 'cur', 'todo', 'todo']));
  it('maps engine step status to the tracker', () => {
    const s = (status: string) => ({ status } as TrackerStep);
    expect([s('completed'), s('active'), s('paused'), s('returned'), s('pending')].map(trackerState)).toEqual(['done', 'cur', 'cur', 'rej', 'todo']);
  });
  it('finds mentioned people', () => {
    expect(mentionedIds('@Noura please check 3.6', [{ id: 'u3', names: ['Noura', 'Noura Al-Harbi'] }, { id: 'u4', names: ['Faisal'] }])).toEqual(['u3']);
  });
});

describe('escalation editing in the designer (G-M08-2)', () => {
  it('switches to a named chain, keeps levels in order and moves the task when "reassign" is on', () => {
    let e = editEscalation(null, { kind: 'type', type: 'chain' });
    e = editEscalation(e, { kind: 'addLevel', userId: 'u1' });
    e = editEscalation(e, { kind: 'addLevel', userId: 'u2' });
    e = editEscalation(e, { kind: 'reassign', on: true });
    expect(e).toEqual({ type: 'chain', roleId: null, chain: ['u1', 'u2'], reassign: true });
    expect(editEscalation(e, { kind: 'setLevel', index: 0, userId: 'u3' }).chain).toEqual(['u3', 'u2']);
    expect(editEscalation(e, { kind: 'removeLevel', index: 0 }).chain).toEqual(['u2']);
  });
  it('ignores a duplicate person and stops at the level limit; changing the type keeps the other settings', () => {
    let e = editEscalation(null, { kind: 'addLevel', userId: 'a' });
    e = editEscalation(e, { kind: 'addLevel', userId: 'a' });
    expect(e.chain).toEqual(['a']);
    for (const u of ['b', 'c', 'd', 'e', 'f']) e = editEscalation(e, { kind: 'addLevel', userId: u });
    expect(e.chain).toHaveLength(MAX_ESCALATION_LEVELS);
    const role = editEscalation({ ...e, reassign: true }, { kind: 'role', roleId: 'r1' });
    expect(role).toMatchObject({ type: 'role', roleId: 'r1', reassign: true });
  });
});

describe('submit dialog failure (FS-M08-1)', () => {
  it('shows the server title, or a generic sentence for an empty 500 or a network error, with the trace id', async () => {
    const { ApiError } = await import('@epms/api-client');
    const { submitFailure } = await import('./lib');
    expect(submitFailure(new ApiError(500, {}, 'abc'), 'generic')).toEqual({ message: 'generic', traceId: 'abc' });
    expect(submitFailure(new ApiError(409, { title: 'Already submitted.' }), 'generic')).toEqual({ message: 'Already submitted.' });
    expect(submitFailure(new TypeError('Failed to fetch'), 'generic')).toEqual({ message: 'generic' });
  });
});
