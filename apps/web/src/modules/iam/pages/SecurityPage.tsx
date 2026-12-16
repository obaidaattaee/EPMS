import { useEffect, useMemo, useState } from 'react';
import { useNavigate, useSearch } from '@tanstack/react-router';
import { useQueryClient } from '@tanstack/react-query';
import { Globe, Headset, KeyRound, Lock, PenLine, Plus, ShieldCheck, Trash2, UserRound, X } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, ApiError, useApiQuery } from '@epms/api-client';
import {
  Button, Callout, Card, CardHeader, Chip, Field, IconButton, Input, Modal, RadioCards, ScreenState, Select, Stepper, Switch, TableSkeleton, Textarea, toast, cn,
} from '@epms/ui';
import { Page } from '../../../pages/system';
import { perm } from '@epms/permissions';
import { useSession } from '../../../lib/session';
import { OperatorAccessSection } from '../../ten/OperatorAccessSection';
import { ScimCard } from '../../int/sections/ScimCard';
import { manageRule as integrationsRule } from '../../int/lib';
import { policyErrorText, policyFieldErrors, policyServerErrors, useApiErrorToast, useBilingual, type PolicyNumericField } from '../lib';
import type { GroupRoleMapping, IdpDto, RoleDto, SaveIdpRequest, SaveSecurityPolicyRequest, SecurityPolicyDto } from '../types';

const SECTIONS = [
  { id: 'idp', icon: KeyRound, tone: 't-navy' },
  { id: 'mfa', icon: Lock, tone: 't-green' },
  { id: 'sess', icon: Globe, tone: 't-sky' },
  { id: 'op', icon: Headset, tone: 't-gold' },
] as const;
type Section = (typeof SECTIONS)[number]['id'];

export function SecurityPage() {
  const { t } = useTranslation();
  const search = useSearch({ strict: false }) as { section?: string };
  const navigate = useNavigate();
  const { can } = useSession();
  const visible = SECTIONS.filter((s) => s.id !== 'op' || can(perm('operator_access.approve')));
  const section: Section = (visible.find((s) => s.id === search.section)?.id ?? 'idp');
  const go = (id: Section) => void navigate({ to: '/$page', params: { page: 'security' }, search: { section: id }, replace: true });

  return (
    <Page title={t('sec.title')} subtitle={t('sec.sub')}>
      <div className="grid grid-cols-1 lg:grid-cols-[250px_1fr] gap-4">
        <nav className="secmenu" aria-label={t('sec.menu')}>
          {visible.map((s) => {
            const Icon = s.icon;
            return (
              <a key={s.id} href={`?section=${s.id}`} className={cn(section === s.id && 'on')} aria-current={section === s.id ? 'page' : undefined}
                onClick={(e) => { e.preventDefault(); go(s.id); }} data-section={s.id}>
                <span className={cn('tile sm', s.tone)}><Icon className="ic" aria-hidden /></span>
                <span className="min-w-0"><span className="t block">{t(`sec.menu.${s.id}`)}</span><span className="d block">{t(`sec.menu.${s.id}D`)}</span></span>
              </a>
            );
          })}
        </nav>
        <div className="min-w-0">
          {section === 'idp' && <IdpSection />}
          {section === 'idp' && can(integrationsRule) && <ScimCard />}
          {(section === 'mfa' || section === 'sess') && <PolicySection section={section} />}
          {section === 'op' && (can(perm('operator_access.approve')) ? <OperatorAccessSection /> : <Card><ScreenState kind="forbidden" homeHref="/tasks" /></Card>)}
        </div>
      </div>
    </Page>
  );
}

function IdpSection() {
  const { t, i18n } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const idps = useApiQuery<IdpDto[]>(['iam', 'idps'], '/iam/idps');
  const policy = useApiQuery<SecurityPolicyDto>(['iam', 'security'], '/iam/security-policy');
  const [editing, setEditing] = useState<IdpDto | 'new' | null>(null);
  const [disabling, setDisabling] = useState<IdpDto | null>(null);
  const [busy, setBusy] = useState(false);

  const disable = async () => {
    if (!disabling) return;
    setBusy(true);
    try { await api.post(`/iam/idps/${disabling.id}/disable`); toast.success(t('sec.idp.disabled')); setDisabling(null); await qc.invalidateQueries({ queryKey: ['iam', 'idps'] }); }
    catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Card data-testid="idp-section">
      <CardHeader icon={<KeyRound />} title={t('sec.idp.title')} subtitle={t('sec.idp.sub')}
        actions={<Button variant="primary" size="sm" icon={<Plus />} onClick={() => setEditing('new')} data-testid="idp-add">{t('sec.idp.add')}</Button>} />
      {idps.isPending ? <TableSkeleton rows={2} cols={2} /> : idps.error ? <ScreenState kind="error" traceId={idps.error.traceId} onRetry={() => void idps.refetch()} /> : (
        <div className="card-b grid xl:grid-cols-2 gap-3">
          {idps.data!.map((p) => (
            <div key={p.id} className="p-4 rounded-2xl border border-[var(--border)]" data-idp={p.keycloakAlias}>
              <div className="flex items-center gap-3">
                <span className="tile t-navy"><ShieldCheck className="ic" aria-hidden /></span>
                <div className="flex-1 min-w-0"><div className="font-bold truncate">{p.displayName}</div><div className="text-[12px] muted uppercase" dir="ltr">{p.kind}{p.withScim ? ' · SCIM' : ''}</div></div>
                <Chip tone={p.status === 'active' ? 'green' : 'slate'}>{p.status === 'active' ? t('sec.idp.active') : t('sec.idp.off')}</Chip>
              </div>
              <div className="grid grid-cols-2 gap-2 mt-3 text-[12px]">
                <div className="p-2 rounded-lg bg-[var(--surface-2)]"><div className="muted">{t('sec.idp.users')}</div><b>{p.users}</b></div>
                <div className="p-2 rounded-lg bg-[var(--surface-2)]"><div className="muted">{t('sec.idp.cert')}</div><b className={cn(p.certExpiresAt && new Date(p.certExpiresAt).getTime() - Date.now() < 14 * 86_400_000 && 'c-danger')} data-testid="idp-cert">{p.certExpiresAt ? new Date(p.certExpiresAt).toLocaleDateString(i18n.language) : '—'}</b></div>
              </div>
              <div className="flex gap-2 mt-3">
                <Button size="sm" icon={<PenLine />} onClick={() => setEditing(p)}>{t('sec.idp.edit')}</Button>
                {p.status === 'active' && <Button size="sm" variant="ghost" className="c-danger" onClick={() => setDisabling(p)}>{t('sec.idp.disable')}</Button>}
              </div>
            </div>
          ))}
          <div className="p-4 rounded-2xl border border-[var(--border)]">
            <div className="flex items-center gap-3">
              <span className="tile t-slate"><UserRound className="ic" aria-hidden /></span>
              <div className="flex-1"><div className="font-bold">{t('sec.idp.local')}</div><div className="text-[12px] muted">{t('sec.idp.localD')}</div></div>
              {policy.data && <Chip tone={policy.data.localAccountsEnabled ? 'green' : 'slate'}>{policy.data.localAccountsEnabled ? t('sec.idp.active') : t('sec.idp.off')}</Chip>}
            </div>
          </div>
        </div>
      )}
      {editing && <IdpWizard idp={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
      <Modal open={!!disabling} onOpenChange={(o) => !o && setDisabling(null)} closeLabel={t('hdr.close')} title={`${t('sec.idp.disable')} · ${disabling?.displayName ?? ''}`}
        footer={<><Button variant="ghost" onClick={() => setDisabling(null)}>{t('iam.cancel')}</Button><Button variant="danger" loading={busy} onClick={() => void disable()}>{t('sec.idp.disable')}</Button></>} />
    </Card>
  );
}

function IdpWizard({ idp, onClose }: { idp: IdpDto | null; onClose: () => void }) {
  const { t } = useTranslation();
  const L = useBilingual();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const roles = useApiQuery<RoleDto[]>(['iam', 'roles'], '/iam/roles');
  const [step, setStep] = useState(0);
  const [busy, setBusy] = useState(false);
  const [form, setForm] = useState({
    kind: idp?.kind ?? 'oidc', displayName: idp?.displayName ?? '', metadataUrl: idp?.metadataUrl ?? '', discoveryUrl: '', clientId: '', clientSecret: '',
    withScim: idp?.withScim ?? false, mappings: idp?.groupRoleMappings ?? ([] as GroupRoleMapping[]),
  });
  const steps = [t('sec.idp.w.protocol'), t('sec.idp.w.connection'), t('sec.idp.w.mapping'), t('sec.idp.w.test')];
  const connectionOk = form.displayName.trim() && (form.kind === 'saml' ? form.metadataUrl.trim() || idp : (form.discoveryUrl.trim() && form.clientId.trim()) || idp);

  const save = async () => {
    setBusy(true);
    try {
      const body: SaveIdpRequest = {
        kind: form.kind, displayName: form.displayName.trim(), metadataUrl: form.metadataUrl.trim() || null, discoveryUrl: form.discoveryUrl.trim() || null,
        clientId: form.clientId.trim() || null, clientSecret: form.clientSecret || null, withScim: form.withScim,
        groupRoleMappings: form.mappings.filter((m) => m.group.trim() && m.roleId), keycloakAlias: idp?.keycloakAlias ?? null,
      };
      if (idp) await api.put(`/iam/idps/${idp.id}`, body); else await api.post('/iam/idps', body);
      toast.success(t('sec.idp.saved'));
      await qc.invalidateQueries({ queryKey: ['iam', 'idps'] });
      setStep(3);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" closeLabel={t('hdr.close')} title={idp ? `${t('sec.idp.edit')} · ${idp.displayName}` : t('sec.idp.add')}
      footer={<>
        {step > 0 && step < 3 && <Button variant="ghost" onClick={() => setStep(step - 1)}>{t('uimp.prev')}</Button>}
        {step < 2 && <Button variant="primary" disabled={step === 1 && !connectionOk} onClick={() => setStep(step + 1)} data-testid="idp-next">{t('uimp.next')}</Button>}
        {step === 2 && <Button variant="primary" loading={busy} onClick={() => void save()} data-testid="idp-save">{t('iam.save')}</Button>}
        {step === 3 && <Button variant="primary" onClick={onClose}>{t('hdr.close')}</Button>}
      </>}>
      <div className="mb-5"><Stepper steps={steps} current={step} label={t('sec.idp.wizard')} /></div>
      {step === 0 && (
        <RadioCards name="idp-kind" label={t('sec.idp.w.protocol')} value={form.kind} onChange={(v) => setForm({ ...form, kind: v as 'saml' | 'oidc' })} columns={2}
          options={[{ value: 'saml', title: t('sec.idp.saml'), description: t('sec.idp.samlD') }, { value: 'oidc', title: t('sec.idp.oidc'), description: t('sec.idp.oidcD') }]} />
      )}
      {step === 1 && (
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('sec.idp.name')} required>{(id) => <Input id={id} value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} data-testid="idp-name" />}</Field>
          {form.kind === 'saml' ? (
            <Field label={t('sec.idp.metadataUrl')} required={!idp}>{(id) => <Input id={id} dir="ltr" type="url" value={form.metadataUrl} onChange={(e) => setForm({ ...form, metadataUrl: e.target.value })} />}</Field>
          ) : (
            <>
              <Field label={t('sec.idp.discoveryUrl')} required={!idp}>{(id) => <Input id={id} dir="ltr" type="url" value={form.discoveryUrl} onChange={(e) => setForm({ ...form, discoveryUrl: e.target.value })} data-testid="idp-discovery" />}</Field>
              <Field label={t('sec.idp.clientId')} required={!idp}>{(id) => <Input id={id} dir="ltr" value={form.clientId} onChange={(e) => setForm({ ...form, clientId: e.target.value })} data-testid="idp-client" />}</Field>
              <Field label={t('sec.idp.clientSecret')} help={t('sec.idp.secretNote')}>{(id, d) => <Input id={id} aria-describedby={d} dir="ltr" type="password" autoComplete="new-password" value={form.clientSecret} onChange={(e) => setForm({ ...form, clientSecret: e.target.value })} />}</Field>
            </>
          )}
          <div className="sm:col-span-2"><Switch label={t('sec.idp.scim')} checked={form.withScim} onChange={(e) => setForm({ ...form, withScim: e.target.checked })} /></div>
        </div>
      )}
      {step === 2 && (
        <div className="flex flex-col gap-3">
          <p className="help">{t('sec.idp.noMapping')}</p>
          {form.mappings.map((m, i) => (
            <div key={i} className="grid grid-cols-[1fr_1fr_auto] gap-2 items-end">
              <Field label={t('sec.idp.group')}>{(id) => <Input id={id} dir="ltr" value={m.group} onChange={(e) => setForm({ ...form, mappings: form.mappings.map((x, j) => (j === i ? { ...x, group: e.target.value } : x)) })} />}</Field>
              <Field label={t('sec.idp.role')}>{(id) => <Select id={id} value={m.roleId} onChange={(e) => setForm({ ...form, mappings: form.mappings.map((x, j) => (j === i ? { ...x, roleId: e.target.value } : x)) })}
                options={[{ value: '', label: '—' }, ...(roles.data ?? []).map((r) => ({ value: r.id, label: L(r.nameEn, r.nameAr) }))]} />}</Field>
              <IconButton label={t('sec.idp.removeMapping')} tone="danger" onClick={() => setForm({ ...form, mappings: form.mappings.filter((_, j) => j !== i) })}><Trash2 /></IconButton>
            </div>
          ))}
          <div><Button size="sm" icon={<Plus />} onClick={() => setForm({ ...form, mappings: [...form.mappings, { group: '', roleId: '' }] })}>{t('sec.idp.addMapping')}</Button></div>
        </div>
      )}
      {step === 3 && <Callout icon={<ShieldCheck />}>{t('sec.idp.testHint')}</Callout>}
    </Modal>
  );
}

type PolicyForm = SaveSecurityPolicyRequest;
const toForm = (p: SecurityPolicyDto): PolicyForm => ({
  pwMinLength: p.pwMinLength, lockoutAttempts: p.lockoutAttempts, mfaRequiredLocal: p.mfaRequiredLocal, mfaRequiredExternal: p.mfaRequiredExternal,
  blockReusedPasswords: p.blockReusedPasswords, notifyNewDevice: p.notifyNewDevice, sessionTimeoutMin: p.sessionTimeoutMin,
  maxConcurrentSessions: p.maxConcurrentSessions, ipAllowlist: p.ipAllowlist.join('\n'), localAccountsEnabled: p.localAccountsEnabled,
});

/** Simple client check so the lock-out warning shows before saving; the server re-checks with real CIDR maths. */
function ipInCidr(ip: string, cidr: string): boolean {
  const [net, bitsText] = cidr.split('/');
  const bits = bitsText === undefined ? 32 : Number(bitsText);
  const toInt = (a: string) => a.split('.').reduce((acc, o) => (acc << 8) + Number(o), 0) >>> 0;
  if (!/^\d+\.\d+\.\d+\.\d+$/.test(ip)) return true; // IPv6 caller: leave it to the server
  if (!net || !/^\d+\.\d+\.\d+\.\d+$/.test(net) || !(bits >= 0 && bits <= 32)) return false; // invalid line: covers nobody
  const mask = bits === 0 ? 0 : (~0 << (32 - bits)) >>> 0;
  return (toInt(ip) & mask) === (toInt(net) & mask);
}

function PolicySection({ section }: { section: 'mfa' | 'sess' }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const q = useApiQuery<SecurityPolicyDto>(['iam', 'security'], '/iam/security-policy');
  const [form, setForm] = useState<PolicyForm | null>(null);
  const [busy, setBusy] = useState(false);
  const [ipError, setIpError] = useState<string | null>(null);
  const [stale, setStale] = useState(false);
  const [fieldErr, setFieldErr] = useState<Partial<Record<PolicyNumericField, string>>>({});
  useEffect(() => { if (q.data && !form) setForm(toForm(q.data)); }, [q.data, form]);
  const dirty = !!form && !!q.data && JSON.stringify(form) !== JSON.stringify(toForm(q.data));
  const lines = useMemo(() => (form?.ipAllowlist ?? '').split('\n').map((l) => l.trim()).filter(Boolean), [form?.ipAllowlist]);
  const callerIp = q.data?.callerIp ?? null;
  const wouldLock = !!callerIp && lines.length > 0 && !lines.some((c) => ipInCidr(callerIp, c));

  const save = async () => {
    if (!form || !q.data) return;
    setIpError(null); setStale(false);
    const local = policyFieldErrors(form);
    setFieldErr(local);
    if (Object.keys(local).length) { toast.error(t('sec.err.fix')); return; }
    setBusy(true);
    try {
      await api.put('/iam/security-policy', form, `"v${q.data.version}"`);
      toast.success(t('iam.saved'));
      const fresh = await qc.fetchQuery<SecurityPolicyDto>({ queryKey: ['iam', 'security'], queryFn: () => api.get('/iam/security-policy'), staleTime: 0 });
      setForm(toForm(fresh));
    } catch (e) {
      if (e instanceof ApiError && e.status === 412) setStale(true);
      else if (e instanceof ApiError && e.code === 'ip_lockout') setIpError(t('sec.sess.lockoutWarn', { ip: callerIp ?? '' }));
      else if (e instanceof ApiError && Object.keys(e.fieldErrors).length) {
        // Field-level errors from the API (FS-M01-3): numeric fields under their input, bad CIDR lines under the allow-list.
        setFieldErr(policyServerErrors(e.fieldErrors));
        const bad = (e.fieldErrors.ipAllowlist ?? []).map((m) => m.match(/\d+/)?.[0]).filter(Boolean);
        if (bad.length) setIpError(bad.map((n) => t('sec.sess.badLine', { n })).join(' · '));
        toast.error(t('sec.err.fix'));
      }
      else onError(e);
    } finally { setBusy(false); }
  };

  if (q.isPending || !form) return <Card><TableSkeleton rows={4} cols={2} /></Card>;
  if (q.error) return <Card><ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} /></Card>;
  const num = (v: string) => Number(v.replace(/\D/g, '')) || 0;
  const errText = (f: PolicyNumericField) => (fieldErr[f] ? policyErrorText(t, fieldErr[f]) : undefined);
  /** Edits a field and clears its error once the value is valid again. */
  const edit = (patch: Partial<PolicyForm>, f: PolicyNumericField) => {
    const next = { ...form, ...patch };
    setForm(next);
    if (fieldErr[f] && !policyFieldErrors(next)[f]) setFieldErr((x) => { const c = { ...x }; delete c[f]; return c; });
  };

  return (
    <Card data-testid={`policy-${section}`}>
      <CardHeader icon={section === 'mfa' ? <Lock /> : <Globe />} title={t(`sec.${section}.title`)} subtitle={t(`sec.${section}.sub`)} />
      <div className="card-b flex flex-col gap-4">
        {stale && <Callout icon={<X />}><span role="alert">{t('sec.stale')}</span> <Button size="sm" variant="ghost" onClick={() => { setStale(false); setForm(null); void q.refetch(); }}>{t('login.retry')}</Button></Callout>}
        {section === 'mfa' ? (
          <>
            <div className="grid sm:grid-cols-2 gap-4">
              <Field label={t('sec.mfa.minLen')} error={errText('pwMinLength')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={8} max={64} value={form.pwMinLength} invalid={!!fieldErr.pwMinLength} onChange={(e) => edit({ pwMinLength: num(e.target.value) }, 'pwMinLength')} data-testid="pw-min-length" />}</Field>
              <Field label={t('sec.mfa.lockout')} help={t('sec.mfa.lockoutHelp')} error={errText('lockoutAttempts')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={3} max={20} value={form.lockoutAttempts} invalid={!!fieldErr.lockoutAttempts} onChange={(e) => edit({ lockoutAttempts: num(e.target.value) }, 'lockoutAttempts')} />}</Field>
            </div>
            <Switch label={t('sec.mfa.reqLocal')} checked={form.mfaRequiredLocal} onChange={(e) => setForm({ ...form, mfaRequiredLocal: e.target.checked })} />
            <Switch label={t('sec.mfa.reqExternal')} checked={form.mfaRequiredExternal} onChange={(e) => setForm({ ...form, mfaRequiredExternal: e.target.checked })} />
            <Switch label={t('sec.mfa.reuse')} checked={form.blockReusedPasswords} onChange={(e) => setForm({ ...form, blockReusedPasswords: e.target.checked })} />
            <Switch label={t('sec.mfa.notify')} checked={form.notifyNewDevice} onChange={(e) => setForm({ ...form, notifyNewDevice: e.target.checked })} />
            <Switch label={t('sec.mfa.localAccounts')} checked={form.localAccountsEnabled} onChange={(e) => setForm({ ...form, localAccountsEnabled: e.target.checked })} />
          </>
        ) : (
          <>
            <div className="grid sm:grid-cols-2 gap-4">
              <Field label={t('sec.sess.timeout')} error={errText('sessionTimeoutMin')}>{(id, d) => <Select id={id} aria-describedby={d} value={String(form.sessionTimeoutMin)} invalid={!!fieldErr.sessionTimeoutMin} onChange={(e) => edit({ sessionTimeoutMin: Number(e.target.value) }, 'sessionTimeoutMin')}
                options={[15, 30, 60, 120].map((n) => ({ value: String(n), label: t('sec.sess.minutes', { n }) }))} />}</Field>
              <Field label={t('sec.sess.concurrent')} error={errText('maxConcurrentSessions')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={10} value={form.maxConcurrentSessions} invalid={!!fieldErr.maxConcurrentSessions} onChange={(e) => edit({ maxConcurrentSessions: num(e.target.value) }, 'maxConcurrentSessions')} />}</Field>
            </div>
            <Field label={t('sec.sess.allowlist')} help={<>{t('sec.sess.allowHelp')}{callerIp && <span className="block mt-1">{t('sec.sess.yourIp', { ip: callerIp })}</span>}</>} error={ipError ?? undefined}>
              {(id, d) => <Textarea id={id} aria-describedby={d} dir="ltr" className="font-mono" rows={4} value={form.ipAllowlist} invalid={!!ipError} onChange={(e) => setForm({ ...form, ipAllowlist: e.target.value })} data-testid="ip-allowlist" />}
            </Field>
            {wouldLock && <Callout className="!border-s-[var(--danger)]" icon={<X />}><span role="alert" data-testid="lockout-warning">{t('sec.sess.lockoutWarn', { ip: callerIp })}</span></Callout>}
          </>
        )}
      </div>
      <div className="sticky-bar">
        <span className="text-[12.5px] muted">{dirty ? t('sec.unsaved') : ''}</span>
        <Button variant="primary" disabled={!dirty || wouldLock} loading={busy} onClick={() => void save()} data-testid="policy-save">{t('sec.save')}</Button>
      </div>
    </Card>
  );
}
