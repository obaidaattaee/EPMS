import type { ReactNode } from 'react';
import { ArrowUpCircle, Check, CircleDot, Clock, Flag, GitFork, Pause, Split, Timer, X, Zap } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Avatar, Chip, cn } from '@epms/ui';
import { useBilingual } from '../iam/lib';
import { useFmt } from '../adm/components';
import { GLYPH_KIND, segments, slaInfo, trackerState, ruleLabel } from './lib';
import type { NodeKind, Person, TrackerStep } from './types';

/** "Due in 3 d" / "2 d overdue" with the timer or flag icon, toned by urgency. */
export function SlaLabel({ dueAt, paused, className }: { dueAt: string | null; paused?: boolean; className?: string }) {
  const { t } = useTranslation();
  if (paused) return <span className={cn('inline-flex items-center gap-1.5 font-semibold text-[12.5px] muted', className)}><Pause className="ic" aria-hidden />{t('wf.sla.paused')}</span>;
  const s = slaInfo(dueAt);
  const tone = s.tone === 'danger' ? 'c-danger' : s.tone === 'warning' ? 'c-warning' : 'muted';
  const Icon = s.overdue ? Flag : Timer;
  return <span className={cn('inline-flex items-center gap-1.5 font-semibold text-[12.5px]', tone, className)} data-testid="sla"><Icon className="ic" aria-hidden />{t(s.key, { count: s.n })}</span>;
}

/** Segmented step progress: done green, current amber, future grey (with a text equivalent). */
export function StepProgress({ stepNo, stepCount }: { stepNo: number; stepCount: number }) {
  const { t } = useTranslation();
  return (
    <span className="flex gap-1 mt-1" role="img" aria-label={t('wf.stepOf', { n: stepNo, total: stepCount })}>
      {segments(stepNo, stepCount).map((s, i) => <span key={i} className={cn('h-1.5 w-6 rounded-full', s === 'done' ? 'bg-[var(--success)]' : s === 'cur' ? 'bg-[var(--warning)]' : 'bg-[var(--border-strong,var(--border))]')} />)}
    </span>
  );
}

const GLYPH: Record<NodeKind, { icon: typeof CircleDot; cls: string; key: string }> = {
  step: { icon: CircleDot, cls: 't-green', key: 'wf.kind.step' },
  parallel: { icon: GitFork, cls: 't-violet', key: 'wf.kind.parallel' },
  condition: { icon: Split, cls: 't-green', key: 'wf.kind.condition' },
};

/** Row of 24 px glyphs for the top-level route (step, parallel, condition). */
export function Glyphs({ glyphs }: { glyphs: readonly ('s' | 'p' | 'c')[] }) {
  const { t } = useTranslation();
  return (
    <span className="flex gap-1" role="img" aria-label={glyphs.map((g) => t(GLYPH[GLYPH_KIND[g]].key)).join(', ')}>
      {glyphs.map((g, i) => { const k = GLYPH[GLYPH_KIND[g]]; const Icon = k.icon; return <span key={i} className={cn('tile !w-6 !h-6 !rounded-md', k.cls)} aria-hidden><Icon className="ic !w-3.5 !h-3.5" /></span>; })}
    </span>
  );
}

export function KindIcon({ kind, className }: { kind: NodeKind; className?: string }) {
  const k = GLYPH[kind];
  const Icon = k.icon;
  return <span className={cn('tile sm', k.cls, className)} aria-hidden><Icon className="ic" /></span>;
}

export function FastTrackChip() {
  const { t } = useTranslation();
  return <Chip tone="red" dot={false} icon={<Zap />} data-testid="fast-chip">{t('wf.fast')}</Chip>;
}

export function PersonLine({ p, size = 'sm', extra }: { p: Person | null | undefined; size?: 'sm' | 'lg'; extra?: ReactNode }) {
  const L = useBilingual();
  if (!p) return <span className="muted">—</span>;
  const name = L(p.nameEn, p.nameAr);
  return <span className="inline-flex items-center gap-2 min-w-0"><Avatar name={name} seed={p.id} size={size} /><span className="truncate">{name}</span>{extra}</span>;
}

/**
 * Vertical workflow tracker (M08 §7.4): done steps with who and when, the current step with its SLA, future steps grey; parallel branches
 * nest under their block; delegations show "Hamad (for Faisal)"; escalations add an arrow-up line. Conditions and skipped steps are hidden.
 */
export function ApprovalTracker({ steps, startedBy, startedAt }: { steps: readonly TrackerStep[]; startedBy: Person | null; startedAt: string }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const visible = steps.filter((s) => s.kind !== 'condition' && s.status !== 'skipped');
  const decisionLabel = (d: string | null) => (d ? t(`wf.dec.${d}`) : '');
  return (
    <ol className="tracker" data-testid="tracker">
      <li className="tr-step done">
        <span className="tr-dot" aria-hidden><Check className="ic" /></span>
        <div className="min-w-0 pt-0.5">
          <div className="font-semibold text-[13.5px]">{t('wf.tr.submitted')}</div>
          <div className="text-[12px] muted flex items-center gap-1.5 mt-0.5"><PersonLine p={startedBy} /></div>
          <div className="text-[11.5px] muted mt-0.5">{fmt.dateTime(startedAt)}</div>
        </div>
      </li>
      {visible.map((s) => {
        const state = trackerState(s);
        const total = s.units.length;
        const rl = ruleLabel(s.rule, s.quorumN, total);
        return (
          <li key={s.seq} className={cn('tr-step', state)} data-state={state}>
            <span className="tr-dot" aria-hidden>{state === 'done' ? <Check className="ic" /> : state === 'rej' ? <X className="ic" /> : state === 'cur' ? <Clock className="ic" /> : <span className="text-[11px] font-bold">·</span>}</span>
            <div className="min-w-0 pt-0.5 flex-1">
              <div className="font-semibold text-[13.5px] flex flex-wrap items-center gap-2">{L(s.nameEn, s.nameAr)}
                {s.kind === 'parallel' && <Chip tone="violet" dot={false}>{t(rl.key, { n: rl.n, total: rl.total })}</Chip>}
                {s.status === 'paused' && <Chip tone="sky" dot={false}>{t('wf.sla.paused')}</Chip>}
              </div>
              <ul className={cn('flex flex-col gap-1.5 mt-1', s.kind === 'parallel' && 'ps-3 border-s-2 border-[var(--border)]')}>
                {s.units.map((u) => (
                  <li key={u.nodeId} className="text-[12px]">
                    {s.kind === 'parallel' && <div className="font-semibold text-[12.5px]">{L(u.nameEn, u.nameAr)}</div>}
                    {u.tasks.filter((x) => x.status !== 'reassigned' || x.decision).map((x) => (
                      <div key={x.taskId} className="flex flex-col gap-0.5 muted mt-0.5" data-testid="tracker-task">
                        <span className="flex flex-wrap items-center gap-1.5">
                          <PersonLine p={x.assignee} extra={x.delegatedFrom ? <span className="muted">{t('wf.forPerson', { name: L(x.delegatedFrom.nameEn, x.delegatedFrom.nameAr) })}</span> : null} />
                          {x.decision && <Chip tone={x.decision === 'approve' ? 'green' : x.decision === 'reject' ? 'red' : x.decision === 'return' ? 'amber' : 'sky'} dot={false}>{decisionLabel(x.decision)}</Chip>}
                          {x.sodDisabled && <Chip tone="outline" dot={false}>{t('wf.sodDisabled')}</Chip>}
                        </span>
                        {x.decidedAt ? <span className="text-[11.5px]">{fmt.dateTime(x.decidedAt)}</span>
                          : x.status === 'open' && state === 'cur' ? <SlaLabel dueAt={x.dueAt} paused={s.status === 'paused'} className="!text-[11.5px]" />
                          : x.status === 'skipped' ? <span className="text-[11.5px]">{t('wf.tr.notNeeded')}</span> : null}
                        {x.escalationLevel > 0 && <span className="inline-flex items-center gap-1 text-[11.5px] c-warning"><ArrowUpCircle className="ic" aria-hidden />{t('wf.tr.escalated', { n: x.escalationLevel })}</span>}
                        {x.comment && <span className="text-[12px] text-[var(--text)] bg-[var(--surface-2)] rounded-lg px-2 py-1 mt-0.5">{x.comment}</span>}
                      </div>
                    ))}
                    {state === 'todo' && u.tasks.length === 0 && <span className="muted">{t('wf.tr.pending')}</span>}
                  </li>
                ))}
              </ul>
            </div>
          </li>
        );
      })}
    </ol>
  );
}
