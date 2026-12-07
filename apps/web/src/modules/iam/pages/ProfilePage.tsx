import { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Languages, Laptop, LogOut, MonitorSmartphone, User } from 'lucide-react';
import { applyLang, useTranslation } from '@epms/i18n';
import { api, useApiQuery, type MePreferencesDto } from '@epms/api-client';
import { Avatar, Button, Card, Chip, Field, Input, ScreenState, Select, TableSkeleton, toast } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useDisplayName, useRoleNames, useSession } from '../../../lib/session';
import { applyTheme, type ThemePref } from '../../../lib/theme';
import { useAgo, useApiErrorToast, useBilingual } from '../lib';
import type { SessionDto } from '../types';
import { useProfileSections } from '../slots';

export function ProfilePage() {
  const { t } = useTranslation();
  const { me, refetch } = useSession();
  const L = useBilingual();
  const name = useDisplayName();
  const roleNames = useRoleNames();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const extraSections = useProfileSections();
  const ago = useAgo();
  const sessions = useApiQuery<SessionDto[]>(['me', 'sessions'], '/me/sessions');
  const [prefs, setPrefs] = useState<MePreferencesDto | null>(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (me?.preferences && !prefs) setPrefs(me.preferences); }, [me, prefs]);

  if (!me?.user || !prefs) return <Page><Card><TableSkeleton rows={4} cols={2} /></Card></Page>;
  const u = me.user;
  const dirty = JSON.stringify(prefs) !== JSON.stringify(me.preferences);
  const sso = u.authSource !== 'local';
  const badge = sso ? (u.mfaEnrolled ? t('prof.ssoMfa') : t('prof.sso')) : (u.mfaEnrolled ? t('prof.localMfa') : t('prof.local'));

  const save = async () => {
    setBusy(true);
    try {
      await api.patch('/me/preferences', prefs);
      applyLang(prefs.preferredLanguage);
      applyTheme(prefs.themePref as ThemePref);
      toast.success(t('iam.saved'));
      refetch();
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const revoke = async (s: SessionDto) => {
    try { await api.delete(`/me/sessions/${s.id}`); toast.success(t('prof.signedOutDevice')); await qc.invalidateQueries({ queryKey: ['me', 'sessions'] }); } catch (e) { onError(e); }
  };

  return (
    <Page>
      <div className="max-w-[1100px]">
        <Card className="overflow-hidden">
          <div className="h-24 bg-[#001E2B]" />
          <div className="px-6 pb-5 flex flex-col sm:flex-row sm:items-end gap-4">
            <span className="ring-4 ring-[var(--surface)] rounded-full w-fit -mt-10"><Avatar name={name} seed={me.userId} size="xl" /></span>
            <div className="flex-1 min-w-0">
              <h2 className="text-[22px] font-bold">{name}</h2>
              <div className="muted text-[13.5px]">{[L(u.jobTitleEn, u.jobTitleAr), u.unit ? L(u.unit.en, u.unit.ar) : ''].filter(Boolean).join(' · ')}</div>
            </div>
            <div className="flex flex-wrap gap-2">
              {roleNames.map((r) => <Chip key={r} tone="navy" dot={false}>{r}</Chip>)}
              <Chip tone="green">{badge}</Chip>
            </div>
          </div>
        </Card>

        <Card className="mt-4">
          <div className="card-b flex flex-col gap-6">
            <section>
              <div className="flex items-center gap-3 mb-4"><span className="tile sm t-navy"><User className="ic" aria-hidden /></span><div><h3 className="card-title">{t('prof.personal')}</h3><div className="card-sub">{u.managedByIdp ? t('prof.personalSub') : t('prof.personalLocal')}</div></div></div>
              <div className="grid sm:grid-cols-2 gap-4">
                <Field label={t('prof.nameEn')}>{(id) => <Input id={id} value={u.nameEn} disabled dir="ltr" />}</Field>
                <Field label={t('prof.nameAr')}>{(id) => <Input id={id} value={u.nameAr ?? ''} disabled dir="rtl" />}</Field>
                <Field label={t('prof.email')}>{(id) => <Input id={id} value={u.email} disabled dir="ltr" />}</Field>
                <Field label={t('prof.manager')}>{(id) => <Input id={id} value={L(u.managerNameEn, u.managerNameAr)} disabled />}</Field>
              </div>
              {u.managedByIdp && <p className="help mt-2">{t('prof.hrNote')}</p>}
            </section>
            <div className="divider" />
            <section>
              <div className="flex items-center gap-3 mb-4"><span className="tile sm t-sky"><Languages className="ic" aria-hidden /></span><div><h3 className="card-title">{t('prof.display')}</h3><div className="card-sub">{t('prof.displaySub')}</div></div></div>
              <div className="grid sm:grid-cols-3 gap-4">
                <Field label={t('prof.lang')}>{(id) => <Select id={id} value={prefs.preferredLanguage} onChange={(e) => setPrefs({ ...prefs, preferredLanguage: e.target.value as 'en' | 'ar' })} data-testid="pref-lang"
                  options={[{ value: 'en', label: t('lang.en') }, { value: 'ar', label: t('lang.ar') }]} />}</Field>
                <Field label={t('prof.calendar')}>{(id) => <Select id={id} value={prefs.calendarPref} onChange={(e) => setPrefs({ ...prefs, calendarPref: e.target.value as MePreferencesDto['calendarPref'] })}
                  options={[{ value: 'both', label: t('prof.cal.both') }, { value: 'gregorian', label: t('prof.cal.gregorian') }, { value: 'hijri', label: t('prof.cal.hijri') }]} />}</Field>
                <Field label={t('prof.theme')}>{(id) => <Select id={id} value={prefs.themePref} onChange={(e) => setPrefs({ ...prefs, themePref: e.target.value as ThemePref })}
                  options={[{ value: 'light', label: t('hdr.themeLight') }, { value: 'dark', label: t('hdr.themeDark') }, { value: 'system', label: t('hdr.themeSystem') }]} />}</Field>
              </div>
            </section>
          </div>
          <div className="sticky-bar">
            <span className="text-[12.5px] muted">{dirty ? t('sec.unsaved') : ''}</span>
            <Button variant="primary" disabled={!dirty} loading={busy} onClick={() => void save()} data-testid="pref-save">{t('prof.saveChanges')}</Button>
          </div>
        </Card>

        <Card className="mt-4">
          <div className="card-h"><span className="tile sm t-violet"><MonitorSmartphone className="ic" aria-hidden /></span><div className="flex-1"><h3 className="card-title">{t('prof.sessions')}</h3><div className="card-sub">{t('prof.sessionsSub')}</div></div></div>
          {sessions.isPending ? <TableSkeleton rows={2} cols={3} /> : sessions.error ? <ScreenState kind="error" traceId={sessions.error.traceId} onRetry={() => void sessions.refetch()} /> : sessions.data!.length === 0 ? (
            <ScreenState kind="empty" title={t('prof.sessions')} description={t('prof.noSessions')} />
          ) : (
            <ul data-testid="sessions">
              {sessions.data!.map((s) => (
                <li key={s.id} className="flex flex-wrap items-center gap-4 px-5 py-4 border-t border-[var(--border)]">
                  <span className="tile sm t-slate"><Laptop className="ic" aria-hidden /></span>
                  <div className="flex-1 min-w-[200px]">
                    <div className="font-semibold text-[13.5px]">{s.deviceLabel ?? s.userAgent ?? s.authMethod}</div>
                    <div className="text-[12px] muted"><span dir="ltr">{[s.ip, s.city].filter(Boolean).join(' · ')}</span>{' · '}{ago(s.lastSeenAt)}</div>
                  </div>
                  {s.current ? <Chip tone="green">{t('prof.thisDevice')}</Chip> : <Button size="sm" variant="ghost" icon={<LogOut className="flip-rtl" />} onClick={() => void revoke(s)}>{t('prof.signOut')}</Button>}
                </li>
              ))}
            </ul>
          )}
        </Card>
        {extraSections.map((x) => <x.component key={x.id} />)}
      </div>
    </Page>
  );
}
