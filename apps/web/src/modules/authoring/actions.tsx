import { useState } from 'react';
import { Link, useNavigate } from '@tanstack/react-router';
import { FilePen, GitBranchPlus } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api } from '@epms/api-client';
import { Button, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import type { DocumentDetail } from '../lib/types';
import type { DraftCreated } from './types';

/** Document page header action (M04): "New version" on a published document, "Open editor" while a draft exists. */
export function AuthoringAction({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const onError = useApiErrorToast();
  const [busy, setBusy] = useState(false);
  const d = detail.document;
  if (!d.canEdit) return null;
  if (d.status === 'draft' || d.status === 'under_revision') {
    return <Link to="/documents/$code/edit" params={{ code: d.code }} className="btn btn-primary btn-sm" data-testid="open-editor"><span className="ic" aria-hidden><FilePen /></span>{t('aut.act.open')}</Link>;
  }
  if (d.status !== 'published') return null;
  const create = async () => {
    setBusy(true);
    try {
      const r = await api.post<DraftCreated>(`/aut/documents/${d.id}/new-draft`);
      toast.success(t('aut.act.created'));
      await navigate({ to: '/documents/$code/edit', params: { code: r.code || d.code } });
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return <Button variant="primary" size="sm" icon={<GitBranchPlus />} loading={busy} onClick={() => void create()} data-testid="new-version">{t('aut.act.newVersion')}</Button>;
}

/** The editor's Mapping tab until M15 registers the control mapping under the same id. */
export function MappingPlaceholder() {
  const { t } = useTranslation();
  return <div className="card-b text-[12.5px] muted" data-testid="mapping-placeholder">{t('aut.p.mapSoon')}</div>;
}
