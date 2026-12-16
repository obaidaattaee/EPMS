import { useCallback, useMemo } from 'react';
import {
  Activity, BarChart3, FileSignature, FolderSync, GraduationCap, HardDrive, Hash, KeyRound, LifeBuoy, MessageSquare, PenTool, Radar, Share2, ShieldCheck, Ticket, Webhook,
  type LucideIcon,
} from 'lucide-react';
import { AlertTriangle, CircleCheck, Copy, Lock } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Callout, Checkbox, Chip, Field, IconButton, Input, Select, Switch, Textarea, toast } from '@epms/ui';
import { useErrText } from '../adm/components';
import { gregorianLocale } from '../../lib/dates';
import { useSession } from '../../lib/session';
import { CONNECTOR_TONE, type FieldSpec } from './lib';
import type { ConnectorKind, ConnectorStatus, DirectoryKind, TestResult } from './types';

export const CONNECTOR_ICON: Record<ConnectorKind, { icon: LucideIcon; tone: string }> = {
  teams: { icon: MessageSquare, tone: 't-violet' }, slack: { icon: Hash, tone: 't-rose' }, sharepoint: { icon: Share2, tone: 't-sky' },
  gdrive: { icon: HardDrive, tone: 't-gold' }, servicenow: { icon: LifeBuoy, tone: 't-green' }, jira: { icon: Ticket, tone: 't-navy' },
  lms_lti: { icon: GraduationCap, tone: 't-amber' }, docusign: { icon: PenTool, tone: 't-navy' }, siem_syslog: { icon: Radar, tone: 't-red' },
  siem_webhook: { icon: Webhook, tone: 't-red' }, bi_feed: { icon: BarChart3, tone: 't-gold' }, grc: { icon: ShieldCheck, tone: 't-teal' },
};
export const DIRECTORY_ICON: Record<DirectoryKind, { icon: LucideIcon; tone: string }> = {
  ldap: { icon: FolderSync, tone: 't-navy' }, entra: { icon: KeyRound, tone: 't-sky' }, okta: { icon: Activity, tone: 't-violet' }, google: { icon: FileSignature, tone: 't-gold' },
};

/** Dates and times in the tenant's time zone and the UI language, Latin digits. */
export function useIntFmt() {
  const { i18n } = useTranslation();
  const { me } = useSession();
  const tz = me?.tenant.timeZone;
  return useMemo(() => {
    const loc = gregorianLocale(i18n.language);
    const make = (o: Intl.DateTimeFormatOptions) => { try { return new Intl.DateTimeFormat(loc, { ...o, timeZone: tz }); } catch { return new Intl.DateTimeFormat(loc, o); } };
    const dt = make({ dateStyle: 'medium', timeStyle: 'short' }), d = make({ dateStyle: 'medium' }), tm = make({ timeStyle: 'short' });
    const dayShort = new Intl.DateTimeFormat(loc, { day: 'numeric', month: 'short', timeZone: 'UTC' });
    const nf = new Intl.NumberFormat(loc);
    return {
      loc,
      dateTime: (iso: string | null | undefined) => (iso ? dt.format(new Date(iso)) : '—'),
      date: (iso: string | null | undefined) => (iso ? d.format(new Date(iso)) : '—'),
      time: (iso: string) => tm.format(new Date(iso)),
      /** `YYYY-MM-DD` chart labels ("3 Dec"), no time zone shift. */
      day: (ymd: string) => dayShort.format(new Date(`${ymd.slice(0, 10)}T00:00:00Z`)),
      num: (n: number) => nf.format(n),
    };
  }, [i18n.language, tz]);
}

export function useCopy() {
  const { t } = useTranslation();
  return useCallback(async (text: string) => {
    try { await navigator.clipboard.writeText(text); toast.success(t('int.copied')); } catch { /* clipboard blocked */ }
  }, [t]);
}

/** Validation codes from a 422 (`url_not_allowed`, `required`…) in the UI language. */
export function useIntErrText() {
  const { t, i18n } = useTranslation();
  const adm = useErrText();
  return useCallback((code: string | undefined) => (code && i18n.exists(`int.err.${code}`) ? t(`int.err.${code}`) : adm(code)), [t, i18n, adm]);
}

export function ConnectorChip({ status, unavailable }: { status: ConnectorStatus; unavailable?: boolean }) {
  const { t } = useTranslation();
  if (unavailable) return <Chip tone="slate" data-testid="int-status">{t('int.status.unavailable')}</Chip>;
  return <Chip tone={CONNECTOR_TONE[status]} data-testid="int-status" data-status={status}>{t(`int.status.${status}`)}</Chip>;
}

/** A secret shown exactly once, with copy and the warning. */
export function SecretOnce({ secret, label, extra }: { secret: string; label?: string; extra?: { label: string; value: string } }) {
  const { t } = useTranslation();
  const copy = useCopy();
  return (
    <div className="flex flex-col gap-3" data-testid="int-secret-once">
      <Callout icon={<AlertTriangle />} className="callout-warning"><span role="alert">{t('int.secretOnce')}</span></Callout>
      {extra && <Mono label={extra.label} value={extra.value} testId="int-secret-extra" />}
      <div>
        <div className="text-[12px] muted mb-1">{label ?? t('int.secret')}</div>
        <div className="flex items-center gap-2 rounded-xl bg-[var(--surface-2)] p-3">
          <code className="mono text-[12.5px] break-all flex-1" dir="ltr" data-testid="int-secret-value">{secret}</code>
          <IconButton label={t('int.copySecret')} onClick={() => void copy(secret)} data-testid="int-secret-copy"><Copy /></IconButton>
        </div>
      </div>
    </div>
  );
}

export function Mono({ label, value, testId }: { label: string; value: string; testId?: string }) {
  const { t } = useTranslation();
  const copy = useCopy();
  return (
    <div>
      <div className="text-[12px] muted mb-1">{label}</div>
      <div className="flex items-center gap-2 rounded-xl bg-[var(--surface-2)] p-2 ps-3">
        <code className="mono text-[12.5px] break-all flex-1" dir="ltr" data-testid={testId}>{value}</code>
        <IconButton label={t('int.copyX', { label })} onClick={() => void copy(value)}><Copy /></IconButton>
      </div>
    </div>
  );
}

export function TestResultLine({ result }: { result: TestResult | null }) {
  const { t } = useTranslation();
  if (!result) return null;
  return result.ok
    ? <Callout icon={<CircleCheck />} className="callout-info"><span role="status" data-testid="int-test-ok">{result.message || t('int.testOk')}</span></Callout>
    : <Callout icon={<AlertTriangle />} className="callout-warning"><span role="alert" data-testid="int-test-fail">{t('int.testFail')}{result.message ? `: ${result.message}` : result.code ? ` (${result.code})` : ''}</span></Callout>;
}

export function LockedNote({ kind }: { kind: 'plan' | 'deployment' }) {
  const { t } = useTranslation();
  return <span className="inline-flex items-center gap-1 text-[12px] muted" data-testid={`int-locked-${kind}`}><Lock className="ic" aria-hidden />{t(kind === 'plan' ? 'int.notInPlan' : 'int.unavailable')}</span>;
}

/**
 * A connection form from field specs. Secrets are write-only: the stored value never comes back, so a saved secret shows a hint and an empty box
 * keeps it. URLs, IDs and secrets are left-to-right in both languages.
 */
export function ConfigFields({ fields, values, onChange, secrets, onSecret, secretsSet, errors, disabled, testIdPrefix }: {
  fields: readonly FieldSpec[]; values: Record<string, unknown>; onChange: (key: string, v: unknown) => void; secrets: Record<string, string>; onSecret: (key: string, v: string) => void;
  secretsSet: readonly string[]; errors: Record<string, string>; disabled?: boolean; testIdPrefix: string;
}) {
  const { t } = useTranslation();
  const errText = useIntErrText();
  return (
    <div className="grid sm:grid-cols-2 gap-4">
      {fields.map((f) => {
        const label = t(`int.f.${f.key}`);
        const err = errText(errors[f.key]);
        const tid = `${testIdPrefix}-${f.key}`;
        const cls = f.full || f.type === 'textarea' || f.type === 'multi' ? 'sm:col-span-2' : undefined;
        if (f.type === 'bool') {
          return <div key={f.key} className={`${cls ?? ''} self-end pb-2`}><Switch label={label} checked={!!values[f.key]} disabled={disabled} onChange={(e) => onChange(f.key, e.target.checked)} data-testid={tid} /></div>;
        }
        if (f.type === 'multi') {
          const list = Array.isArray(values[f.key]) ? (values[f.key] as string[]) : [];
          return (
            <fieldset key={f.key} className={cls}>
              <legend className="label">{label}</legend>
              <div className="flex flex-wrap gap-4 mt-1">
                {(f.options ?? []).map((o) => <Checkbox key={o} label={t(`int.opt.${f.key}.${o}`)} checked={list.includes(o)} disabled={disabled}
                  onChange={(e) => onChange(f.key, e.target.checked ? [...list, o] : list.filter((x) => x !== o))} data-testid={`${tid}-${o}`} />)}
              </div>
              {err && <p className="err mt-1" role="alert">{err}</p>}
            </fieldset>
          );
        }
        if (f.type === 'secret') {
          const saved = secretsSet.includes(f.key);
          const multiline = f.full;
          return (
            <div key={f.key} className={cls}>
              <Field label={label} required={f.required && !saved} error={err} help={saved ? t('int.secretSaved') : t('int.secretHelp')}>
                {(id, d) => multiline
                  ? <Textarea id={id} aria-describedby={d} dir="ltr" rows={4} className="mono text-[12px]" value={secrets[f.key] ?? ''} disabled={disabled} invalid={!!err}
                    placeholder={saved ? '••••••••' : undefined} autoComplete="off" spellCheck={false} onChange={(e) => onSecret(f.key, e.target.value)} data-testid={tid} />
                  : <Input id={id} aria-describedby={d} dir="ltr" type="password" autoComplete="new-password" value={secrets[f.key] ?? ''} disabled={disabled} invalid={!!err}
                    placeholder={saved ? '••••••••' : undefined} onChange={(e) => onSecret(f.key, e.target.value)} data-testid={tid} />}
              </Field>
            </div>
          );
        }
        const raw = values[f.key];
        const value = raw == null ? '' : String(raw);
        return (
          <div key={f.key} className={cls}>
            <Field label={label} required={f.required} error={err}>
              {(id, d) => f.type === 'textarea'
                ? <Textarea id={id} aria-describedby={d} dir="ltr" rows={4} className="mono text-[12px]" value={value} disabled={disabled} invalid={!!err} onChange={(e) => onChange(f.key, e.target.value)} data-testid={tid} />
                : f.type === 'select'
                  ? <Select id={id} aria-describedby={d} value={value} disabled={disabled} invalid={!!err} onChange={(e) => onChange(f.key, e.target.value)} data-testid={tid}
                    options={[{ value: '', label: '—' }, ...(f.options ?? []).map((o) => ({ value: o, label: t(`int.opt.${f.key}.${o}`) }))]} />
                  : <Input id={id} aria-describedby={d} dir="ltr" type={f.type === 'number' ? 'number' : f.type === 'email' ? 'email' : f.type === 'url' ? 'url' : 'text'} value={value} disabled={disabled} invalid={!!err}
                    onChange={(e) => onChange(f.key, f.type === 'number' ? (e.target.value === '' ? null : Number(e.target.value)) : e.target.value)} data-testid={tid} />}
            </Field>
          </div>
        );
      })}
    </div>
  );
}
