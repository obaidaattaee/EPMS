import { useSearch } from '@tanstack/react-router';
import { useTranslation } from '@epms/i18n';
import { Card, ScreenState } from '@epms/ui';
import { Page } from './system';

/** `/search?q=` target for the header search; results arrive with the library module (M03). */
export function SearchPage() {
  const { t } = useTranslation();
  const { q } = useSearch({ from: '/search' });
  return (
    <Page title={t('nav.search')} subtitle={q}>
      <Card><ScreenState kind="empty" title={t('nav.search')} description={t('page.placeholder')} /></Card>
    </Page>
  );
}
