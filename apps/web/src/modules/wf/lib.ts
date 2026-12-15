import type { Decision, EscalationSpec, GraphError, NodeKind, Rule, Selector, TrackerStep, WfGraph, WfNode } from './types';

/** Query keys of the workflow module (invalidated together after a decision). */
export const WF_KEY = ['wf'] as const;

/** Decisions that need a comment (WF-03; the API also returns 422 comment_required). */
export const needsComment = (d: Decision | '' | null | undefined) => d === 'reject' || d === 'return';

/** Whole calendar days from `now` to the due moment (negative = overdue). Same-day due is 0. */
export function daysUntil(dueAt: string, now: Date = new Date()): number {
  const due = new Date(dueAt);
  const a = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate());
  const b = Date.UTC(due.getFullYear(), due.getMonth(), due.getDate());
  if (due.getTime() < now.getTime() && b === a) return -0.5; // past the end of the day, still today in local time
  return Math.round((b - a) / 86_400_000);
}

export type SlaTone = 'danger' | 'warning' | 'success' | 'muted';

/** SLA label key + params and tone: past due (red), within 2 days (amber), otherwise neutral. */
export function slaInfo(dueAt: string | null, now: Date = new Date()): { key: string; n: number; tone: SlaTone; overdue: boolean } {
  if (!dueAt) return { key: 'wf.sla.none', n: 0, tone: 'muted', overdue: false };
  const d = daysUntil(dueAt, now);
  if (d < 0) return { key: 'wf.sla.overdue', n: Math.max(1, Math.ceil(-d)), tone: 'danger', overdue: true };
  if (d === 0) return { key: 'wf.sla.today', n: 0, tone: 'warning', overdue: false };
  return { key: 'wf.sla.dueIn', n: d, tone: d <= 2 ? 'warning' : 'muted', overdue: false };
}

/** Inbox order: past SLA first, then by due date (no due date last). */
export function byDue<T extends { dueAt: string | null }>(rows: readonly T[]): T[] {
  return [...rows].sort((a, b) => (a.dueAt ? new Date(a.dueAt).getTime() : Infinity) - (b.dueAt ? new Date(b.dueAt).getTime() : Infinity));
}

/** Glyph kinds as the list API sends them. */
export const GLYPH_KIND: Record<'s' | 'p' | 'c', NodeKind> = { s: 'step', p: 'parallel', c: 'condition' };

/** i18n key + params for a completion rule ("All must approve", "Any one approves", "Quorum · 2 of 3"). */
export function ruleLabel(rule: Rule | undefined, quorumN: number | null | undefined, total: number): { key: string; n?: number; total?: number } {
  if (rule === 'all') return { key: 'wf.rule.all' };
  if (rule === 'quorum') return { key: 'wf.rule.quorumOf', n: quorumN ?? 1, total };
  return { key: 'wf.rule.any' };
}

/** "Applies to" tags of a selector, as i18n keys with an optional value. */
export function selectorTags(s: Selector): { key: string; value?: string }[] {
  const tags: { key: string; value?: string }[] = [];
  for (const c of s.docTypes ?? []) tags.push({ key: 'wf.sel.type', value: c });
  for (const c of s.changeClasses ?? []) tags.push({ key: `ver.cc.${c}` });
  for (const c of s.classifications ?? []) tags.push({ key: `lib.cls.${c}` });
  for (const r of s.riskRatings ?? []) tags.push({ key: 'wf.sel.riskRating', value: r });
  if (s.riskMin != null) tags.push({ key: 'wf.sel.riskMin', value: String(s.riskMin) });
  if (s.riskMax != null) tags.push({ key: 'wf.sel.riskMax', value: String(s.riskMax) });
  if (s.fastTrack) tags.push({ key: 'wf.sel.fast' });
  return tags;
}

// ── Structured graph editing (designer) ─────────────────────────────────────────────────────────────────────────

/** Where a node list lives: the top lane, a parallel block's branches, or a condition's Yes / No lane. */
export interface Lane { parentId: string | null; lane: 'nodes' | 'branches' | 'yes' | 'no' }

const laneOf = (n: WfNode, lane: Lane['lane']): WfNode[] | null | undefined => (lane === 'branches' ? n.branches : lane === 'yes' ? n.yes : lane === 'no' ? n.no : undefined);

/** Every node, depth first (same order as the API's validation). */
export function allNodes(nodes: readonly WfNode[]): WfNode[] {
  return nodes.flatMap((n) => [n, ...allNodes(n.branches ?? []), ...allNodes(n.yes ?? []), ...allNodes(n.no ?? [])]);
}

export const findNode = (g: WfGraph, id: string) => allNodes(g.nodes).find((n) => n.id === id) ?? null;

function mapLists(nodes: readonly WfNode[], fn: (list: readonly WfNode[], lane: Lane) => WfNode[], parent: Lane = { parentId: null, lane: 'nodes' }): WfNode[] {
  return fn(nodes, parent).map((n) => ({
    ...n,
    ...(n.branches ? { branches: mapLists(n.branches, fn, { parentId: n.id, lane: 'branches' }) } : {}),
    ...(n.yes ? { yes: mapLists(n.yes, fn, { parentId: n.id, lane: 'yes' }) } : {}),
    ...(n.no ? { no: mapLists(n.no, fn, { parentId: n.id, lane: 'no' }) } : {}),
  }));
}

const sameLane = (a: Lane, b: Lane) => a.parentId === b.parentId && a.lane === b.lane;

export function updateNode(g: WfGraph, id: string, patch: Partial<WfNode>): WfGraph {
  return { nodes: mapLists(g.nodes, (list) => list.map((n) => (n.id === id ? { ...n, ...patch } : n))) };
}

export function removeNode(g: WfGraph, id: string): WfGraph {
  return { nodes: mapLists(g.nodes, (list) => list.filter((n) => n.id !== id)) };
}

export function insertNode(g: WfGraph, lane: Lane, index: number, node: WfNode): WfGraph {
  return {
    nodes: mapLists(g.nodes, (list, l) => {
      if (!sameLane(l, lane)) return [...list];
      const copy = [...list];
      copy.splice(Math.max(0, Math.min(index, copy.length)), 0, node);
      return copy;
    }),
  };
}

/** The list a lane points at (for "add at the end"). */
export function laneNodes(g: WfGraph, lane: Lane): readonly WfNode[] {
  if (lane.parentId === null) return g.nodes;
  const p = findNode(g, lane.parentId);
  return (p && laneOf(p, lane.lane)) ?? [];
}

/** A fresh id not used in the graph ("s4", "p2", "c1"). */
export function nextId(g: WfGraph, kind: NodeKind): string {
  const prefix = kind === 'parallel' ? 'p' : kind === 'condition' ? 'c' : 's';
  const used = new Set(allNodes(g.nodes).map((n) => n.id));
  let i = 1;
  while (used.has(`${prefix}${i}`)) i++;
  return `${prefix}${i}`;
}

/** New node of a kind with sensible defaults; parallel blocks get two branch steps. */
export function newNode(g: WfGraph, kind: NodeKind, names: { step: [string, string]; parallel: [string, string]; condition: [string, string] }): WfNode {
  const id = nextId(g, kind);
  if (kind === 'step') return { id, kind, nameEn: names.step[0], nameAr: names.step[1], assignee: { type: 'head', unit: 'document' }, slaDays: 3, escalateAfterDays: 2, rule: 'any' };
  if (kind === 'parallel') {
    const a = nextId(g, 'step');
    const b = nextId({ nodes: [...g.nodes, { id: a, kind: 'step', nameEn: '', nameAr: '' }] }, 'step');
    const branch = (bid: string): WfNode => ({ id: bid, kind: 'step', nameEn: names.step[0], nameAr: names.step[1], assignee: { type: 'head', unit: 'document' }, slaDays: 3, escalateAfterDays: 2, rule: 'any' });
    return { id, kind, nameEn: names.parallel[0], nameAr: names.parallel[1], rule: 'all', branches: [branch(a), branch(b)] };
  }
  return { id, kind, nameEn: names.condition[0], nameAr: names.condition[1], condition: { field: 'classification', op: 'eq', value: 'restricted' }, yes: [], no: [] };
}

/** Validation errors grouped by node id ("_" for graph-level errors). */
export function errorsByNode(errors: readonly GraphError[]): Record<string, string[]> {
  const out: Record<string, string[]> = {};
  for (const e of errors) (out[e.nodeId ?? '_'] ??= []).push(e.code);
  return out;
}

/** Same shape from a 422 graph_invalid problem's `errors` (already keyed by node id). */
export function errorsFromProblem(errors: Record<string, string[]> | undefined): GraphError[] {
  return Object.entries(errors ?? {}).flatMap(([nodeId, codes]) => codes.map((code) => ({ nodeId: nodeId === '_' ? null : nodeId, code })));
}

// ── Tracker ───────────────────────────────────────────────────────────────────────────────────────────────────

export type TrackerState = 'done' | 'cur' | 'rej' | 'todo';

/** Tracker state of an engine step run (conditions and skipped steps are hidden by the caller). */
export function trackerState(s: TrackerStep): TrackerState {
  if (s.status === 'completed') return 'done';
  if (s.status === 'rejected' || s.status === 'returned' || s.status === 'cancelled') return 'rej';
  if (s.status === 'active' || s.status === 'paused') return 'cur';
  return 'todo';
}

/** Step progress segments for the inbox ("done", "cur", "todo" per step). */
export function segments(stepNo: number, stepCount: number): ('done' | 'cur' | 'todo')[] {
  return Array.from({ length: Math.max(stepCount, 1) }, (_, i) => (i + 1 < stepNo ? 'done' : i + 1 === stepNo ? 'cur' : 'todo'));
}

/** "@Name" tokens typed in a comment → ids of the matching people (first name or full name, case-insensitive). */
export function mentionedIds(body: string, people: readonly { id: string; names: readonly string[] }[]): string[] {
  const lower = body.toLowerCase();
  return people.filter((p) => p.names.some((n) => n && lower.includes(`@${n.toLowerCase()}`))).map((p) => p.id);
}

/** Escalation edits in the designer (G-M08-2): the target type, a named chain (one person per level, at most 5) and "reassign on escalation". */
export type EscalationEdit =
  | { kind: 'type'; type: EscalationSpec['type'] } | { kind: 'role'; roleId: string | null }
  | { kind: 'addLevel'; userId: string } | { kind: 'setLevel'; index: number; userId: string } | { kind: 'removeLevel'; index: number }
  | { kind: 'reassign'; on: boolean };

export const MAX_ESCALATION_LEVELS = 5;

export function editEscalation(current: EscalationSpec | null | undefined, e: EscalationEdit): EscalationSpec {
  const base: EscalationSpec = { type: 'line_manager', roleId: null, chain: null, reassign: false, ...current };
  const chain = base.chain ?? [];
  switch (e.kind) {
    case 'type': return { ...base, type: e.type };
    case 'role': return { ...base, type: 'role', roleId: e.roleId };
    case 'addLevel': return chain.length >= MAX_ESCALATION_LEVELS || chain.includes(e.userId) ? base : { ...base, type: 'chain', chain: [...chain, e.userId] };
    case 'setLevel': return { ...base, chain: chain.map((x, i) => (i === e.index ? e.userId : x)) };
    case 'removeLevel': return { ...base, chain: chain.filter((_, i) => i !== e.index) };
    case 'reassign': return { ...base, reassign: e.on };
  }
}

/**
 * What the submit dialog shows when the submission fails for a reason other than blockers (FS-M08-1): the server's problem title
 * when it sent one, otherwise a generic sentence (proxy 500 with no body, network error), plus the trace id when known.
 */
export function submitFailure(err: unknown, generic: string): { message: string; traceId?: string } {
  const e = err as { name?: string; message?: string; traceId?: string } | null;
  const isApi = e?.name === 'ApiError';
  const message = isApi && e?.message && !e.message.startsWith('HTTP ') ? e.message : generic;
  return isApi && e?.traceId ? { message, traceId: e.traceId } : { message };
}
