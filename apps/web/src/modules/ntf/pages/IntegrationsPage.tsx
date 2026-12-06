import { useEffect, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Check, Copy, Mail, RefreshCw, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { ApiError, api, useApiQuery } from '@epms/api-client';
import { Button, Card, Chip, Field, IconButton, Input, ScreenState, TableSkeleton, toast } from '@epms/ui';
import { SectionMenu, useSection, type SectionDef } from '../../adm/components';
import { fieldErrorsOf } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { NTF_KEY } from '../components';
import { absoluteTime } from '../lib';
import { useSession } from '../../../lib/session';
import type { SenderDomainDto } from '../types';

const SECTIONS = ['email'] as const;
type Section = (typeof SECTIONS)[number];

/**
 * Integrations (Tenant Admin). M07 adds the "Email" section: the tenant's sender domain (INT-03). Connected apps, API clients and webhooks
 * join this menu in M20.
 */
export function IntegrationsPage() {
  const { t } = useTranslation();
  const [section, go] = useSection<Section>('integrations', SECTIONS);
  const domain = useApiQuery<SenderDomainDto>([...NTF_KEY, 'sender-domain'], '/ntf/sender-domain');
  const sections: SectionDef<Section>[] = [{ id: 'email', icon: Mail, tone: 't-teal' }];
  return (
    <div className="page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.integrations')}</h2><p className="page-sub">{t('ntf.int.sub')}</p></div></div>
      <div className="grid grid-cols-1 lg:grid-cols-[250px_1fr] gap-4 items-start">
        <SectionMenu sections={sections} value={section} onChange={go} label={t('nav.integrations')} prefix="ntf.int.s" />
        <div className="min-w-0">
          {domain.isPending ? <Card><TableSkeleton rows={4} cols={2} /></Card> : domain.error ? (
            <Card><ScreenState kind="error" traceId={domain.error.traceId} onRetry={() => void domain.refetch()} /></Card>
          ) : <SenderDomainCard value={domain.data!} />}
        </div>
      </div>
    </div>
  );
}

function StatusChip({ ok, label }: { ok: boolean; label: string }) {
  const { t } = useTranslation();
  return (
    <Chip tone={ok ? 'green' : 'grey'} dot={false} icon={ok ? <Check /> : <X />} data-testid={`chip-${label.toLowerCase()}`}>
      {label}<span className="sr-only">{` ${ok ? t('ntf.int.ok') : t('ntf.int.notOk')}`}</span>
    </Chip>
  );
}

function SenderDomainCard({ value }: { value: SenderDomainDto }) {
  const { t, i18n } = useTranslation();
  const { me } = useSession();
  const qc = useQueryClient();
  const errToast = useApiErrorToast();
  const [domain, setDomain] = useState(value.domain ?? '');
  const [error, setError] = useState<string | undefined>();
  const [busy, setBusy] = useState<'save' | 'verify' | null>(null);
  useEffect(() => { setDomain(value.domain ?? ''); }, [value.domain]);
  const dirty = domain.trim().toLowerCase() !== (value.domain ?? '');

  const store = (dto: SenderDomainDto) => qc.setQueryData([...NTF_KEY, 'sender-domain'], dto);
  const save = async () => {
    setBusy('save'); setError(undefined);
    try {
      store((await api.put<SenderDomainDto>('/ntf/sender-domain', { domain: domain.trim() })).data);
      toast.success(t('toast.saved'));
    } catch (e) {
      const fe = fieldErrorsOf(e);
      if (fe?.domain) setError(fe.domain); else if (e instanceof ApiError && e.status === 422) setError(e.message); else errToast(e);
    } finally { setBusy(null); }
  };
  const verify = async () => {
    setBusy('verify');
    try {
      const res = await api.post<SenderDomainDto>('/ntf/sender-domain/verify');
      store(res);
      if (res.verifiedAt) toast.success(t('ntf.int.verified')); else toast.info(t('ntf.int.notVerified'));
    } catch (e) { errToast(e); } finally { setBusy(null); }
  };
  const copy = async (text: string) => {
    try { await navigator.clipboard.writeText(text); toast.success(t('ntf.int.copied')); } catch { /* clipboard blocked */ }
  };

  return (
    <Card data-testid="sender-domain">
      <div className="card-h">
        <span className="tile t-teal" aria-hidden><Mail className="ic" /></span>
        <div className="flex-1 min-w-0"><h3 className="card-title">{t('ntf.int.email')}</h3><p className="card-sub">{t('ntf.int.emailD')}</p></div>
        {value.domain && <div className="flex gap-1.5"><StatusChip ok={value.spfOk} label="SPF" /><StatusChip ok={value.dkimOk} label="DKIM" /></div>}
      </div>
      <div className="card-b flex flex-col gap-4">
        <form className="flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); if (dirty) void save(); }}>
          <div className="flex-1 min-w-[220px]">
            <Field label={t('ntf.int.domain')} error={error} help={t('ntf.int.domainHelp')}>
              {(id, describedBy) => <Input id={id} aria-describedby={describedBy} dir="ltr" placeholder="nour.sa" value={domain} invalid={!!error}
                onChange={(e) => { setDomain(e.target.value); setError(undefined); }} data-testid="domain-input" />}
            </Field>
          </div>
          <Button type="submit" variant="primary" loading={busy === 'save'} disabled={!dirty || !domain.trim()} data-testid="domain-save">{t('common.save')}</Button>
        </form>

        <div className="rounded-xl bg-[var(--surface-2)] p-3 text-[13px]">
          <span className="muted">{t('ntf.int.from')}{': '}</span><span className="font-semibold" dir="ltr" data-testid="from-address">{value.fromAddress}</span>
          {value.verifiedAt
            ? <div className="text-[12px] muted mt-1">{t('ntf.int.verifiedAt', { when: absoluteTime(value.verifiedAt, i18n.language, me?.tenant.timeZone) })}</div>
            : value.domain && <div className="text-[12px] muted mt-1">{t('ntf.int.fallback')}</div>}
        </div>

        {value.records.length > 0 && (
          <div>
            <div className="font-semibold text-[13.5px] mb-2">{t('ntf.int.records')}</div>
            <div className="tbl-wrap rounded-xl border border-[var(--border)]">
              <table className="tbl">
                <caption className="sr-only">{t('ntf.int.records')}</caption>
                <thead><tr><th scope="col">{t('ntf.int.type')}</th><th scope="col">{t('ntf.int.host')}</th><th scope="col">{t('ntf.int.value')}</th><th scope="col"><span className="sr-only">{t('ntf.int.copy')}</span></th></tr></thead>
                <tbody>
                  {value.records.map((r) => (
                    <tr key={r.type + r.host}>
                      <td><span className="tag font-mono">{r.type}</span></td>
                      <td><span className="font-mono text-[12px]" dir="ltr">{r.host}</span></td>
                      <td><span className="font-mono text-[12px] break-all" dir="ltr">{r.value}</span></td>
                      <td><IconButton label={t('ntf.int.copyValue', { type: r.type })} onClick={() => void copy(r.value)}><Copy /></IconButton></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {value.checkedAt && !value.verifiedAt && <p className="text-[12px] muted mt-2">{t('ntf.int.checkedAt', { when: absoluteTime(value.checkedAt, i18n.language, me?.tenant.timeZone) })}</p>}
          </div>
        )}
        {!value.domain && <ScreenState kind="empty" className="!py-4" title={t('ntf.int.none')} description={t('ntf.int.noneD')} />}
      </div>
      {value.domain && (
        <div className="sticky-bar justify-end">
          <Button variant="secondary" icon={<RefreshCw />} loading={busy === 'verify'} onClick={() => void verify()} data-testid="domain-verify">{t('ntf.int.verify')}</Button>
        </div>
      )}
    </Card>
  );
}
