import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Ban, Info, KeySquare, Plus, RefreshCcw } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Checkbox, Chip, Field, IconButton, Input, Modal, ScreenState, TableSkeleton, toast } from '@epms/ui';
import { ConfirmModal } from '../../adm/components';
import { fieldErrorsOf } from '../../adm/lib';
import { useApiErrorToast } from '../../iam/lib';
import { INT_KEY, groupScopes } from '../lib';
import { SecretOnce, useIntErrText, useIntFmt } from '../components';
import type { ApiClientDto, ApiClientSecretDto, ApiScopeDto } from '../types';

export const CLIENTS_KEY = [...INT_KEY, 'api-clients'];
export const useApiClients = () => useApiQuery<{ items: ApiClientDto[] }>(CLIENTS_KEY, '/int/api-clients');

/** API clients (M20 §7.1b): OAuth 2.0 client credentials. Secrets are shown once; later only the last 4 characters. */
export function ApiClients() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const list = useApiClients();
  const [creating, setCreating] = useState(false);
  const [confirm, setConfirm] = useState<{ c: ApiClientDto; action: 'rotate' | 'revoke' } | null>(null);
  const [shown, setShown] = useState<ApiClientSecretDto | null>(null);
  const [busy, setBusy] = useState(false);

  const act = async () => {
    if (!confirm) return;
    setBusy(true);
    try {
      if (confirm.action === 'rotate') {
        setShown(await api.post<ApiClientSecretDto>(`/int/api-clients/${confirm.c.id}/rotate`));
        toast.success(t('int.api.rotated'));
      } else {
        await api.post(`/int/api-clients/${confirm.c.id}/revoke`);
        toast.success(t('int.api.revoked'));
      }
      setConfirm(null);
      await qc.invalidateQueries({ queryKey: CLIENTS_KEY });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };

  return (
    <Card data-testid="int-api">
      <CardHeader icon={<KeySquare />} tone="t-navy" title={t('int.s.api')} subtitle={t('int.api.sub')}
        actions={<Button variant="primary" size="sm" icon={<Plus />} onClick={() => setCreating(true)} data-testid="int-api-new">{t('int.api.new')}</Button>} />
      {list.isPending ? <TableSkeleton rows={3} cols={5} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : list.data.items.length === 0 ? (
        <ScreenState kind="empty" title={t('int.api.none')} description={t('int.api.noneD')} />
      ) : (
        <div className="tbl-wrap">
          <table className="tbl" data-testid="int-api-table">
            <caption className="sr-only">{t('int.s.api')}</caption>
            <thead><tr>
              <th scope="col">{t('int.name')}</th><th scope="col">{t('int.api.clientId')}</th><th scope="col">{t('int.secret')}</th>
              <th scope="col" className="hidden md:table-cell">{t('int.api.scopes')}</th><th scope="col" className="hidden lg:table-cell text-end">{t('int.api.calls')}</th>
              <th scope="col"><span className="sr-only">{t('int.actions')}</span></th>
            </tr></thead>
            <tbody>
              {list.data.items.map((c) => (
                <tr key={c.id} data-testid="int-api-row" data-id={c.id}>
                  <td><div className="strong">{c.name}</div>{c.revokedAt && <Chip tone="slate" className="mt-1" data-testid="int-api-revoked">{t('int.api.revokedChip')}</Chip>}</td>
                  <td><span className="mono text-[12px]" dir="ltr">{c.clientId}</span></td>
                  <td><span className="mono text-[12px]" dir="ltr" data-testid="int-api-last4">••••••••{c.secretLast4}</span></td>
                  <td className="hidden md:table-cell"><div className="flex gap-1 flex-wrap">{c.scopes.map((s) => <span key={s} className="tag" dir="ltr">{s}</span>)}</div></td>
                  <td className="hidden lg:table-cell num text-end">{fmt.num(c.calls30d)}</td>
                  <td>
                    {!c.revokedAt && (
                      <div className="actions">
                        <IconButton label={t('int.api.rotateX', { name: c.name })} onClick={() => setConfirm({ c, action: 'rotate' })} data-testid="int-api-rotate"><RefreshCcw /></IconButton>
                        <IconButton label={t('int.api.revokeX', { name: c.name })} tone="danger" onClick={() => setConfirm({ c, action: 'revoke' })} data-testid="int-api-revoke"><Ban /></IconButton>
                      </div>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <div className="p-4 text-[12px] muted flex gap-2 border-t border-[var(--border)]"><Info className="ic shrink-0" aria-hidden /><span>{t('int.api.rate')}</span></div>
      {creating && <NewClientModal onClose={() => setCreating(false)} />}
      <ConfirmModal open={!!confirm} danger={confirm?.action === 'revoke'} busy={busy} onClose={() => setConfirm(null)} onConfirm={() => void act()}
        title={confirm ? t(confirm.action === 'rotate' ? 'int.api.rotateQ' : 'int.api.revokeQ', { name: confirm.c.name }) : ''}
        body={confirm ? t(confirm.action === 'rotate' ? 'int.api.rotateD' : 'int.api.revokeD') : ''}
        confirmLabel={confirm?.action === 'revoke' ? t('int.api.revoke') : t('int.api.rotate')} />
      <Modal open={!!shown} onOpenChange={(o) => !o && setShown(null)} title={t('int.api.newSecret', { name: shown?.client.name ?? '' })} closeLabel={t('hdr.close')}
        footer={<Button variant="primary" onClick={() => setShown(null)} data-testid="int-secret-done">{t('int.done')}</Button>}>
        {shown && <SecretOnce secret={shown.secret} label={t('int.api.clientSecret')} extra={{ label: t('int.api.clientId'), value: shown.client.clientId }} />}
      </Modal>
    </Card>
  );
}

function NewClientModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const errText = useIntErrText();
  const scopes = useApiQuery<{ items: ApiScopeDto[] }>([...INT_KEY, 'api-scopes'], '/int/api-scopes', { staleTime: 300_000 });
  const [name, setName] = useState('');
  const [picked, setPicked] = useState<string[]>([]);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [created, setCreated] = useState<ApiClientSecretDto | null>(null);

  const create = async () => {
    setBusy(true); setErrors({});
    try {
      const res = await api.post<ApiClientSecretDto>('/int/api-clients', { name: name.trim(), scopes: picked });
      setCreated(res); toast.success(t('int.api.created'));
      await qc.invalidateQueries({ queryKey: CLIENTS_KEY });
    } catch (e) { const fe = fieldErrorsOf(e); if (fe) setErrors(fe); else onError(e); } finally { setBusy(false); }
  };
  const toggle = (k: string, on: boolean) => setPicked((p) => (on ? [...p, k] : p.filter((x) => x !== k)));

  return (
    <Modal open onOpenChange={(o) => !o && onClose()} size="lg" closeLabel={t('hdr.close')} title={created ? t('int.api.createdT', { name: created.client.name }) : t('int.api.new')}
      footer={created ? <Button variant="primary" onClick={onClose} data-testid="int-secret-done">{t('int.done')}</Button> : <>
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} disabled={!name.trim() || picked.length === 0} onClick={() => void create()} data-testid="int-api-create">{t('int.api.create')}</Button>
      </>}>
      {created ? <SecretOnce secret={created.secret} label={t('int.api.clientSecret')} extra={{ label: t('int.api.clientId'), value: created.client.clientId }} /> : (
        <div className="flex flex-col gap-4">
          <Field label={t('int.name')} required error={errText(errors.name)}>
            {(id, d) => <Input id={id} aria-describedby={d} value={name} maxLength={120} invalid={!!errors.name} onChange={(e) => setName(e.target.value)} data-testid="int-api-name" />}
          </Field>
          <fieldset>
            <legend className="label">{t('int.api.scopes')}<span className="req" aria-hidden>*</span></legend>
            {errors.scopes && <p className="err" role="alert">{errText(errors.scopes)}</p>}
            {scopes.isPending ? <TableSkeleton rows={3} cols={2} /> : scopes.error ? <ScreenState kind="error" traceId={scopes.error.traceId} onRetry={() => void scopes.refetch()} /> : (
              <div className="grid sm:grid-cols-2 gap-2 mt-1" data-testid="int-api-scopes">
                {groupScopes(scopes.data.items).map((g) => (
                  <div key={g.resource} className="rounded-xl border border-[var(--border)] p-3">
                    <div className="font-semibold text-[13px] mb-1.5" dir="ltr">{g.resource}</div>
                    <div className="flex flex-wrap gap-x-4 gap-y-1">
                      {g.scopes.map((sc) => <Checkbox key={sc.key} label={<>{t(`int.api.access.${sc.access}`)}<span className="sr-only"> ({sc.key})</span></>} checked={picked.includes(sc.key)}
                        onChange={(e) => toggle(sc.key, e.target.checked)} data-testid={`int-scope-${sc.key}`} />)}
                    </div>
                  </div>
                ))}
              </div>
            )}
          </fieldset>
        </div>
      )}
    </Modal>
  );
}
