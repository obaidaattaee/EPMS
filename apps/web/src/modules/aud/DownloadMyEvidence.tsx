import { useState } from 'react';
import { FileBadge } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { api } from '@epms/api-client';
import { Button, Field, Input, Modal, PillTabs, toast } from '@epms/ui';
import { useApiErrorToast } from '../iam/lib';
import type { ExportLog } from './types';

/** PRT-07 "Download my evidence": period (default all time) and format; always the signed-in person's own acknowledgments. */
export function DownloadMyEvidence() {
  const { t } = useTranslation();
  const onError = useApiErrorToast();
  const [open, setOpen] = useState(false);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [format, setFormat] = useState<'pdf' | 'csv' | 'both'>('pdf');
  const [busy, setBusy] = useState(false);
  const run = async () => {
    setBusy(true);
    try {
      const r = await api.post<ExportLog>('/evidence/personal', { from: from || null, to: to || null, format });
      for (const f of r.files) if (f.url) window.open(f.url, '_blank', 'noopener');
      toast.success(t('aud.my.ready'));
      setOpen(false);
    } catch (e) { onError(e); } finally { setBusy(false); }
  };
  return <>
    <Button variant="secondary" icon={<FileBadge />} onClick={() => setOpen(true)} data-testid="my-evidence-period">{t('aud.my.button')}</Button>
    <Modal open={open} onOpenChange={setOpen} title={t('aud.my.title')} description={t('aud.my.desc')} closeLabel={t('aud.close')}
      footer={<><Button variant="ghost" onClick={() => setOpen(false)}>{t('aud.cancel')}</Button>
        <Button variant="primary" loading={busy} onClick={() => void run()} data-testid="my-evidence-go">{t('aud.my.download')}</Button></>}>
      <div className="grid gap-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <Field label={t('aud.f.from')} help={t('aud.my.allTime')}>{(id, d) => <><Input id={id} aria-describedby={d} type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></>}</Field>
          <Field label={t('aud.f.to')}>{(id, d) => <><Input id={id} aria-describedby={d} type="date" value={to} onChange={(e) => setTo(e.target.value)} /></>}</Field>
        </div>
        <Field label={t('aud.my.format')}>{() => <>
          <PillTabs label={t('aud.my.format')} value={format} onChange={(v) => setFormat(v as 'pdf' | 'csv' | 'both')}
            items={[{ id: 'pdf', label: 'PDF' }, { id: 'csv', label: 'CSV' }, { id: 'both', label: t('aud.my.both') }]} />
        </>}</Field>
      </div>
    </Modal>
  </>;
}
