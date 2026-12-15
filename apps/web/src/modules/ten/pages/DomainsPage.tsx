import { useState } from 'react';
import { Check, Copy, Globe, Link2, Trash2, Users } from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, Field, IconButton, Input, Modal, ScreenState, toast } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useApiErrorToast } from '../../iam/lib';
import { isDomain, TEN_KEY } from '../lib';
import type { DomainStatus, Domains, MyTenant } from '../types';
import { useSwitchTenant } from '../TenantSwitch';

const TONE: Record<DomainStatus, 'amber' | 'sky' | 'green' | 'red'> = { pending_dns: 'amber', issuing: 'sky', active: 'green', failed: 'red' };

async function copy(text: string, done: string) {
  try { await navigator.clipboard.writeText(text); toast.success(done); } catch { /* clipboard blocked */ }
}

/** Domains (M19 §7.2 j, TEN-07): the platform subdomain, a custom domain with DNS records and a managed certificate, and the organization switcher (IAM-09). */
export function DomainsPage() {
  const { t } = useTranslation();
  const q = useApiQuery<Domains>([...TEN_KEY, 'domains'], '/tenant/domains', { refetchInterval: (query) => (query.state.data?.customDomainStatus === 'pending_dns' || query.state.data?.customDomainStatus === 'issuing' ? 15_000 : false) });
  return (
    <Page title={t('nav.domains')} subtitle={t('ten.dom.sub')}>
      {q.isPending ? <Card><ScreenState kind="loading" /></Card>
        : q.error || !q.data ? <Card><ScreenState kind="error" traceId={q.error?.traceId} onRetry={() => void q.refetch()} /></Card>
          : (
            <div className="grid grid-cols-1 xl:grid-cols-[1fr_360px] gap-4" data-testid="ten-domains">
              <div className="flex flex-col gap-4 min-w-0">
                <Card>
                  <CardHeader icon={<Globe />} title={t('ten.dom.subT')} subtitle={t('ten.dom.subD')} actions={<Chip tone="green">{t('ten.dom.st.active')}</Chip>} />
                  <div className="card-b flex flex-wrap items-center gap-3">
                    <span className="font-mono text-[15px] font-semibold ltr" data-testid="ten-dom-host">{`https://${q.data.host}`}</span>
                    <IconButton label={t('ten.dom.copy')} onClick={() => void copy(`https://${q.data.host}`, t('ten.dom.copied'))}><Copy /></IconButton>
                    <span className="text-[12.5px] muted">{t('ten.dom.subNote')}</span>
                  </div>
                </Card>
                <CustomDomainCard d={q.data} />
              </div>
              <SwitcherCard />
            </div>
          )}
    </Page>
  );
}

function CustomDomainCard({ d }: { d: Domains }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [domain, setDomain] = useState('');
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  const [removing, setRemoving] = useState(false);
  const set = (next: Domains) => qc.setQueryData([...TEN_KEY, 'domains'], next);
  const run = async (fn: () => Promise<Domains>, okKey?: string) => {
    setBusy(true);
    try { set(await fn()); if (okKey) toast.success(t(okKey)); } catch (e) { onError(e); } finally { setBusy(false); }
  };
  const invalid = touched && !isDomain(domain);
  const status = d.customDomainStatus;
  return (
    <Card data-testid="ten-dom-custom">
      <CardHeader icon={<Link2 />} tone="t-green" title={t('ten.dom.cdT')} subtitle={t('ten.dom.cdD')}
        actions={status && <Chip tone={TONE[status]} data-testid="ten-dom-status" data-status={status}>{t(`ten.dom.st.${status}`)}</Chip>} />
      <div className="card-b flex flex-col gap-4">
        {!d.customDomain ? (
          <form className="flex flex-col sm:flex-row gap-3 sm:items-end max-w-xl" onSubmit={(e) => { e.preventDefault(); setTouched(true); if (isDomain(domain)) void run(() => api.put<Domains>('/tenant/custom-domain', { domain: domain.trim().toLowerCase() }).then((r) => r.data)); }}>
            <div className="flex-1">
              <Field label={t('ten.dom.domain')} required help={t('ten.dom.domainHelp')} error={invalid ? t('ten.dom.domainErr') : undefined}>
                {(id, desc) => <Input id={id} aria-describedby={desc} dir="ltr" value={domain} onChange={(e) => setDomain(e.target.value)} placeholder="policies.yourcompany.com" invalid={invalid} data-testid="ten-dom-input" />}
              </Field>
            </div>
            <Button type="submit" disabled={busy} data-testid="ten-dom-add">{t('ten.dom.add')}</Button>
          </form>
        ) : (
          <>
            <div className="flex flex-wrap items-center gap-3"><span className="font-mono text-[14px] font-semibold ltr" data-testid="ten-dom-name">{d.customDomain}</span></div>
            {status !== 'active' && (
              <>
                <p className="text-[13.5px] text-2">{t('ten.dom.dnsIntro')}</p>
                <div className="tbl-wrap border border-[var(--border)] rounded-lg">
                  <table className="tbl" data-testid="ten-dom-records">
                    <thead><tr><th scope="col">{t('ten.dom.type')}</th><th scope="col">{t('ten.dom.host')}</th><th scope="col">{t('ten.dom.value')}</th><th scope="col"><span className="sr-only">{t('ten.dom.copy')}</span></th></tr></thead>
                    <tbody>
                      {d.records.map((r) => (
                        <tr key={`${r.type}-${r.name}`}>
                          <td><span className="tag ltr">{r.type}</span></td>
                          <td><span className="font-mono text-[12px] ltr">{r.name}</span></td>
                          <td className="max-w-[340px]"><span className="font-mono text-[12px] ltr truncate block" title={r.value}>{r.value}</span></td>
                          <td><IconButton label={t('ten.dom.copyValue', { type: r.type })} onClick={() => void copy(r.value, t('ten.dom.copied'))}><Copy /></IconButton></td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                <p className="text-[12px] muted">{t('ten.dom.dnsTtl')}</p>
              </>
            )}
            {status === 'failed' && d.failureReason && <p className="text-[13px] c-danger" role="alert" data-testid="ten-dom-failure">{t('ten.dom.failed', { reason: d.failureReason })}</p>}
            {status === 'active' && <p className="text-[13px] flex items-center gap-2"><Check className="ic c-success" aria-hidden />{t('ten.dom.live', { domain: d.customDomain })}</p>}
            <div className="flex gap-2 flex-wrap">
              {status !== 'active' && <Button disabled={busy} onClick={() => void run(() => api.post<Domains>('/tenant/custom-domain/verify'), 'ten.dom.verifying')} data-testid="ten-dom-verify">{t('ten.dom.verify')}</Button>}
              <Button variant="danger" icon={<Trash2 />} onClick={() => setRemoving(true)} data-testid="ten-dom-remove">{t('ten.dom.remove')}</Button>
            </div>
          </>
        )}
      </div>
      <Modal open={removing} onOpenChange={setRemoving} title={t('ten.dom.removeT')} description={t('ten.dom.removeD', { domain: d.customDomain ?? '' })} closeLabel={t('common.cancel')}
        footer={<><Button variant="ghost" onClick={() => setRemoving(false)}>{t('common.cancel')}</Button>
          <Button variant="danger" disabled={busy} onClick={() => void run(() => api.delete<Domains>('/tenant/custom-domain'), 'ten.dom.removed').then(() => setRemoving(false))} data-testid="ten-dom-remove-confirm">{t('ten.dom.remove')}</Button></>} />
    </Card>
  );
}

/** IAM-09: organizations where the same sign-in identity is a member. Switching keeps the platform session; each tenant's own roles apply. */
export function SwitcherCard() {
  const { t, i18n } = useTranslation();
  const ar = i18n.language === 'ar';
  const q = useApiQuery<MyTenant[]>([...TEN_KEY, 'my-tenants'], '/me/tenants', { staleTime: 300_000 });
  const switchTo = useSwitchTenant();
  return (
    <Card className="h-fit" data-testid="ten-switcher">
      <CardHeader icon={<Users />} tone="t-violet" title={t('ten.dom.orgsT')} subtitle={t('ten.dom.orgsD')} />
      {q.isPending ? <ScreenState kind="loading" /> : q.error ? <ScreenState kind="error" onRetry={() => void q.refetch()} traceId={q.error.traceId} /> : (
        <ul className="p-2">
          {(q.data ?? []).map((o) => (
            <li key={o.slug} className="flex items-center gap-3 p-3 rounded-xl" data-testid="ten-org" data-current={o.current}>
              <span className="tile sm t-navy font-bold text-[12px]" aria-hidden>{(ar ? o.nameAr : o.nameEn).slice(0, 1)}</span>
              <span className="min-w-0 flex-1"><span className="block font-semibold text-[13.5px] truncate">{ar && o.nameAr ? o.nameAr : o.nameEn}</span><span className="block text-[11.5px] muted"><span className="ltr">{new URL(o.url).host}</span></span></span>
              {o.current ? <Chip tone="green">{t('ten.dom.current')}</Chip> : <Button size="sm" variant="secondary" onClick={() => void switchTo(o.slug)}>{t('ten.dom.switch')}</Button>}
            </li>
          ))}
        </ul>
      )}
      <p className="px-4 pb-4 text-[12px] muted">{t('ten.dom.orgsNote')}</p>
    </Card>
  );
}
