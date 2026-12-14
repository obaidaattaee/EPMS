import { Link } from '@tanstack/react-router';
import { FileWarning } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import type { DocumentDetail } from '../lib/types';

/** Document header action (M14 §7.1): "Request exception" on a published document opens the request form with it pre-filled. */
export function RequestExceptionAction({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const d = detail.document;
  if (d.status !== 'published') return null;
  return (
    <Link to="/$page" params={{ page: 'requests' }} search={{ section: 'exceptions', modal: 'add', doc: d.code }} className="btn btn-secondary btn-sm" data-testid="doc-request-exception">
      <FileWarning className="ic" aria-hidden />{t('exc.mine.new')}
    </Link>
  );
}
