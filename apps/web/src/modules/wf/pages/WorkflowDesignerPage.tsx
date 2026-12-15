import { Fragment, useMemo, useState, type KeyboardEvent } from 'react';
import { Link, useParams } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, ArrowLeft, ArrowUpCircle, Flag, GitFork, Play, Plus, Save, Settings2, Split, Timer, Trash2, Upload, CircleDot, ShieldCheck, User, UserRoundCheck, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Callout, Card, Checkbox, Chip, Field, IconButton, Input, Modal, PillTabs, Popover, ScreenState, Select, Skeleton, Switch, Tabs, Tag, cn, toast } from '@epms/ui';
import { useBilingual, useApiErrorToast } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { PeoplePicker } from '../../authoring/components';
import {
  MAX_ESCALATION_LEVELS, WF_KEY, allNodes, editEscalation, errorsByNode, errorsFromProblem, findNode, insertNode, newNode, removeNode, ruleLabel, selectorTags, updateNode,
  type EscalationEdit, type Lane,
} from '../lib';
import type { AssigneeSpec, DesignerOptions, GraphError, NodeKind, Rule, Selector, SimulationResult, TemplateDraft, WfGraph, WfNode } from '../types';

interface Editable {
  nameEn: string; nameAr: string; priority: number; graph: WfGraph; selector: Selector; restartFrom: 'first' | 'returning_step'; fastTrack: boolean; fastTrackExec: WfNode | null;
}
const editable = (d: TemplateDraft): Editable => ({
  nameEn: d.nameEn, nameAr: d.nameAr, priority: d.priority, graph: d.graph, selector: d.selector, restartFrom: d.restartFrom, fastTrack: d.fastTrack, fastTrackExec: d.fastTrackExec,
});

const BUILT_IN_FIELDS = ['classification', 'change_class', 'doc_type', 'risk_rating', 'risk', 'department'];
const OPS = ['eq', 'neq', 'in', 'gte', 'lte'];
const CLASSIFICATIONS = ['public', 'internal', 'confidential', 'restricted'];
const CHANGE_CLASSES = ['major', 'minor', 'editorial'];

/** Workflow designer (M08 §7.2): structured canvas (lanes top to bottom, mirrored in RTL), inspector, template settings, simulate and publish. */
export function WorkflowDesignerPage() {
  const { id } = useParams({ from: '/workflows/$id' });
  const { t } = useTranslation();
  const draft = useApiQuery<TemplateDraft>([...WF_KEY, 'draft', id], `/wf/templates/${id}/draft`, { retry: (n, e) => e.status !== 404 && e.status !== 403 && n < 2 });
  const options = useApiQuery<DesignerOptions>([...WF_KEY, 'options'], '/wf/designer-options');
  if (draft.isPending || options.isPending) return <div className="page !max-w-none"><Card className="p-4"><Skeleton className="h-6 w-1/3" /></Card><Card className="mt-4 p-6"><Skeleton className="h-[500px] w-full" /></Card></div>;
  const err = draft.error ?? options.error;
  if (err) return <div className="page"><Card><ScreenState kind={err.status === 404 ? 'notFound' : err.status === 403 ? 'forbidden' : 'error'} traceId={err.traceId} onRetry={() => { void draft.refetch(); void options.refetch(); }} /></Card></div>;
  return <Designer key={draft.data!.updatedAt} draft={draft.data!} options={options.data!} title={t('nav.workflows')} />;
}

function Designer({ draft, options, title }: { draft: TemplateDraft; options: DesignerOptions; title: string }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [d, setD] = useState<Editable>(() => editable(draft));
  const [dirty, setDirty] = useState(false);
  const [sel, setSel] = useState<string | null>(draft.graph.nodes[0]?.id ?? null);
  const [tab, setTab] = useState<'step' | 'template' | 'simulate'>('step');
  const [errors, setErrors] = useState<GraphError[]>([]);
  const [busy, setBusy] = useState<'save' | 'publish' | null>(null);
  const [confirmPublish, setConfirmPublish] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState<string | null>(null);
  const [userLabels, setUserLabels] = useState<Record<string, string>>({});
  const byNode = useMemo(() => errorsByNode(errors), [errors]);
  // Saved in this session (the loaded draft's draftDirty is not refetched until publish remounts the designer).
  const [saved, setSaved] = useState(false);
  const unpublished = draft.draftDirty || dirty || saved || draft.currentVersion === 0;
  const change = (next: Partial<Editable>) => { setD((x) => ({ ...x, ...next })); setDirty(true); };
  const setGraph = (graph: WfGraph) => change({ graph });
  const names = { step: [t('wf.d.newStep'), t('wf.d.newStepAr')] as [string, string], parallel: [t('wf.d.newParallel'), t('wf.d.newParallelAr')] as [string, string], condition: [t('wf.d.newCondition'), t('wf.d.newConditionAr')] as [string, string] };

  const add = (lane: Lane, index: number, kind: NodeKind) => {
    const node = newNode(d.graph, kind, names);
    setGraph(insertNode(d.graph, lane, index, node));
    setSel(node.id);
    setTab('step');
  };
  const remove = (id: string) => { setGraph(removeNode(d.graph, id)); if (sel === id) setSel(null); setConfirmDelete(null); };

  const save = async (quiet = false) => {
    setBusy('save');
    try {
      await api.put(`/wf/templates/${draft.id}/draft`, { ...d });
      setDirty(false);
      setSaved(true);
      if (!quiet) toast.success(t('wf.d.saved'));
      await qc.invalidateQueries({ queryKey: [...WF_KEY, 'templates'] });
      const v = await api.post<{ errors: GraphError[] }>('/wf/templates/validate', { graph: d.graph, fastTrackExec: d.fastTrackExec });
      setErrors(v.errors);
      return true;
    } catch (e) { onError(e); return false; } finally { setBusy(null); }
  };

  const publish = async () => {
    setConfirmPublish(false);
    if (dirty && !(await save(true))) return;
    setBusy('publish');
    try {
      const after = await api.post<TemplateDraft>(`/wf/templates/${draft.id}/publish`);
      setErrors([]);
      toast.success(t('wf.d.published', { v: after.currentVersion }));
      await qc.invalidateQueries({ queryKey: WF_KEY });
    } catch (e) {
      if (e instanceof ApiError && e.code === 'graph_invalid') {
        const list = errorsFromProblem(e.fieldErrors);
        setErrors(list);
        const first = list.find((x) => x.nodeId);
        if (first?.nodeId) { setSel(first.nodeId); setTab('step'); }
        toast.error(t('wf.d.invalid', { count: list.length }));
      } else onError(e);
    } finally { setBusy(null); }
  };

  const selected = sel ? findNode(d.graph, sel) : null;
  const tags = selectorTags(d.selector).map((x) => (x.value !== undefined ? t(x.key, { value: x.value }) : t(x.key)));
  const ctx: CanvasCtx = { sel, setSel: (id) => { setSel(id); setTab('step'); }, byNode, add, askDelete: setConfirmDelete, describe: (a) => describeAssignee(a, options, L, t, userLabels) };

  return (
    <div className="page !max-w-none" data-testid="wf-designer">
      <Card className="px-4 py-3 flex flex-wrap items-center gap-3">
        <Link to="/$page" params={{ page: 'workflows' }} className="icon-btn" aria-label={title}><ArrowLeft className="ic flip-rtl" aria-hidden /></Link>
        <div className="flex-1 min-w-0">
          <h2 className="font-bold text-[16px] truncate">{L(d.nameEn, d.nameAr)}</h2>
          <div className="text-[12px] muted">{draft.currentVersion > 0 ? t('wf.d.meta', { tags: tags.join(' · ') || t('wf.list.any'), n: draft.inFlightOnCurrent, v: draft.currentVersion }) : `${tags.join(' · ') || t('wf.list.any')} · ${t('wf.d.notPublished')}`}</div>
        </div>
        {unpublished && <Chip tone="amber" data-testid="draft-chip">{t('wf.d.draftV', { v: draft.draftVersion })}</Chip>}
        <Button size="sm" variant="ghost" icon={<Save />} disabled={!dirty} loading={busy === 'save'} onClick={() => void save()} data-testid="wf-save">{t('wf.d.save')}</Button>
        <Button size="sm" variant="secondary" icon={<Play />} onClick={() => setTab('simulate')} data-testid="wf-simulate-tab">{t('wf.d.simulate')}</Button>
        <Button size="sm" variant="primary" icon={<Upload />} disabled={!unpublished} loading={busy === 'publish'} onClick={() => setConfirmPublish(true)} data-testid="wf-publish">{t('wf.d.publish', { v: draft.draftVersion })}</Button>
      </Card>

      <div className="grid grid-cols-1 xl:grid-cols-[1fr_360px] gap-4 mt-4 items-start">
        <Card className="canvas-grid overflow-auto" style={{ minHeight: 620 }} data-testid="wf-canvas">
          <div className="flex flex-col items-center py-8 px-6 min-w-[640px]">
            <span className="px-4 py-2 rounded-full bg-[var(--green-dark)] text-white text-[12.5px] font-bold inline-flex items-center gap-2"><Play className="ic" aria-hidden />{t('wf.d.start')}</span>
            <LaneView nodes={d.graph.nodes} lane={{ parentId: null, lane: 'nodes' }} ctx={ctx} />
            <span className="px-4 py-2 rounded-full bg-[var(--teal-deep,#001E2B)] text-white text-[12.5px] font-bold inline-flex items-center gap-2"><Flag className="ic" aria-hidden />{t('wf.d.end')}</span>
          </div>
        </Card>

        <Card className="h-fit xl:sticky xl:top-20" data-testid="wf-inspector">
          <Tabs label={t('wf.d.inspector')} value={tab} onChange={(x) => setTab(x as typeof tab)} items={[
            { id: 'step', label: t('wf.d.stepTab') }, { id: 'template', label: t('wf.d.templateTab') }, { id: 'simulate', label: t('wf.d.simulate') },
          ]} />
          <div className="card-b flex flex-col gap-4">
            {errors.length > 0 && (
              <Callout icon={<AlertTriangle className="c-danger" />} className="!bg-[var(--danger-soft)]">
                <div className="font-semibold text-[13px]">{t('wf.d.errorsTitle', { count: errors.length })}</div>
                <ul className="text-[12.5px] mt-1 flex flex-col gap-0.5" data-testid="wf-errors">
                  {errors.map((e, i) => (
                    <li key={i}>{e.nodeId ? <button type="button" className="underline" onClick={() => { setSel(e.nodeId); setTab('step'); }}>{nodeName(d.graph, e.nodeId, L)}</button> : null}{e.nodeId ? ': ' : ''}{t(`wf.err.${e.code}`)}</li>
                  ))}
                </ul>
              </Callout>
            )}
            {tab === 'step' && (selected
              ? <NodeInspector key={selected.id} node={selected} graph={d.graph} options={options} sodOn={draft.sodPolicyOn} canManageSod={options.canManageSod}
                  onChange={(patch) => setGraph(updateNode(d.graph, selected.id, patch))} onDelete={() => setConfirmDelete(selected.id)} onUserLabel={(id, label) => setUserLabels((m) => ({ ...m, [id]: label }))} userLabels={userLabels} />
              : <ScreenState kind="empty" title={t('wf.d.pick')} description={t('wf.d.pickD')} />)}
            {tab === 'template' && <TemplateSettings d={d} options={options} change={change} />}
            {tab === 'simulate' && <Simulate templateId={draft.id} dirty={dirty} onSave={() => save(true)} />}
          </div>
        </Card>
      </div>

      {confirmPublish && (
        <Modal open onOpenChange={(o) => !o && setConfirmPublish(false)} title={t('wf.d.publish', { v: draft.draftVersion })} closeLabel={t('common.cancel')}
          description={draft.currentVersion > 0 ? t('wf.d.publishD', { v: draft.draftVersion, cur: draft.currentVersion, n: draft.inFlightOnCurrent }) : t('wf.d.publishFirst')}
          footer={<><Button variant="ghost" onClick={() => setConfirmPublish(false)}>{t('common.cancel')}</Button><Button variant="primary" onClick={() => void publish()} data-testid="wf-publish-confirm">{t('wf.d.publishBtn')}</Button></>} />
      )}
      {confirmDelete && (
        <Modal open onOpenChange={(o) => !o && setConfirmDelete(null)} title={t('wf.d.deleteT')} description={t('wf.d.deleteD', { name: nodeName(d.graph, confirmDelete, L) })} closeLabel={t('common.cancel')}
          footer={<><Button variant="ghost" onClick={() => setConfirmDelete(null)}>{t('common.cancel')}</Button><Button variant="danger" onClick={() => remove(confirmDelete)} data-testid="wf-delete-confirm">{t('common.delete')}</Button></>} />
      )}
    </div>
  );
}

const nodeName = (g: WfGraph, id: string, L: (en: string, ar: string) => string) => { const n = findNode(g, id); return n ? L(n.nameEn, n.nameAr) : id; };

function describeAssignee(a: AssigneeSpec | null | undefined, o: DesignerOptions, L: (en: string | null, ar: string | null) => string, t: (k: string, p?: Record<string, unknown>) => string, users: Record<string, string>): string {
  if (!a) return t('wf.d.noAssignee');
  switch (a.type) {
    case 'user': return t('wf.as.userX', { name: (a.userId && users[a.userId]) || t('wf.as.user') });
    case 'role': { const r = o.roles.find((x) => x.id === a.roleId); return t('wf.as.roleX', { name: r ? L(r.nameEn, r.nameAr) : '—' }); }
    case 'group': { const g = o.groups.find((x) => x.id === a.groupId); return t('wf.as.groupX', { name: g ? L(g.nameEn, g.nameAr) : '—' }); }
    default: {
      if (a.unit === 'document') return t('wf.as.headDocument');
      if (a.unit === 'owner') return t('wf.as.headOwner');
      const u = o.units.find((x) => x.code === a.unit);
      return t('wf.as.headX', { name: u ? L(u.nameEn, u.nameAr) : a.unit ?? '—' });
    }
  }
}

interface CanvasCtx {
  sel: string | null;
  setSel: (id: string) => void;
  byNode: Record<string, string[]>;
  add: (lane: Lane, index: number, kind: NodeKind) => void;
  askDelete: (id: string) => void;
  describe: (a: AssigneeSpec | null | undefined) => string;
}

const Connector = () => <span className="block w-0.5 h-7 bg-[var(--border-strong)]" aria-hidden />;

function LaneView({ nodes, lane, ctx, compact }: { nodes: readonly WfNode[]; lane: Lane; ctx: CanvasCtx; compact?: boolean }) {
  return (
    <div className="flex flex-col items-center" data-lane={`${lane.parentId ?? 'root'}:${lane.lane}`}>
      <Connector />
      {nodes.map((n, i) => (
        <Fragment key={n.id}>
          {i > 0 && <><AddButton lane={lane} index={i} ctx={ctx} small /><Connector /></>}
          <NodeView node={n} ctx={ctx} />
          <Connector />
        </Fragment>
      ))}
      <AddButton lane={lane} index={nodes.length} ctx={ctx} small={compact} />
      <Connector />
    </div>
  );
}

function AddButton({ lane, index, ctx, small, stepsOnly }: { lane: Lane; index: number; ctx: CanvasCtx; small?: boolean; stepsOnly?: boolean }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const kinds: { k: NodeKind; icon: typeof CircleDot }[] = stepsOnly ? [{ k: 'step', icon: CircleDot }] : [{ k: 'step', icon: CircleDot }, { k: 'parallel', icon: GitFork }, { k: 'condition', icon: Split }];
  const trigger = (
    <button type="button" aria-label={t('wf.d.add')} data-testid="wf-add"
      className={cn('rounded-full border-2 border-dashed border-[var(--brand)] c-brand grid place-items-center bg-[var(--surface)] hover:bg-[var(--brand-soft)]', small ? 'w-6 h-6' : 'w-9 h-9')}>
      <Plus className={small ? 'w-3.5 h-3.5' : 'ic'} aria-hidden />
    </button>
  );
  if (stepsOnly) return <span onClick={() => ctx.add(lane, index, 'step')}>{trigger}</span>;
  return (
    <Popover open={open} onOpenChange={setOpen} label={t('wf.d.addD')} trigger={trigger}>
      <div className="flex flex-col p-1 min-w-[180px]" role="menu">
        <div className="text-[11.5px] muted px-2 py-1">{t('wf.d.addD')}</div>
        {kinds.map(({ k, icon: Icon }) => (
          <button key={k} type="button" role="menuitem" className="flex items-center gap-2 px-2 py-2 rounded-lg hover:bg-[var(--surface-2)] text-[13px] text-start" data-testid={`wf-add-${k}`}
            onClick={() => { setOpen(false); ctx.add(lane, index, k); }}><Icon className="ic" aria-hidden />{t(`wf.kind.${k}`)}</button>
        ))}
      </div>
    </Popover>
  );
}

function nodeKeys(id: string, ctx: CanvasCtx) {
  return (e: KeyboardEvent) => {
    if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); ctx.askDelete(id); }
  };
}

function NodeView({ node, ctx }: { node: WfNode; ctx: CanvasCtx }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const bad = !!ctx.byNode[node.id]?.length;
  if (node.kind === 'parallel') {
    const branches = node.branches ?? [];
    const rl = ruleLabel(node.rule, node.quorumN, branches.length);
    return (
      <div className="flex flex-col items-center" data-node={node.id}>
        <button type="button" onClick={() => ctx.setSel(node.id)} onKeyDown={nodeKeys(node.id, ctx)} aria-pressed={ctx.sel === node.id} data-testid="wf-node"
          className={cn('px-3 py-1 rounded-full bg-[var(--violet-soft)] text-[var(--violet-ink)] text-[11.5px] font-bold inline-flex items-center gap-1.5', ctx.sel === node.id && 'ring-2 ring-[var(--brand)]', bad && 'ring-2 ring-[var(--danger)]')}>
          <GitFork className="ic" aria-hidden />{t('wf.d.parallelLabel', { rule: t(rl.key, { n: rl.n, total: rl.total }) })}
        </button>
        <div className="relative flex gap-6 mt-3 pt-3 items-start">
          <span className="absolute top-0 start-[90px] end-[90px] h-0.5 bg-[var(--border-strong)]" aria-hidden />
          {branches.map((b) => <NodeView key={b.id} node={b} ctx={ctx} />)}
          <div className="self-center"><AddButton lane={{ parentId: node.id, lane: 'branches' }} index={branches.length} ctx={ctx} small stepsOnly /></div>
        </div>
      </div>
    );
  }
  if (node.kind === 'condition') {
    const c = node.condition;
    return (
      <div className="flex flex-col items-center" data-node={node.id}>
        <button type="button" onClick={() => ctx.setSel(node.id)} onKeyDown={nodeKeys(node.id, ctx)} aria-pressed={ctx.sel === node.id} data-testid="wf-node"
          className={cn('w-48 h-16 grid place-items-center text-center text-[11.5px] font-bold text-[#001E2B] px-6', ctx.sel === node.id && 'outline outline-2 outline-[var(--brand)] outline-offset-4', bad && 'outline outline-2 outline-[var(--danger)] outline-offset-4')}
          style={{ background: '#00ED64', clipPath: 'polygon(50% 0,100% 50%,50% 100%,0 50%)' }} title={c ? `${c.field} ${c.op} ${c.value}` : undefined}>
          <span className="line-clamp-2">{L(node.nameEn, node.nameAr)}</span>
        </button>
        <div className="flex gap-10 items-start mt-1">
          <div className="flex flex-col items-center"><span className="text-[11px] font-semibold c-success">{t('wf.d.yes')}</span><LaneView nodes={node.yes ?? []} lane={{ parentId: node.id, lane: 'yes' }} ctx={ctx} compact /></div>
          <div className="flex flex-col items-center"><span className="text-[11px] font-semibold muted">{t('wf.d.no')}</span><LaneView nodes={node.no ?? []} lane={{ parentId: node.id, lane: 'no' }} ctx={ctx} compact /></div>
        </div>
      </div>
    );
  }
  return (
    <button type="button" className={cn('wf-node text-start', ctx.sel === node.id && 'on', bad && '!border-[var(--danger)] ring-2 ring-[var(--danger-soft)]')} onClick={() => ctx.setSel(node.id)} onKeyDown={nodeKeys(node.id, ctx)}
      aria-pressed={ctx.sel === node.id} data-testid="wf-node" data-node={node.id}>
      <span className="flex items-center gap-2"><span className="tile sm t-navy" aria-hidden><AssigneeIcon type={node.assignee?.type} /></span>
        <span className="min-w-0"><span className="block font-bold text-[13px] truncate max-w-[200px]">{L(node.nameEn, node.nameAr)}</span><span className="block text-[11.5px] muted truncate max-w-[200px]">{ctx.describe(node.assignee)}</span></span></span>
      <span className="flex gap-1.5 mt-2">
        <span className="tag"><Timer className="ic" aria-hidden />{t('wf.d.slaDays', { n: node.slaDays ?? 3 })}</span>
        {node.escalateAfterDays ? <span className="tag"><ArrowUpCircle className="ic" aria-hidden />{t('wf.d.escalation')}</span> : null}
      </span>
      {bad && <span className="sr-only">{t('wf.d.hasErrors')}</span>}
    </button>
  );
}

/** The node glyph says who decides: a person, a role, a unit head or a group (mockup workflow.html). */
function AssigneeIcon({ type }: { type?: string }) {
  const Icon = type === 'user' ? User : type === 'role' ? ShieldCheck : type === 'head' ? UserRoundCheck : type === 'group' ? Users : CircleDot;
  return <Icon className="ic" />;
}

// ── Inspector ──────────────────────────────────────────────────────────────────────────────────────────────────

function AssigneeEditor({ value, onChange, options, label, optional, userLabels, onUserLabel }: {
  value: AssigneeSpec | null | undefined; onChange: (a: AssigneeSpec | null) => void; options: DesignerOptions; label: string; optional?: boolean;
  userLabels: Record<string, string>; onUserLabel: (id: string, label: string) => void;
}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const type = value?.type ?? (optional ? '' : 'head');
  const types = [...(optional ? [{ id: '', label: t('wf.as.none') }] : []), ...(['user', 'role', 'head', 'group'] as const).map((x) => ({ id: x, label: t(`wf.as.${x}`) }))];
  return (
    <div className="flex flex-col gap-3">
      <div className="field"><span className="label">{label}</span>
        <PillTabs label={label} value={type} onChange={(x) => onChange(x ? { type: x as AssigneeSpec['type'], ...(x === 'head' ? { unit: 'document' } : {}) } : null)} items={types} />
      </div>
      {type === 'user' && <Field label={t('wf.as.who')} required>{(id) => <PeoplePicker id={id} value={value?.userId ?? null} valueLabel={value?.userId ? userLabels[value.userId] : undefined} onChange={(uid, lbl) => { onUserLabel(uid, lbl); onChange({ type: 'user', userId: uid }); }} />}</Field>}
      {type === 'role' && <Field label={t('wf.as.who')} required>{(id) => <Select id={id} value={value?.roleId ?? ''} onChange={(e) => onChange({ type: 'role', roleId: e.target.value || null })}
        options={[{ value: '', label: t('wf.select') }, ...options.roles.map((r) => ({ value: r.id, label: L(r.nameEn, r.nameAr) }))]} data-testid="as-role" />}</Field>}
      {type === 'head' && <Field label={t('wf.as.who')} required>{(id) => <Select id={id} value={value?.unit ?? 'document'} onChange={(e) => onChange({ type: 'head', unit: e.target.value })}
        options={[{ value: 'document', label: t('wf.as.headDocument') }, { value: 'owner', label: t('wf.as.headOwner') }, ...options.units.filter((u) => u.active).map((u) => ({ value: u.code, label: t('wf.as.headX', { name: L(u.nameEn, u.nameAr) }) }))]} data-testid="as-head" />}</Field>}
      {type === 'group' && <Field label={t('wf.as.who')} required>{(id) => <Select id={id} value={value?.groupId ?? ''} onChange={(e) => onChange({ type: 'group', groupId: e.target.value || null })}
        options={[{ value: '', label: t('wf.select') }, ...options.groups.filter((g) => g.active).map((g) => ({ value: g.id, label: L(g.nameEn, g.nameAr) }))]} data-testid="as-group" />}</Field>}
    </div>
  );
}

function RuleEditor({ rule, quorumN, total, onChange, label }: { rule: Rule | undefined; quorumN: number | null | undefined; total: number; onChange: (r: Rule, n: number | null) => void; label: string }) {
  const { t } = useTranslation();
  return (
    <div className="grid grid-cols-[1fr_88px] gap-3 items-end">
      <Field label={label}>{(id) => <Select id={id} value={rule ?? 'any'} onChange={(e) => onChange(e.target.value as Rule, e.target.value === 'quorum' ? quorumN ?? Math.min(2, Math.max(1, total)) : null)}
        options={[{ value: 'all', label: t('wf.rule.all') }, { value: 'any', label: t('wf.rule.any') }, { value: 'quorum', label: t('wf.rule.quorum') }]} data-testid="rule" />}</Field>
      {rule === 'quorum' ? <Field label={t('wf.d.quorumN')}>{(id) => <Input id={id} type="number" min={1} value={quorumN ?? 1} onChange={(e) => onChange('quorum', Number(e.target.value) || 1)} data-testid="quorum-n" />}</Field> : <span />}
    </div>
  );
}

function NodeInspector({ node, graph, options, sodOn, canManageSod, onChange, onDelete, userLabels, onUserLabel }: {
  node: WfNode; graph: WfGraph; options: DesignerOptions; sodOn: boolean; canManageSod: boolean; onChange: (p: Partial<WfNode>) => void; onDelete: () => void;
  userLabels: Record<string, string>; onUserLabel: (id: string, label: string) => void;
}) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fields = [...BUILT_IN_FIELDS.map((f) => ({ value: f, label: t(`wf.field.${f}`) })), ...options.fields.filter((f) => f.active).map((f) => ({ value: `metadata.${f.key}`, label: L(f.labelEn, f.labelAr) }))];
  const inParallel = allNodes(graph.nodes).some((p) => p.kind === 'parallel' && p.branches?.some((b) => b.id === node.id));
  const esc = (e: EscalationEdit) => onChange({ escalation: editEscalation(node.escalation, e) });
  return (
    <div className="flex flex-col gap-4" data-testid="node-inspector">
      <div className="flex items-center gap-2"><Tag>{t(`wf.kind.${node.kind}`)}</Tag>{inParallel && <Tag>{t('wf.d.branch')}</Tag>}<span className="flex-1" /><IconButton label={t('wf.d.deleteT')} tone="danger" onClick={onDelete} data-testid="node-delete"><Trash2 /></IconButton></div>
      <Field label={t('wf.d.nameEn')} required>{(id) => <Input id={id} value={node.nameEn} onChange={(e) => onChange({ nameEn: e.target.value })} dir="ltr" data-testid="node-name-en" />}</Field>
      <Field label={t('wf.d.nameAr')} required>{(id) => <Input id={id} value={node.nameAr} onChange={(e) => onChange({ nameAr: e.target.value })} dir="rtl" lang="ar" data-testid="node-name-ar" />}</Field>

      {node.kind === 'step' && (
        <>
          <AssigneeEditor value={node.assignee} onChange={(a) => onChange({ assignee: a })} options={options} label={t('wf.d.assigneeType')} userLabels={userLabels} onUserLabel={onUserLabel} />
          {node.assignee?.type !== 'user' && <RuleEditor rule={node.rule} quorumN={node.quorumN} total={3} onChange={(rule, quorumN) => onChange({ rule, quorumN })} label={t('wf.d.rule')} />}
          <div className="grid grid-cols-2 gap-3">
            <Field label={t('wf.d.sla')}>{(id) => <Input id={id} type="number" min={1} max={90} value={node.slaDays ?? 3} onChange={(e) => onChange({ slaDays: Number(e.target.value) })} data-testid="node-sla" />}</Field>
            <Field label={t('wf.d.escAfter')}>{(id) => <Input id={id} type="number" min={0} max={90} value={node.escalateAfterDays ?? 0} onChange={(e) => onChange({ escalateAfterDays: Number(e.target.value) || null })} data-testid="node-esc" />}</Field>
          </div>
          {!!node.escalateAfterDays && (
            <Field label={t('wf.d.escTo')}>{(id) => <Select id={id} value={node.escalation?.type ?? 'line_manager'} data-testid="node-esc-type"
              onChange={(e) => esc({ kind: 'type', type: e.target.value as 'line_manager' | 'role' | 'chain' })}
              options={[{ value: 'line_manager', label: t('wf.esc.manager') }, { value: 'role', label: t('wf.esc.role') }, { value: 'chain', label: t('wf.esc.chain') }]} />}</Field>
          )}
          {node.escalation?.type === 'role' && (
            <Field label={t('wf.esc.roleWho')} required>{(id) => <Select id={id} value={node.escalation?.roleId ?? ''} onChange={(e) => esc({ kind: 'role', roleId: e.target.value || null })}
              options={[{ value: '', label: t('wf.select') }, ...options.roles.map((r) => ({ value: r.id, label: L(r.nameEn, r.nameAr) }))]} />}</Field>
          )}
          {/* G-M08-2: a named chain (level 1, 2, …) instead of the manager line, and whether escalation moves the task to that person. */}
          {!!node.escalateAfterDays && node.escalation?.type === 'chain' && (
            <div className="flex flex-col gap-2" data-testid="node-esc-chain">
              {(node.escalation.chain ?? []).map((uid, i) => (
                <div key={`${uid}-${i}`} className="flex items-end gap-2">
                  <div className="flex-1 min-w-0">
                    <Field label={t('wf.esc.level', { n: i + 1 })}>{(id) => <PeoplePicker id={id} value={uid} valueLabel={userLabels[uid]}
                      onChange={(next, lbl) => { onUserLabel(next, lbl); esc({ kind: 'setLevel', index: i, userId: next }); }} />}</Field>
                  </div>
                  <IconButton label={t('wf.esc.removeLevel', { n: i + 1 })} onClick={() => esc({ kind: 'removeLevel', index: i })}><Trash2 /></IconButton>
                </div>
              ))}
              {(node.escalation.chain ?? []).length < MAX_ESCALATION_LEVELS && (
                <Field label={t('wf.esc.addLevel')}>{(id) => <PeoplePicker id={id} value={null}
                  onChange={(uid, lbl) => { onUserLabel(uid, lbl); esc({ kind: 'addLevel', userId: uid }); }} />}</Field>
              )}
            </div>
          )}
          {!!node.escalateAfterDays && (
            <Checkbox label={t('wf.esc.reassign')} checked={!!node.escalation?.reassign} data-testid="node-esc-reassign"
              onChange={(e) => esc({ kind: 'reassign', on: e.target.checked })} />
          )}
          <AssigneeEditor value={node.fallback} onChange={(a) => onChange({ fallback: a })} options={options} label={t('wf.d.fallback')} optional userLabels={userLabels} onUserLabel={onUserLabel} />
          <div className="flex items-center justify-between gap-3 p-3 rounded-xl bg-[var(--surface-2)]" data-testid="sod-row">
            <div className="min-w-0"><div className="text-[13px] font-semibold">{t('wf.d.sod')}</div>
              {canManageSod && <Link to="/$page" params={{ page: 'roles' }} className="text-[12px] c-brand underline">{t('wf.d.sodLink')}</Link>}</div>
            <Chip tone={sodOn ? 'green' : 'slate'}>{sodOn ? t('wf.on') : t('wf.off')}</Chip>
          </div>
        </>
      )}
      {node.kind === 'parallel' && (
        <>
          <RuleEditor rule={node.rule} quorumN={node.quorumN} total={node.branches?.length ?? 0} onChange={(rule, quorumN) => onChange({ rule, quorumN })} label={t('wf.d.rule')} />
          <p className="help">{t('wf.d.branches', { count: node.branches?.length ?? 0 })}</p>
        </>
      )}
      {node.kind === 'condition' && (
        <>
          <Field label={t('wf.d.field')}>{(id) => <Select id={id} value={node.condition?.field ?? 'classification'} onChange={(e) => onChange({ condition: { field: e.target.value, op: node.condition?.op ?? 'eq', value: node.condition?.value ?? '' } })} options={fields} data-testid="cond-field" />}</Field>
          <div className="grid grid-cols-[110px_1fr] gap-3">
            <Field label={t('wf.d.op')}>{(id) => <Select id={id} value={node.condition?.op ?? 'eq'} onChange={(e) => onChange({ condition: { field: node.condition?.field ?? 'classification', op: e.target.value, value: node.condition?.value ?? '' } })}
              options={OPS.map((o) => ({ value: o, label: t(`wf.op.${o}`) }))} />}</Field>
            <Field label={t('wf.d.value')} required>{(id) => <Input id={id} value={node.condition?.value ?? ''} onChange={(e) => onChange({ condition: { field: node.condition?.field ?? 'classification', op: node.condition?.op ?? 'eq', value: e.target.value } })} dir="ltr" data-testid="cond-value" />}</Field>
          </div>
          <p className="help">{t('wf.d.condHelp')}</p>
        </>
      )}
    </div>
  );
}

function toggle(list: readonly string[] | null | undefined, v: string, on: boolean): string[] | null {
  const next = new Set(list ?? []);
  if (on) next.add(v); else next.delete(v);
  return next.size ? [...next] : null;
}

function TemplateSettings({ d, options, change }: { d: Editable; options: DesignerOptions; change: (p: Partial<Editable>) => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const s = d.selector;
  const sel = (p: Partial<Selector>) => change({ selector: { ...s, ...p } });
  const exec = d.fastTrackExec?.assignee?.unit ?? 'EXE';
  return (
    <div className="flex flex-col gap-4" data-testid="template-settings">
      <Field label={t('wf.nameEn')} required>{(id) => <Input id={id} value={d.nameEn} onChange={(e) => change({ nameEn: e.target.value })} dir="ltr" />}</Field>
      <Field label={t('wf.nameAr')} required>{(id) => <Input id={id} value={d.nameAr} onChange={(e) => change({ nameAr: e.target.value })} dir="rtl" lang="ar" />}</Field>
      <fieldset className="flex flex-col gap-2"><legend className="label">{t('wf.d.docTypes')}</legend>
        <div className="flex flex-wrap gap-x-4 gap-y-2">{options.docTypes.map((x) => <Checkbox key={x.code} label={L(x.nameEn, x.nameAr)} checked={!!s.docTypes?.includes(x.code)} onChange={(e) => sel({ docTypes: toggle(s.docTypes, x.code, e.target.checked) })} />)}</div>
      </fieldset>
      <fieldset className="flex flex-col gap-2"><legend className="label">{t('wf.d.changeClasses')}</legend>
        <div className="flex flex-wrap gap-x-4 gap-y-2">{CHANGE_CLASSES.map((c) => <Checkbox key={c} label={t(`ver.cc.${c}`)} checked={!!s.changeClasses?.includes(c)} onChange={(e) => sel({ changeClasses: toggle(s.changeClasses, c, e.target.checked) })} />)}</div>
      </fieldset>
      <fieldset className="flex flex-col gap-2"><legend className="label">{t('wf.d.classifications')}</legend>
        <div className="flex flex-wrap gap-x-4 gap-y-2">{CLASSIFICATIONS.map((c) => <Checkbox key={c} label={t(`lib.cls.${c}`)} checked={!!s.classifications?.includes(c)} onChange={(e) => sel({ classifications: toggle(s.classifications, c, e.target.checked) })} />)}</div>
      </fieldset>
      <div className="grid grid-cols-2 gap-3">
        <Field label={t('wf.d.riskMin')}>{(id) => <Input id={id} type="number" value={s.riskMin ?? ''} onChange={(e) => sel({ riskMin: e.target.value === '' ? null : Number(e.target.value) })} />}</Field>
        <Field label={t('wf.d.riskMax')}>{(id) => <Input id={id} type="number" value={s.riskMax ?? ''} onChange={(e) => sel({ riskMax: e.target.value === '' ? null : Number(e.target.value) })} />}</Field>
      </div>
      <Field label={t('wf.d.fastSel')}>{(id) => <Select id={id} value={s.fastTrack == null ? '' : s.fastTrack ? 'yes' : 'no'} onChange={(e) => sel({ fastTrack: e.target.value === '' ? null : e.target.value === 'yes' })}
        options={[{ value: '', label: t('wf.d.fastAny') }, { value: 'yes', label: t('wf.d.fastOnly') }, { value: 'no', label: t('wf.d.fastNot') }]} />}</Field>
      <Field label={t('wf.d.priority')} help={t('wf.d.priorityHelp')}>{(id) => <Input id={id} type="number" min={0} value={d.priority} onChange={(e) => change({ priority: Number(e.target.value) || 0 })} />}</Field>
      <Field label={t('wf.d.restart')}>{(id) => <Select id={id} value={d.restartFrom} onChange={(e) => change({ restartFrom: e.target.value as Editable['restartFrom'] })}
        options={[{ value: 'first', label: t('wf.d.restartFirst') }, { value: 'returning_step', label: t('wf.d.restartReturning') }]} data-testid="restart-from" />}</Field>
      <Switch label={t('wf.d.isFastRoute')} checked={d.fastTrack} onChange={(e) => change({ fastTrack: e.target.checked })} />
      {!d.fastTrack && (
        <Field label={t('wf.d.fastExec')} help={t('wf.d.fastExecHelp')}>{(id) => <Select id={id} value={exec} onChange={(e) => change({
          fastTrackExec: { id: 'fast_track_exec', kind: 'step', nameEn: t('wf.d.exec', { lng: 'en' }), nameAr: t('wf.d.exec', { lng: 'ar' }), assignee: { type: 'head', unit: e.target.value }, slaDays: 2, escalateAfterDays: 1 },
        })} options={options.units.filter((u) => u.active).map((u) => ({ value: u.code, label: t('wf.as.headX', { name: L(u.nameEn, u.nameAr) }) }))} />}</Field>
      )}
    </div>
  );
}

function Simulate({ templateId, dirty, onSave }: { templateId: string; dirty: boolean; onSave: () => Promise<boolean> }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const onError = useApiErrorToast();
  const [code, setCode] = useState('');
  const [classification, setClassification] = useState('internal');
  const [changeClass, setChangeClass] = useState('major');
  const [fast, setFast] = useState(false);
  const [busy, setBusy] = useState(false);
  const [r, setR] = useState<SimulationResult | null>(null);
  const run = async () => {
    if (dirty && !(await onSave())) return;
    setBusy(true);
    try {
      const res = await api.post<SimulationResult>(`/wf/templates/${templateId}/simulate`, { documentCode: code.trim() || null, classification, changeClass, fastTrack: fast });
      setR(res);
      toast.info(t('wf.d.simResult', { steps: res.steps.length, days: res.estimatedWorkingDays }));
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <div className="flex flex-col gap-4" data-testid="simulate">
      <p className="help">{t('wf.d.simHelp')}</p>
      <Field label={t('wf.d.simDoc')} required>{(id) => <Input id={id} value={code} onChange={(e) => setCode(e.target.value)} placeholder="POL-IT-0012" dir="ltr" data-testid="sim-doc" />}</Field>
      <div className="grid grid-cols-2 gap-3">
        <Field label={t('wf.d.simClass')}>{(id) => <Select id={id} value={classification} onChange={(e) => setClassification(e.target.value)} options={CLASSIFICATIONS.map((c) => ({ value: c, label: t(`lib.cls.${c}`) }))} />}</Field>
        <Field label={t('wf.d.simChange')}>{(id) => <Select id={id} value={changeClass} onChange={(e) => setChangeClass(e.target.value)} options={CHANGE_CLASSES.map((c) => ({ value: c, label: t(`ver.cc.${c}`) }))} />}</Field>
      </div>
      <Switch label={t('wf.fast')} checked={fast} onChange={(e) => setFast(e.target.checked)} />
      <Button variant="secondary" icon={<Play />} disabled={!code.trim()} loading={busy} onClick={() => void run()} data-testid="sim-run">{t('wf.d.simRun')}</Button>
      {r && (
        <div className="flex flex-col gap-3" data-testid="sim-result">
          <div className="p-3 rounded-xl bg-[var(--brand-soft)] text-[13px]">
            <div className="font-semibold">{t('wf.d.simSummary', { steps: r.steps.length, days: r.estimatedWorkingDays })}</div>
            <div className="muted text-[12px]">{r.subject} · {L(r.titleEn, r.titleAr)} · {t('wf.d.simDue', { date: fmt.day(r.estimatedDue) })}</div>
          </div>
          {r.conditions.map((c) => <div key={c.nodeId} className="text-[12.5px] flex items-center gap-2"><Split className="ic" aria-hidden />{L(c.nameEn, c.nameAr)} → <b>{c.outcome ? t('wf.d.yes') : t('wf.d.no')}</b></div>)}
          <ol className="flex flex-col gap-2">
            {r.steps.map((s, i) => (
              <li key={s.nodeId} className="p-3 rounded-xl border border-[var(--border)] text-[12.5px]">
                <div className="font-semibold">{i + 1}. {L(s.nameEn, s.nameAr)} <span className="muted font-normal">· {t('wf.d.slaDays', { n: s.slaDays })}</span></div>
                {s.units.map((u) => (
                  <div key={u.nodeId} className="mt-1">
                    {s.kind === 'parallel' && <span className="muted">{L(u.nameEn, u.nameAr)}: </span>}
                    {u.people.length ? u.people.map((p) => L(p.nameEn, p.nameAr)).join(', ') : <span className="c-danger">{t('wf.d.nobody')}</span>}
                    {u.unassignable && <Chip tone="red" className="ms-1">{t('wf.d.unassignable')}</Chip>}
                  </div>
                ))}
              </li>
            ))}
          </ol>
        </div>
      )}
    </div>
  );
}

export { Settings2 };
