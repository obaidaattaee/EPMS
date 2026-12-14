import { useEffect, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { ChevronRight, Grid3x3, Lock, PenLine, Plus, Route, Scale, Timer, Trash2 } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, Field, Input, Modal, ScreenState, Select, Switch, TableSkeleton, Tag, toast } from '@epms/ui';
import { useApiErrorToast, useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { EXC_KEY, ExcRiskMatrix, RISK_LEVELS, RiskChip, RiskLegend } from '../lib';
import type { ExcSettings, RiskLevel, RoutingRule, RulesView } from '../types';

interface DraftRule { documentTypeCode: string | null; riskLevel: RiskLevel; templateId: string }
const MAX_MONTHS = 12;

/**
 * Exception rules (M14 §7.5, EXC-02/04, BR-09): routing rules (risk level and document type → approval template; type-specific rules win),
 * maximum duration, expiry reminder offsets, renewal, and the SoD policy (read-only here, owned by Security). Needs config.documents.
 */
export function ExceptionRulesPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const rules = useApiQuery<RulesView>([...EXC_KEY, 'rules'], '/exceptions/routing-rules');
  const settings = useApiQuery<ExcSettings>([...EXC_KEY, 'settings'], '/exceptions/settings');
  const [editing, setEditing] = useState<{ index: number | null; rule: DraftRule } | null>(null);
  const [maxMonths, setMaxMonths] = useState(MAX_MONTHS);
  const [reminders, setReminders] = useState('30');
  const [allowRenewal, setAllowRenewal] = useState(true);
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});

  useEffect(() => {
    if (!settings.data) return;
    setMaxMonths(settings.data.maxMonths);
    setReminders(settings.data.expiryReminderDays.join(', '));
    setAllowRenewal(settings.data.allowRenewal);
  }, [settings.data]);

  const canEdit = !!rules.data?.canEdit;
  const saveRules = async (next: DraftRule[]) => {
    try {
      await api.put('/exceptions/routing-rules', { rules: next });
      toast.success(t('exc.rules.saved'));
      void qc.invalidateQueries({ queryKey: [...EXC_KEY, 'rules'] });
      return true;
    } catch (err) { onError(err); return false; }
  };
  const asDraft = (r: RoutingRule): DraftRule => ({ documentTypeCode: r.documentTypeCode, riskLevel: r.riskLevel, templateId: r.templateId });
  const current = (rules.data?.rules ?? []).map(asDraft);
  const fallbackCount = (level: RiskLevel) => current.filter((r) => r.riskLevel === level && !r.documentTypeCode).length;

  const saveSettings = async () => {
    const days = reminders.split(/[,،\s]+/).filter(Boolean).map(Number);
    const e: Record<string, string> = {};
    if (!Number.isInteger(maxMonths) || maxMonths < 1 || maxMonths > MAX_MONTHS) e.maxMonths = t('exc.rules.err.max');
    if (!days.length || days.some((d) => !Number.isInteger(d) || d < 1 || d > 365)) e.reminders = t('exc.rules.err.reminders');
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      await api.put('/exceptions/settings', { maxMonths, expiryReminderDays: days, allowRenewal });
      toast.success(t('exc.rules.saved'));
      void qc.invalidateQueries({ queryKey: EXC_KEY });
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) setErrors({ maxMonths: err.fieldErrors.MaxMonths?.[0] ?? err.fieldErrors.maxMonths?.[0] ?? '', reminders: err.fieldErrors.ExpiryReminderDays?.[0] ?? err.fieldErrors.expiryReminderDays?.[0] ?? '' });
      onError(err);
    } finally { setBusy(false); }
  };

  return (
    <div className="page max-w-[1280px]" data-testid="exc-rules">
      <div className="page-h"><div><h2 className="page-title">{t('nav.exception-rules')}</h2><p className="page-sub">{t('exc.rules.sub')}</p></div></div>
      <div className="grid grid-cols-1 xl:grid-cols-[1fr_340px] gap-4">
        <Card className="min-w-0">
          <CardHeader icon={<Route />} title={t('exc.rules.routing')} subtitle={t('exc.rules.routingD')}
            actions={canEdit && rules.data?.templates.length ? <Button size="sm" onClick={() => setEditing({ index: null, rule: { documentTypeCode: null, riskLevel: 'low', templateId: rules.data!.templates[0]!.id } })} data-testid="exc-add-rule"><Plus className="ic" aria-hidden />{t('exc.rules.add')}</Button> : undefined} />
          {rules.isPending ? <TableSkeleton rows={4} cols={5} />
            : rules.error ? <ScreenState kind={rules.error.status === 403 ? 'forbidden' : 'error'} traceId={rules.error.traceId} onRetry={() => void rules.refetch()} />
            : rules.data.rules.length === 0 ? <ScreenState kind="empty" title={t('exc.rules.empty')} />
            : (
              <div className="tbl-wrap">
                <table className="tbl" data-testid="exc-rules-table">
                  <thead><tr><th>#</th><th>{t('exc.f.risk')}</th><th>{t('exc.rules.type')}</th><th>{t('exc.rules.chain')}</th><th className="hidden md:table-cell">{t('exc.rules.template')}</th><th><span className="sr-only">{t('common.actions')}</span></th></tr></thead>
                  <tbody>
                    {rules.data.rules.map((r, n) => {
                      const lastFallback = !r.documentTypeCode && fallbackCount(r.riskLevel) === 1;
                      return (
                        <tr key={r.id} data-testid="exc-rule" data-risk={r.riskLevel} data-type={r.documentTypeCode ?? '*'}>
                          <td className="muted num">{n + 1}</td>
                          <td><RiskChip level={r.riskLevel} /></td>
                          <td><Tag>{r.documentTypeCode ?? t('exc.rules.anyType')}</Tag></td>
                          <td className="!whitespace-normal"><div className="flex flex-wrap items-center gap-1">
                            {r.steps.map((s, j) => <span key={j} className="inline-flex items-center gap-1"><Tag>{L(s.nameEn, s.nameAr)}</Tag>{j < r.steps.length - 1 && <ChevronRight className="ic muted flip-rtl" aria-hidden />}</span>)}
                          </div></td>
                          <td className="hidden md:table-cell"><Link to="/workflows/$id" params={{ id: r.templateId }} className="link">{L(r.templateNameEn, r.templateNameAr)}</Link></td>
                          <td>{canEdit && <div className="actions">
                            <button type="button" className="icon-btn" aria-label={t('common.edit')} onClick={() => setEditing({ index: n, rule: asDraft(r) })} data-testid="exc-edit-rule"><PenLine className="ic" aria-hidden /></button>
                            <button type="button" className="icon-btn danger" aria-label={t('common.delete')} disabled={lastFallback} title={lastFallback ? t('exc.rules.fallbackLocked') : undefined}
                              onClick={() => void saveRules(current.filter((_, k) => k !== n))} data-testid="exc-delete-rule"><Trash2 className="ic" aria-hidden /></button>
                          </div>}</td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
                <div className="px-5 py-3 text-[12.5px] muted border-t border-[var(--border)]">{t('exc.rules.order')}</div>
              </div>
            )}
        </Card>
        <Card className="self-start">
          <CardHeader icon={<Grid3x3 />} title={t('exc.matrix.title')} subtitle={t('exc.rules.matrixD')} />
          <div className="card-b"><ExcRiskMatrix showScore /><RiskLegend /></div>
        </Card>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4 mt-4">
        <Card>
          <CardHeader icon={<Timer />} title={t('exc.rules.limits')} subtitle={t('exc.rules.limitsD')} actions={<Tag>{t('exc.rules.limitsRef')}</Tag>} />
          <div className="card-b flex flex-col gap-4">
            {settings.isPending ? <TableSkeleton rows={3} cols={2} /> : <>
              <div className="grid sm:grid-cols-2 gap-4">
                <Field label={t('exc.rules.maxDur')} required error={errors.maxMonths} help={t('exc.rules.maxHelp')}>
                  {(id, d) => <div className="flex items-center gap-2"><Input id={id} aria-describedby={d} type="number" min={1} max={MAX_MONTHS} className="num" value={maxMonths} disabled={!settings.data?.canEdit}
                    invalid={!!errors.maxMonths} onChange={(e) => setMaxMonths(Number(e.target.value))} data-testid="exc-max-months" /><span className="muted text-[13px]">{t('exc.rules.monthsUnit')}</span></div>}
                </Field>
                <Field label={t('exc.rules.remind')} required error={errors.reminders} help={t('exc.rules.remindHelp')}>
                  {(id, d) => <div className="flex items-center gap-2"><Input id={id} aria-describedby={d} className="num" dir="ltr" value={reminders} disabled={!settings.data?.canEdit}
                    invalid={!!errors.reminders} onChange={(e) => setReminders(e.target.value)} data-testid="exc-reminders" /><span className="muted text-[13px]">{t('exc.rules.daysBefore')}</span></div>}
                </Field>
              </div>
              <Switch label={t('exc.rules.allowRenewal')} checked={allowRenewal} disabled={!settings.data?.canEdit} onChange={(e) => setAllowRenewal(e.target.checked)} data-testid="exc-allow-renewal" />
              <div className="flex items-center gap-3 text-[13px]"><Lock className="ic muted" aria-hidden /><span><span className="font-semibold">{t('exc.rules.autoClose')}</span> <span className="muted">{t('exc.rules.autoCloseRef')}</span></span></div>
              {settings.data?.canEdit && (
                <div className="flex items-center justify-between gap-3 pt-2 border-t border-[var(--border)]">
                  <span className="text-[12.5px] muted">{settings.data.updatedAt ? t('exc.rules.updated', { at: fmt.dateTime(settings.data.updatedAt) }) : ''}</span>
                  <Button onClick={() => void saveSettings()} disabled={busy} data-testid="exc-save-settings">{t('common.save')}</Button>
                </div>
              )}
            </>}
          </div>
        </Card>
        <Card>
          <CardHeader icon={<Scale />} title={t('exc.rules.sod')} subtitle={t('exc.rules.sodD')} />
          <div className="card-b flex flex-col divide-y divide-[var(--border)]">
            {(['self', 'lineManager', 'policy'] as const).map((k) => (
              <div key={k} className="flex items-start gap-3 py-3 first:pt-0 last:pb-0" data-testid="exc-sod-row">
                <span className="flex-1"><span className="block text-[13.5px] font-semibold">{t(`exc.rules.sod.${k}`)}</span><span className="block text-[12px] muted mt-0.5">{t(`exc.rules.sod.${k}D`)}</span></span>
                {k === 'policy'
                  ? <Chip tone={settings.data?.sodPolicyOn ? 'green' : 'amber'} data-testid="exc-sod-policy">{t(settings.data?.sodPolicyOn ? 'exc.rules.on' : 'exc.rules.off')}</Chip>
                  : <Chip tone="outline" dot={false} icon={<Lock className="ic" />}>{t('exc.rules.locked')}</Chip>}
              </div>
            ))}
            <p className="pt-3 text-[12px] muted">{t('exc.rules.sodWhere')} <Link to="/$page" params={{ page: 'security' }} className="link">{t('nav.security')}</Link></p>
          </div>
        </Card>
      </div>

      {editing && rules.data && (
        <RuleModal rules={rules.data} initial={editing.rule} title={t(editing.index === null ? 'exc.rules.add' : 'exc.rules.edit')} onClose={() => setEditing(null)}
          onSave={async (r) => {
            const next = editing.index === null ? [...current, r] : current.map((x, k) => (k === editing.index ? r : x));
            if (await saveRules(next)) setEditing(null);
          }} />
      )}
    </div>
  );
}

function RuleModal({ rules, initial, title, onClose, onSave }: { rules: RulesView; initial: DraftRule; title: string; onClose: () => void; onSave: (r: DraftRule) => Promise<void> }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const [r, setR] = useState(initial);
  const [busy, setBusy] = useState(false);
  const tpl = rules.templates.find((x) => x.id === r.templateId);
  return (
    <Modal open onOpenChange={(o) => { if (!o) onClose(); }} title={title} description={t('exc.rules.addD')} closeLabel={t('hdr.close')}
      footer={<><Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button onClick={async () => { setBusy(true); try { await onSave(r); } finally { setBusy(false); } }} disabled={busy} data-testid="exc-rule-save">{t('common.save')}</Button></>}>
      <div className="flex flex-col gap-4" data-testid="exc-rule-form">
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('exc.f.risk')} required>
            {(id) => <Select id={id} value={r.riskLevel} onChange={(e) => setR({ ...r, riskLevel: e.target.value as RiskLevel })} data-testid="exc-rule-risk"
              options={RISK_LEVELS.map((l) => ({ value: l, label: t(`exc.risk.${l}`) }))} />}
          </Field>
          <Field label={t('exc.rules.type')}>
            {(id) => <Select id={id} value={r.documentTypeCode ?? ''} onChange={(e) => setR({ ...r, documentTypeCode: e.target.value || null })} data-testid="exc-rule-type"
              options={[{ value: '', label: t('exc.rules.anyType') }, ...rules.types.map((x) => ({ value: x.code, label: `${x.code} — ${L(x.nameEn, x.nameAr)}` }))]} />}
          </Field>
        </div>
        <Field label={t('exc.rules.template')} required help={tpl ? tpl.steps.map((s) => L(s.nameEn, s.nameAr)).join(' → ') : t('exc.rules.templateHelp')}>
          {(id, d) => <Select id={id} aria-describedby={d} value={r.templateId} onChange={(e) => setR({ ...r, templateId: e.target.value })} data-testid="exc-rule-template"
            options={rules.templates.map((x) => ({ value: x.id, label: L(x.nameEn, x.nameAr) }))} />}
        </Field>
      </div>
    </Modal>
  );
}
