import { useTranslation } from '@epms/i18n';
import { Card, CardHeader, ScreenState } from '@epms/ui';
import { ListChecks } from 'lucide-react';
import { Page } from './system';

/** My Tasks placeholder: the real list arrives with attestation (M10) and workflow (M08). */
export function TasksPage() {
  const { t } = useTranslation();
  return (
    <Page title={t('nav.tasks')}>
      <Card>
        <CardHeader title={t('nav.tasks')} icon={<ListChecks />} count={0} />
        <ScreenState kind="empty" title={t('tasks.empty.t')} description={t('tasks.empty.d')} />
      </Card>
      <p className="muted text-[12.5px] mt-3">{t('tasks.comingSoon')}</p>
    </Page>
  );
}
