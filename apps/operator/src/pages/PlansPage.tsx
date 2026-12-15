import { useState } from 'react';
import { CircleCheck, CircleMinus, Pencil } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Button, Card, Checkbox, Chip, Field, Input, Modal, ScreenState, Textarea, cn, toast } from '@epms/ui';
import { api } from '../lib/api';
import { planName, useFormat } from '../lib/format';
import { invalidate, useMutation, useQuery } from '../lib/query';
import { P, useOperator } from '../lib/session';
import { PLAN_CHECKLIST, type Plan, type PlanInput } from '../lib/types';
import { Loaded, PageWrap, useErrorToast } from './common';

export const FEATURE_KEYS = ['ai.assistant', 'ai.authoring', 'exceptions', 'violations', 'portal.external', 'docs.public', 'siem.streaming', 'api.public', 'hosting.dedicated', 'byok'] as const;

/** A checklist row is included when every feature it needs is on in the plan. */
export const included = (plan: Pick<Plan, 'features'>, needs: string[]) => needs.every((k) => plan.features[k] === true);

/** The plan most tenants are on (the "featured" card). */
export const featuredPlanId = (plans: Plan[]) => plans.reduce<Plan | null>((best, p) => (!best || p.tenants > best.tenants ? p : best), null)?.id ?? null;

/** Plans (§7.1 d): the active catalogue; operator admins edit, which saves a new version (tenants keep theirs until moved). */
export function PlansPage() {
  const { t } = useTranslation();
  const f = useFormat();
  const { can } = useOperator();
  const q = useQuery<Plan[]>('/plans');
  const [editing, setEditing] = useState<Plan | null>(null);
  return (
    <PageWrap title={t('op.nav.plans')} subtitle={t('op.plans.sub')} testId="op-plans">
      <Loaded q={q}>
        {(all) => {
          const plans = all.filter((p) => p.isActive);
          if (plans.length === 0) return <Card><ScreenState kind="empty" title={t('op.plans.empty')} /></Card>;
          const featured = featuredPlanId(plans);
          return (
            <div className="grid md:grid-cols-3 gap-4">
              {plans.map((p) => {
                const hot = p.id === featured;
                return (
                  <section key={p.id} className={cn('card overflow-hidden lift', hot && 'ring-2 ring-[var(--gold)]')} data-testid="op-plan-card" data-code={p.code}>
                    <div className="p-5" style={hot ? { background: '#001E2B', color: '#fff' } : undefined}>
                      <div className="flex items-center justify-between gap-2">
                        <h3 className="text-[20px] font-bold">{planName(p, f.ar)}</h3>
                        {hot && <Chip dot={false} style={{ background: '#00ED64', color: '#001E2B' }}>{t('op.plans.popular')}</Chip>}
                      </div>
                      <p className={cn('text-[13px] mt-1', hot ? 'text-[#A8B3BC]' : 'muted')}>{f.ar ? p.descriptionAr : p.descriptionEn}</p>
                      <div className="grid grid-cols-3 gap-2 mt-4 text-center text-[11.5px]">
                        <div><div className="font-bold text-[15px] num">{p.userLimit === null ? '∞' : f.compact(p.userLimit)}</div>{t('op.plans.users')}</div>
                        <div><div className="font-bold text-[15px] num">{t('op.gbShort', { n: f.num(p.storageGb) })}</div>{t('op.plans.storage')}</div>
                        <div><div className="font-bold text-[15px] num">{f.num(p.tenants)}</div>{t('op.plans.tenants')}</div>
                      </div>
                      <div className={cn('text-[11px] mt-3', hot ? 'text-[#A8B3BC]' : 'muted')}>{t('op.plan.version', { n: p.version })}</div>
                    </div>
                    <ul className="p-5 flex flex-col gap-2">
                      {PLAN_CHECKLIST.map((row) => {
                        const on = included(p, row.features);
                        return (
                          <li key={row.key} className="flex items-center gap-2 text-[13px]" data-included={on}>
                            {on ? <CircleCheck className="ic c-success" aria-hidden /> : <CircleMinus className="ic muted" aria-hidden />}
                            <span className={cn(!on && 'muted line-through')}>{t(`op.plans.f.${row.key}`)}</span>
                            <span className="sr-only">{t(on ? 'op.plans.included' : 'op.plans.excluded')}</span>
                          </li>
                        );
                      })}
                    </ul>
                    {can(P.plansManage) && <div className="px-5 pb-5"><Button size="sm" variant="secondary" icon={<Pencil />} onClick={() => setEditing(p)} data-testid="op-plan-edit">{t('op.plans.edit')}</Button></div>}
                  </section>
                );
              })}
            </div>
          );
        }}
      </Loaded>
      {editing && <PlanEditor plan={editing} onClose={() => setEditing(null)} />}
    </PageWrap>
  );
}

function PlanEditor({ plan, onClose }: { plan: Plan; onClose: () => void }) {
  const { t } = useTranslation();
  const onError = useErrorToast();
  const [v, setV] = useState<PlanInput>({
    code: plan.code, nameEn: plan.nameEn, nameAr: plan.nameAr, descriptionEn: plan.descriptionEn, descriptionAr: plan.descriptionAr,
    userLimit: plan.userLimit, storageGb: plan.storageGb, aiTokensMonth: plan.aiTokensMonth, maxFrameworks: plan.maxFrameworks, features: { ...plan.features },
  });
  const { run, busy } = useMutation(() => api.put<Plan>(`/plans/${plan.id}`, v));
  const num = (s: string) => (s.trim() === '' ? null : Math.max(0, Math.floor(Number(s))));
  const valid = v.nameEn.trim().length > 0 && v.storageGb >= 0 && Number.isFinite(v.storageGb);
  const save = async () => {
    try { await run(); toast.success(t('op.plans.saved')); invalidate('/plans'); onClose(); } catch (e) { onError(e); }
  };
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={t('op.plans.editT', { name: plan.nameEn })} description={t('op.plans.editD')} closeLabel={t('op.close')} size="lg"
      footer={<><Button variant="ghost" onClick={onClose}>{t('op.cancel')}</Button><Button disabled={!valid || busy} onClick={() => void save()} data-testid="op-plan-save-version">{t('op.plans.saveVersion')}</Button></>}>
      <div className="grid sm:grid-cols-2 gap-4" data-testid="op-plan-editor">
        <Field label={t('op.plans.nameEn')} required>{(id) => <Input id={id} value={v.nameEn} onChange={(e) => setV({ ...v, nameEn: e.target.value })} />}</Field>
        <Field label={t('op.plans.nameAr')}>{(id) => <Input id={id} dir="rtl" lang="ar" value={v.nameAr} onChange={(e) => setV({ ...v, nameAr: e.target.value })} />}</Field>
        <Field label={t('op.plans.descEn')}>{(id) => <Textarea id={id} value={v.descriptionEn} onChange={(e) => setV({ ...v, descriptionEn: e.target.value })} />}</Field>
        <Field label={t('op.plans.descAr')}>{(id) => <Textarea id={id} dir="rtl" lang="ar" value={v.descriptionAr} onChange={(e) => setV({ ...v, descriptionAr: e.target.value })} />}</Field>
        <Field label={t('op.plans.userLimit')} help={t('op.plans.blankUnlimited')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={0} dir="ltr" value={v.userLimit ?? ''} onChange={(e) => setV({ ...v, userLimit: num(e.target.value) })} data-testid="op-plan-users" />}</Field>
        <Field label={t('op.plans.storageGb')} required>{(id) => <Input id={id} type="number" min={0} dir="ltr" value={v.storageGb} onChange={(e) => setV({ ...v, storageGb: num(e.target.value) ?? 0 })} />}</Field>
        <Field label={t('op.plans.aiTokens')}>{(id) => <Input id={id} type="number" min={0} dir="ltr" value={v.aiTokensMonth} onChange={(e) => setV({ ...v, aiTokensMonth: num(e.target.value) ?? 0 })} />}</Field>
        <Field label={t('op.plans.maxFrameworks')} help={t('op.plans.blankUnlimited')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={0} dir="ltr" value={v.maxFrameworks ?? ''} onChange={(e) => setV({ ...v, maxFrameworks: num(e.target.value) })} />}</Field>
        <fieldset className="sm:col-span-2 grid sm:grid-cols-2 gap-2">
          <legend className="label mb-2">{t('op.plans.features')}</legend>
          {FEATURE_KEYS.map((k) => <Checkbox key={k} label={t(`op.feat.${k}`)} checked={v.features[k] === true} onChange={(e) => setV({ ...v, features: { ...v.features, [k]: e.target.checked } })} />)}
        </fieldset>
      </div>
    </Modal>
  );
}
