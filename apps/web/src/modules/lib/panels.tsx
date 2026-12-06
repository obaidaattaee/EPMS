import { useTranslation } from '@epms/i18n';
import { Chip } from '@epms/ui';
import { useLabels } from './lib';
import type { DocumentDetail } from './types';

/** M03's own side panel: frameworks the document is mapped to (codes now; M15 adds controls). */
export function FrameworksPanel({ detail }: { detail: DocumentDetail }) {
  const { t } = useTranslation();
  const lbl = useLabels();
  const ids = detail.document.frameworkIds;
  if (!ids.length) return <p className="muted text-[13px]">{t('lib.doc.noFrameworks')}</p>;
  return <div className="flex flex-wrap gap-1.5" data-testid="frameworks">{ids.map((id) => <Chip key={id} tone="teal" dot={false}>{lbl.framework(id)}</Chip>)}</div>;
}
