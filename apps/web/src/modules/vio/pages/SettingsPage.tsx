import { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ExternalLink, Info, Megaphone, Plus, Save, Tags, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Avatar, Button, Card, CardHeader, Checkbox, Field, Input, ScreenState, Switch, TableSkeleton, Tabs, toast } from '@epms/ui';
import { useApiErrorToast } from '../../iam/lib';
import { VIO_KEY } from '../lib';
import type { Category, PersonRef, VioSettings } from '../types';

/**
 * Speak-up settings (M16 §7.6, vio.configure): the reporting channel (anonymity, external reporters, what the reporter sees of the outcome),
 * categories, the intake team that receives new reports, and which fields an ITSM export carries. Every change is audited.
 */
export function SettingsPage() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [sec, setSec] = useState('intake');
  const s = useApiQuery<VioSettings>([...VIO_KEY, 'settings'], '/violations/settings');
  const cats = useApiQuery<{ items: Category[] }>([...VIO_KEY, 'categories', 'all'], '/violations/categories?all=true');
  const people = useApiQuery<{ items: PersonRef[] }>([...VIO_KEY, 'investigators'], '/violations/investigators');
  const [draft, setDraft] = useState<VioSettings | null>(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (s.data) setDraft(s.data); }, [s.data]);

  const save = async (patch: Record<string, unknown>) => {
    setBusy(true);
    try { await api.put('/violations/settings', patch); toast.success(t('vio.set.saved')); await qc.invalidateQueries({ queryKey: VIO_KEY }); }
    catch (e) { onError(e); } finally { setBusy(false); }
  };

  if (s.isError) return s.error.status === 403 ? <ScreenState kind="forbidden" /> : <div className="page"><Card><ScreenState kind="error" traceId={s.error.traceId} onRetry={() => void s.refetch()} /></Card></div>;
  const d = draft;
  return (
    <div className="page" data-testid="vio-settings">
      <div className="page-h">
        <div><h2 className="page-title">{t('nav.speakup-settings')}</h2><p className="page-sub">{t('vio.set.sub')}</p></div>
        <a className="btn btn-secondary btn-sm" href="/speak-up/follow-up" target="_blank" rel="noopener"><ExternalLink className="ic" aria-hidden />{t('vio.set.preview')}</a>
      </div>
      <Card>
        <Tabs label={t('nav.speakup-settings')} value={sec} onChange={setSec}
          items={[{ id: 'intake', label: t('vio.set.s.intake'), testId: 'vio-set-intake' }, { id: 'cats', label: t('vio.set.s.cats'), testId: 'vio-set-cats' }, { id: 'team', label: t('vio.set.s.team'), testId: 'vio-set-team' }]} />
        {!d ? <div className="p-5"><TableSkeleton rows={4} cols={2} /></div>
          : sec === 'intake' ? (
            <div className="p-5 flex flex-col gap-4 max-w-2xl">
              <CardHeader icon={<Megaphone />} title={t('vio.set.s.intake')} />
              <Switch checked={d.anonymousEnabled} onChange={(e) => setDraft({ ...d, anonymousEnabled: e.target.checked })} data-testid="vio-set-anon"
                label={<span><span className="block font-semibold">{t('vio.set.anon')}</span><span className="block text-[12.5px] muted">{t('vio.set.anonD')}</span></span>} />
              <Switch checked={d.reporterSeesOutcome} onChange={(e) => setDraft({ ...d, reporterSeesOutcome: e.target.checked })} data-testid="vio-set-outcome"
                label={<span><span className="block font-semibold">{t('vio.set.outcome')}</span><span className="block text-[12.5px] muted">{t('vio.set.outcomeD')}</span></span>} />
              <Switch checked={d.externalEnabled} onChange={(e) => setDraft({ ...d, externalEnabled: e.target.checked })} data-testid="vio-set-ext"
                label={<span><span className="block font-semibold">{t('vio.set.ext')}</span><span className="block text-[12.5px] muted">{t('vio.set.extD')}</span></span>} />
              <div className="callout text-[13px] flex gap-2"><Info className="ic shrink-0" aria-hidden />{t('vio.set.anonNote')}</div>
              <div>
                <div className="font-semibold text-[13.5px] mb-2">{t('vio.set.itsm')}</div>
                <p className="text-[12.5px] muted mb-2">{d.itsmConfigured ? t('vio.set.itsmD') : t('vio.set.itsmOff')}</p>
                <div className="flex flex-wrap gap-3">{d.availableItsmFields.map((f) => (
                  <Checkbox key={f} label={t(`vio.itsm.${f}`)} checked={d.itsmFields.includes(f)} data-testid={`vio-itsm-${f}`}
                    onChange={(e) => setDraft({ ...d, itsmFields: e.target.checked ? [...d.itsmFields, f] : d.itsmFields.filter((x) => x !== f) })} />
                ))}</div>
              </div>
              <div><Button variant="primary" disabled={busy} data-testid="vio-set-save"
                onClick={() => void save({ anonymousEnabled: d.anonymousEnabled, externalEnabled: d.externalEnabled, reporterSeesOutcome: d.reporterSeesOutcome, itsmFields: d.itsmFields })}>
                <Save className="ic" aria-hidden />{t('vio.set.save')}</Button></div>
            </div>
          ) : sec === 'cats' ? <Categories items={cats.data?.items} loading={cats.isPending} />
          : (
            <div className="p-5 max-w-2xl">
              <CardHeader icon={<Users />} title={t('vio.set.intakeTeam')} />
              <p className="text-[12.5px] muted mb-3">{t('vio.set.intakeTeamD')}</p>
              <ul className="flex flex-col gap-2" data-testid="vio-set-people">{(people.data?.items ?? []).map((p) => (
                <li key={p.id} className="flex items-center gap-2">
                  <Checkbox label={<span className="inline-flex items-center gap-2"><Avatar name={p.name} seed={p.id} size="sm" />{p.name}</span>}
                    checked={d.intakeTeam.some((x) => x.id === p.id)}
                    onChange={(e) => setDraft({ ...d, intakeTeam: e.target.checked ? [...d.intakeTeam, p] : d.intakeTeam.filter((x) => x.id !== p.id) })} />
                </li>
              ))}</ul>
              {d.intakeTeam.length === 0 && <p role="alert" className="text-[13px] c-danger mt-2">{t('vio.set.intakeEmpty')}</p>}
              <Button variant="primary" className="mt-4" disabled={busy || d.intakeTeam.length === 0} data-testid="vio-set-team-save"
                onClick={() => void save({ intakeUserIds: d.intakeTeam.map((x) => x.id) })}><Save className="ic" aria-hidden />{t('vio.set.save')}</Button>
            </div>
          )}
      </Card>
    </div>
  );
}

function Categories({ items, loading }: { items: Category[] | undefined; loading: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [en, setEn] = useState('');
  const [ar, setAr] = useState('');
  const [busy, setBusy] = useState(false);
  const run = async (fn: () => Promise<unknown>) => {
    setBusy(true);
    try { await fn(); toast.success(t('vio.set.saved')); await qc.invalidateQueries({ queryKey: VIO_KEY }); return true; } catch (e) { onError(e); return false; } finally { setBusy(false); }
  };
  return (
    <div className="p-5">
      <CardHeader icon={<Tags />} title={t('vio.set.s.cats')} />
      <p className="text-[12.5px] muted mb-3">{t('vio.set.catsHelp')}</p>
      {loading ? <TableSkeleton rows={4} cols={3} /> : (
        <div className="tbl-wrap"><table className="tbl" data-testid="vio-set-cat-table">
          <thead><tr><th>{t('vio.set.nameEn')}</th><th>{t('vio.set.nameAr')}</th><th>{t('vio.set.active')}</th></tr></thead>
          <tbody>{(items ?? []).map((c) => (
            <tr key={c.id}><td>{c.nameEn}</td><td lang="ar" dir="rtl">{c.nameAr}</td>
              <td><Switch checked={c.active} disabled={busy} aria-label={t('vio.set.activeFor', { name: c.name })} label=""
                onChange={(e) => void run(() => api.put(`/violations/categories/${c.id}`, { nameEn: c.nameEn, nameAr: c.nameAr, active: e.target.checked, sort: c.sort }))} /></td></tr>
          ))}</tbody>
        </table></div>
      )}
      <div className="grid sm:grid-cols-[1fr_1fr_auto] gap-3 items-end mt-4">
        <Field label={t('vio.set.nameEn')}>{(id) => <Input id={id} value={en} maxLength={100} onChange={(e) => setEn(e.target.value)} data-testid="vio-cat-en" />}</Field>
        <Field label={t('vio.set.nameAr')}>{(id) => <Input id={id} lang="ar" dir="rtl" value={ar} maxLength={100} onChange={(e) => setAr(e.target.value)} data-testid="vio-cat-ar" />}</Field>
        <Button disabled={busy || !en.trim() || !ar.trim()} data-testid="vio-cat-add"
          onClick={() => void run(() => api.post('/violations/categories', { nameEn: en.trim(), nameAr: ar.trim(), active: true, sort: (items?.length ?? 0) + 1 })).then((ok) => { if (ok) { setEn(''); setAr(''); } })}>
          <Plus className="ic" aria-hidden />{t('vio.set.addCat')}</Button>
      </div>
    </div>
  );
}
