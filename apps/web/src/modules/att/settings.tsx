import { useEffect, useRef, useState } from 'react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Field, Input, Select, Skeleton } from '@epms/ui';
import type { DocTypeSectionProps } from '../adm/slots';
import type { DisciplinarySetting } from './types';

/** HR disciplinary link settings (M10 §7.7) inside the document-type modal: threshold, channel, webhook. On with M02's "Send to HR" switch. */
export function DisciplinarySection({ typeCode, hrDisciplinaryLink, onRegister }: DocTypeSectionProps) {
  const { t } = useTranslation();
  const q = useApiQuery<DisciplinarySetting>(['att', 'disciplinary', typeCode], `/att/disciplinary/${encodeURIComponent(typeCode)}`);
  const [threshold, setThreshold] = useState('30');
  const [channel, setChannel] = useState<DisciplinarySetting['channel']>('notification');
  const [url, setUrl] = useState('');
  const [secret, setSecret] = useState('');
  useEffect(() => {
    if (!q.data) return;
    setThreshold(String(q.data.thresholdDays)); setChannel(q.data.channel); setUrl(q.data.webhookUrl ?? '');
  }, [q.data]);

  const state = useRef({ threshold, channel, url, secret, hrDisciplinaryLink, version: q.data?.version });
  state.current = { threshold, channel, url, secret, hrDisciplinaryLink, version: q.data?.version };
  useEffect(() => {
    onRegister(async () => {
      const s = state.current;
      if (s.version === undefined && !s.hrDisciplinaryLink) return;
      await api.put(`/att/disciplinary/${encodeURIComponent(typeCode)}`, {
        enabled: s.hrDisciplinaryLink, thresholdDays: Number(s.threshold) || 30, channel: s.channel, webhookUrl: s.url.trim() || null, webhookSecret: s.secret || null, version: s.version ?? null,
      });
    });
  }, [onRegister, typeCode]);

  if (!hrDisciplinaryLink) return null;
  if (q.isPending) return <Skeleton className="h-24 w-full mt-4" />;
  return (
    <fieldset className="mt-4 p-4 rounded-xl border border-[var(--border)]" data-testid="att-disciplinary">
      <legend className="label px-1">{t('att.disc.title')}</legend>
      <div className="grid sm:grid-cols-2 gap-4">
        <Field label={t('att.disc.threshold')} help={t('att.disc.thresholdHelp')}>
          {(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={365} value={threshold} onChange={(e) => setThreshold(e.target.value)} data-testid="disc-threshold" />}
        </Field>
        <Field label={t('att.disc.channel')}>
          {(id) => <Select id={id} value={channel} onChange={(e) => setChannel(e.target.value as DisciplinarySetting['channel'])} data-testid="disc-channel"
            options={(['notification', 'webhook', 'hr_integration'] as const).map((c) => ({ value: c, label: t(`att.disc.ch.${c}`) }))} />}
        </Field>
        {channel === 'webhook' && (
          <>
            <Field label={t('att.disc.url')} required help={t('att.disc.urlHelp')}>
              {(id, d) => <Input id={id} aria-describedby={d} type="url" dir="ltr" placeholder="https://" value={url} onChange={(e) => setUrl(e.target.value)} data-testid="disc-url" />}
            </Field>
            <Field label={t('att.disc.secret')} help={q.data?.hasSecret ? t('att.disc.secretSet') : t('att.disc.secretHelp')}>
              {(id, d) => <Input id={id} aria-describedby={d} type="password" autoComplete="new-password" dir="ltr" value={secret} onChange={(e) => setSecret(e.target.value)} />}
            </Field>
          </>
        )}
        {channel === 'hr_integration' && <p className="help sm:col-span-2">{t('att.disc.hrLater')}</p>}
      </div>
    </fieldset>
  );
}
