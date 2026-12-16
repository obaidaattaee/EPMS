import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Ban, Plus, UsersRound } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api, useApiQuery } from '@epms/api-client';
import { Button, Card, CardHeader, Chip, Field, IconButton, Input, Modal, ScreenState, TableSkeleton, toast } from '@epms/ui';
import { ConfirmModal } from '../../adm/components';
import { useApiErrorToast } from '../../iam/lib';
import { INT_KEY } from '../lib';
import { Mono, SecretOnce, useIntFmt } from '../components';
import type { ScimTokenDto, ScimTokenListDto } from '../types';

const KEY = [...INT_KEY, 'scim-tokens'];

/** Security › Identity providers: SCIM 2.0 provisioning (M20 §7.3). Bearer tokens are shown once; later only the last 4 characters. */
export function ScimCard() {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const fmt = useIntFmt();
  const list = useApiQuery<ScimTokenListDto>(KEY, '/int/scim-tokens');
  const [creating, setCreating] = useState(false);
  const [revoking, setRevoking] = useState<ScimTokenDto | null>(null);
  const [busy, setBusy] = useState(false);
  const revoke = async () => {
    if (!revoking) return;
    setBusy(true);
    try { await api.post(`/int/scim-tokens/${revoking.id}/revoke`); toast.success(t('int.scim.revoked')); setRevoking(null); await qc.invalidateQueries({ queryKey: KEY }); }
    catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Card className="mt-4" data-testid="scim-card">
      <CardHeader icon={<UsersRound />} tone="t-sky" title={t('int.scim.title')} subtitle={t('int.scim.sub')}
        actions={<Button size="sm" variant="primary" icon={<Plus />} onClick={() => setCreating(true)} data-testid="scim-new">{t('int.scim.create')}</Button>} />
      {list.isPending ? <TableSkeleton rows={2} cols={4} /> : list.error ? <ScreenState kind="error" traceId={list.error.traceId} onRetry={() => void list.refetch()} /> : (
        <>
          <div className="card-b grid md:grid-cols-[1fr_auto] gap-3 items-end">
            <Mono label={t('int.scim.baseUrl')} value={list.data.baseUrl} testId="scim-base" />
            <div className="text-[12.5px]"><div className="muted">{t('int.scim.lastCall')}</div><div className="num" data-testid="scim-last-call">{list.data.lastCallAt ? fmt.dateTime(list.data.lastCallAt) : t('int.never')}</div></div>
          </div>
          {list.data.items.length === 0 ? <ScreenState kind="empty" className="!py-6" title={t('int.scim.none')} description={t('int.scim.noneD')} /> : (
            <div className="tbl-wrap">
              <table className="tbl" data-testid="scim-table">
                <caption className="sr-only">{t('int.scim.tokens')}</caption>
                <thead><tr>
                  <th scope="col">{t('int.name')}</th><th scope="col">{t('int.secret')}</th><th scope="col" className="hidden md:table-cell">{t('int.scim.created')}</th>
                  <th scope="col" className="hidden sm:table-cell">{t('int.scim.expires')}</th><th scope="col" className="hidden lg:table-cell">{t('int.scim.lastUsed')}</th><th scope="col"><span className="sr-only">{t('int.actions')}</span></th>
                </tr></thead>
                <tbody>
                  {list.data.items.map((k) => (
                    <tr key={k.id} data-testid="scim-row">
                      <td><span className="strong">{k.name}</span>{k.revokedAt && <Chip tone="slate" className="ms-2">{t('int.api.revokedChip')}</Chip>}</td>
                      <td><span className="mono text-[12px]" dir="ltr">••••••••{k.last4}</span></td>
                      <td className="hidden md:table-cell num">{fmt.date(k.createdAt)}</td>
                      <td className="hidden sm:table-cell num">{k.expiresAt ? fmt.date(k.expiresAt) : t('int.scim.noExpiry')}</td>
                      <td className="hidden lg:table-cell num">{k.lastUsedAt ? fmt.dateTime(k.lastUsedAt) : t('int.never')}</td>
                      <td>{!k.revokedAt && <div className="actions"><IconButton label={t('int.scim.revokeX', { name: k.name })} tone="danger" onClick={() => setRevoking(k)} data-testid="scim-revoke"><Ban /></IconButton></div>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      )}
      {creating && <NewTokenModal onClose={() => setCreating(false)} />}
      <ConfirmModal open={!!revoking} danger busy={busy} title={t('int.scim.revokeQ', { name: revoking?.name ?? '' })} body={t('int.scim.revokeD')} confirmLabel={t('int.api.revoke')}
        onConfirm={() => void revoke()} onClose={() => setRevoking(null)} />
    </Card>
  );
}

function NewTokenModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const onError = useApiErrorToast();
  const [name, setName] = useState('');
  const [days, setDays] = useState('365');
  const [adopt, setAdopt] = useState(false);
  const [busy, setBusy] = useState(false);
  const [secret, setSecret] = useState<string | null>(null);
  const create = async () => {
    setBusy(true);
    try {
      const r = await api.post<{ token: ScimTokenDto; secret: string }>('/int/scim-tokens', { name: name.trim(), allowAdoption: adopt, ...(days ? { expiresInDays: Number(days) } : {}) });
      setSecret(r.secret); toast.success(t('int.scim.createdT'));
      await qc.invalidateQueries({ queryKey: KEY });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return (
    <Modal open onOpenChange={(o) => !o && onClose()} closeLabel={t('hdr.close')} title={secret ? t('int.scim.createdT') : t('int.scim.create')}
      footer={secret ? <Button variant="primary" onClick={onClose} data-testid="int-secret-done">{t('int.done')}</Button> : <>
        <Button variant="ghost" onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="primary" loading={busy} disabled={!name.trim()} onClick={() => void create()} data-testid="scim-create">{t('int.scim.create')}</Button>
      </>}>
      {secret ? <SecretOnce secret={secret} label={t('int.scim.token')} /> : (
        <div className="grid sm:grid-cols-2 gap-4">
          <Field label={t('int.name')} required>{(id) => <Input id={id} value={name} maxLength={120} onChange={(e) => setName(e.target.value)} data-testid="scim-name" />}</Field>
          <Field label={t('int.scim.expiryDays')} help={t('int.scim.expiryHelp')}>{(id, d) => <Input id={id} aria-describedby={d} type="number" min={1} max={730} dir="ltr" value={days} onChange={(e) => setDays(e.target.value)} data-testid="scim-days" />}</Field>
          <label className="sm:col-span-2 flex items-start gap-2 text-[13px]">
            <input type="checkbox" className="mt-0.5" checked={adopt} onChange={(e) => setAdopt(e.target.checked)} data-testid="scim-adopt" />
            <span><span className="font-semibold">{t('int.scim.adopt')}</span><span className="block muted">{t('int.scim.adoptD')}</span></span>
          </label>
        </div>
      )}
    </Modal>
  );
}
