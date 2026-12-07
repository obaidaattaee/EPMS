import { Link } from '@tanstack/react-router';
import { FileText } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Card, ScreenState, StatusChip, TableSkeleton, Tag, type LifecycleStatus } from '@epms/ui';
import { Page } from '../../../pages/system';
import { useBilingual } from '../../iam/lib';
import { useFmt } from '../../adm/components';
import { PUB_KEY } from '../lib';
import type { ExternalDocument } from '../types';

/** Partner Portal library (PUB-06): only the documents assigned to the external person; there is no "browse all". */
export function PartnerLibraryPage() {
  const { t } = useTranslation();
  const L = useBilingual();
  const fmt = useFmt();
  const q = useApiQuery<{ items: ExternalDocument[] }>([...PUB_KEY, 'partner'], '/pub/external/documents');
  return (
    <Page title={t('pub.ext.title')} subtitle={t('pub.ext.sub')}>
      <Card data-testid="partner-library">
        {q.isPending ? <TableSkeleton rows={3} cols={3} /> : q.error ? <ScreenState kind="error" traceId={q.error.traceId} onRetry={() => void q.refetch()} />
          : q.data.items.length === 0 ? <ScreenState kind="empty" title={t('pub.ext.empty')} description={t('pub.ext.emptyD')} />
            : (
              <ul>
                {q.data.items.map((d) => (
                  <li key={d.id} className="flex flex-wrap items-center gap-3 px-5 py-4 border-t first:border-t-0 border-[var(--border)]" data-testid="partner-doc">
                    <span className="tile sm t-green" aria-hidden><FileText className="ic" /></span>
                    <div className="flex-1 min-w-[220px]">
                      <Link to="/documents/$code" params={{ code: d.code }} className="font-semibold hover:underline" dir="auto">{L(d.titleEn, d.titleAr)}</Link>
                      <div className="flex flex-wrap items-center gap-1.5 mt-1">
                        <Tag className="font-mono">{d.code}</Tag>
                        {d.currentVersionLabel && <Tag>{t('lib.versionN', { v: d.currentVersionLabel })}</Tag>}
                        {d.effectiveDate && <span className="text-[12px] muted">{t('lib.col.effective')}: {fmt.day(d.effectiveDate)}</span>}
                      </div>
                    </div>
                    <StatusChip status={d.status as LifecycleStatus} />
                  </li>
                ))}
              </ul>
            )}
      </Card>
    </Page>
  );
}
