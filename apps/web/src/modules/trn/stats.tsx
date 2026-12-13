import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { BarChart3, CircleX, Gauge, ListChecks, Plus, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api } from '@epms/api-client';
import { Button, Chip, Drawer, Field, KpiSkeleton, Modal, ScreenState, Textarea, cn, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import { useFmt } from '../adm/components';
import { TRN_KEY, useQuizStats } from './lib';

/** Quiz statistics (M11 §7.5): KPIs, % correct per question with the most-missed highlighted, final failures with "Grant extra attempt". */
export function QuizStatsDrawer({ open, onOpenChange, versionId }: { open: boolean; onOpenChange: (o: boolean) => void; versionId: string }) {
  const { t, i18n } = useTranslation();
  const fmt = useFmt();
  const s = useQuizStats(versionId, i18n.language === 'ar' ? 'ar' : 'en', open);
  const [grant, setGrant] = useState<{ userId: string; name: string } | null>(null);
  const d = s.data;
  const pct = (v: number | null | undefined) => (v == null ? '—' : `${v}%`);
  return (
    <Drawer open={open} onOpenChange={onOpenChange} title={t('trn.s.title')} closeLabel={t('hdr.close')}>
      <div className="flex flex-col gap-5" data-testid="quiz-stats">
        {s.isPending && <KpiSkeleton />}
        {s.error && <ScreenState kind={s.error.status === 403 ? 'forbidden' : 'error'} traceId={s.error.traceId} onRetry={() => void s.refetch()} />}
        {d && (
          <>
            <div className="grid grid-cols-2 gap-3">
              <Kpi icon={<ListChecks className="ic" />} tone="t-navy" label={t('trn.s.attempts')} value={String(d.attempts)} testId="stat-attempts" />
              <Kpi icon={<Users className="ic" />} tone="t-green" label={t('trn.s.passRate')} value={pct(d.passRate)} testId="stat-pass" />
              <Kpi icon={<Gauge className="ic" />} tone="t-sky" label={t('trn.s.average')} value={pct(d.averageScore)} testId="stat-avg" />
              <Kpi icon={<CircleX className="ic" />} tone="t-red" label={t('trn.s.final')} value={String(d.finalFailures)} testId="stat-final" />
            </div>
            <section aria-labelledby="stats-q">
              <h3 id="stats-q" className="font-semibold text-[13.5px] mb-2 flex items-center gap-2"><BarChart3 className="ic muted" aria-hidden />{t('trn.s.perQuestion')}</h3>
              {d.attempts === 0
                ? <p className="text-[12.5px] muted">{t('trn.s.none')}</p>
                : (
                  <ol className="flex flex-col gap-3">
                    {d.questions.map((q, i) => {
                      const missed = q.id === d.mostMissed;
                      const v = q.correctPct ?? 0;
                      return (
                        <li key={q.id} data-testid="stat-q" data-most-missed={missed}>
                          <div className="flex items-start gap-2 text-[12.5px] mb-1">
                            <span className="flex-1"><span className="font-semibold">{`${i + 1}. `}</span>{q.text}</span>
                            {missed && <Chip tone="red" dot={false}>{t('trn.s.mostMissed')}</Chip>}
                            <span className="font-semibold num" dir="ltr">{pct(q.correctPct)}</span>
                          </div>
                          <div className="bar" role="progressbar" aria-label={t('trn.s.correctOf', { n: i + 1 })} aria-valuemin={0} aria-valuemax={100} aria-valuenow={v}>
                            <span className={cn(missed ? 'bg-danger' : v >= d.passMark ? 'bg-success' : '')} style={{ width: `${v}%` }} />
                          </div>
                        </li>
                      );
                    })}
                  </ol>
                )}
            </section>
            <section aria-labelledby="stats-f">
              <h3 id="stats-f" className="font-semibold text-[13.5px] mb-2">{t('trn.s.failures')}</h3>
              {d.failures.length === 0
                ? <p className="text-[12.5px] muted" data-testid="stat-no-failures">{t('trn.s.noFailures')}</p>
                : (
                  <div className="table-wrap"><table className="table">
                    <thead><tr><th scope="col">{t('trn.s.person')}</th><th scope="col">{t('trn.s.lastScore')}</th><th scope="col">{t('trn.s.when')}</th>{d.canGrant && <th scope="col"><span className="sr-only">{t('common.actions')}</span></th>}</tr></thead>
                    <tbody>
                      {d.failures.map((f) => (
                        <tr key={f.userId} data-testid="stat-failure">
                          <td><div className="font-semibold">{f.name}</div>{f.orgUnit && <div className="text-[12px] muted">{f.orgUnit}</div>}</td>
                          <td className="num" dir="ltr">{pct(f.lastScore)}</td>
                          <td className="text-[12.5px]">{fmt.dateTime(f.at)}</td>
                          {d.canGrant && <td className="text-end"><Button size="sm" variant="secondary" icon={<Plus />} onClick={() => setGrant({ userId: f.userId, name: f.name })} data-testid="stat-grant">{t('trn.s.grant')}</Button></td>}
                        </tr>
                      ))}
                    </tbody>
                  </table></div>
                )}
            </section>
          </>
        )}
      </div>
      <GrantModal versionId={versionId} target={grant} onClose={() => setGrant(null)} />
    </Drawer>
  );
}

function Kpi({ icon, tone, label, value, testId }: { icon: React.ReactNode; tone: string; label: string; value: string; testId: string }) {
  return (
    <div className="p-3 rounded-xl border border-[var(--border)]" data-testid={testId}>
      <div className="flex items-center justify-between text-[12px] muted"><span>{label}</span><span className={cn('tile sm', tone)} aria-hidden>{icon}</span></div>
      <div className="text-[22px] font-bold num mt-1" dir="ltr">{value}</div>
    </div>
  );
}

function GrantModal({ versionId, target, onClose }: { versionId: string; target: { userId: string; name: string } | null; onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const short = reason.trim().length < 10;
  const submit = async () => {
    if (!target) return;
    setBusy(true);
    try {
      await api.post(`/trn/versions/${versionId}/users/${target.userId}/extra-attempt`, { reason: reason.trim() });
      toast.success(t('trn.s.granted', { name: target.name }));
      setReason('');
      onClose();
      await qc.invalidateQueries({ queryKey: [...TRN_KEY, 'stats', versionId] });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open={!!target} onOpenChange={(o) => !o && onClose()} title={t('trn.s.grantT')} description={target ? t('trn.s.grantD', { name: target.name }) : undefined} closeLabel={t('hdr.close')}
      footer={<>
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} disabled={short} onClick={() => void submit()} data-testid="grant-confirm">{t('trn.s.grant')}</Button>
      </>}>
      <Field label={t('trn.s.reason')} required help={t('trn.s.reasonHelp')}>
        {(id, desc) => <Textarea id={id} aria-describedby={desc} rows={3} maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} data-testid="grant-reason" />}
      </Field>
    </Modal>
  );
}
