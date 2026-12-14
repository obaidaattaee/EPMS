import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Siren } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { Button, Modal, ScreenState } from '@epms/ui';
import { KeyBox, VIO_KEY } from './lib';
import { ReportForm } from './ReportForm';
import type { Receipt } from './types';

/** The receipt: the key once, with copy, and the warning that it can't be recovered (M16 §7.2). */
export function ReceiptView({ receipt, onClose }: { receipt: Receipt; onClose?: () => void }) {
  const { t } = useTranslation();
  return (
    <div className="text-center" data-testid="vio-receipt" data-anonymous={receipt.anonymous}>
      <ScreenState kind="success" title={t('vio.receipt.title')} description={t('vio.receipt.sub')} />
      <KeyBox value={receipt.key} />
      <p className="text-[12px] muted mt-3">{t('vio.receipt.note')}</p>
      {onClose && <Button variant="primary" className="mt-5" onClick={onClose} data-testid="vio-receipt-close">{t('vio.receipt.close')}</Button>}
    </div>
  );
}

/** Report a concern (M16 §7.2), from My Requests or a document page (`doc` pre-selects the policy). */
export function ReportModal({ open, onClose, initialDoc }: { open: boolean; onClose: () => void; initialDoc?: string }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const [receipt, setReceipt] = useState<Receipt | null>(null);
  const close = () => { setReceipt(null); onClose(); };
  return (
    <Modal open={open} onOpenChange={(o) => { if (!o) close(); }} size="lg" closeLabel={t('vio.form.cancel')}
      title={<span className="flex items-center gap-3"><span className="tile t-red"><Siren className="ic" aria-hidden /></span>{t('vio.form.title')}</span>}
      description={receipt ? undefined : t('vio.form.sub')}>
      {receipt ? <ReceiptView receipt={receipt} onClose={close} /> : (
        <ReportForm isPublic={false} initialDoc={initialDoc} onCancel={close}
          onDone={(r) => { setReceipt(r); void qc.invalidateQueries({ queryKey: VIO_KEY }); }} />
      )}
    </Modal>
  );
}
