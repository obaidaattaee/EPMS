import { useRouter, type ErrorComponentProps } from '@tanstack/react-router';
import { useTranslation } from '@epms/i18n';
import { ApiError } from '@epms/api-client';
import { Card, ScreenState } from '@epms/ui';
import { reportError } from '../lib/telemetry';

export function Page({ children, title, subtitle, actions }: { children: React.ReactNode; title?: string; subtitle?: string; actions?: React.ReactNode }) {
  return (
    <div className="page">
      {(title || actions) && (
        <div className="page-h">
          <div>{title && <h2 className="page-title">{title}</h2>}{subtitle && <p className="page-sub">{subtitle}</p>}</div>
          {actions && <div className="flex gap-2 flex-wrap">{actions}</div>}
        </div>
      )}
      {children}
    </div>
  );
}

export function ForbiddenPage() {
  return <Page><Card className="mt-6 max-w-xl mx-auto"><ScreenState kind="forbidden" homeHref="/tasks" /></Card></Page>;
}

export function NotFoundPage() {
  return <Page><Card className="mt-6 max-w-xl mx-auto"><ScreenState kind="notFound" action={<a className="btn btn-secondary btn-sm" href="/tasks">{useTranslation().t('state.home')}</a>} /></Card></Page>;
}

/** Route error boundary: error state with trace id, reported to telemetry. */
export function RouteErrorPage({ error, reset }: ErrorComponentProps) {
  const router = useRouter();
  const traceId = error instanceof ApiError ? error.traceId : undefined;
  reportError(error, traceId);
  return (
    <Page>
      <Card className="mt-6 max-w-xl mx-auto">
        <ScreenState kind="error" traceId={traceId} onRetry={() => { reset(); void router.invalidate(); }} />
      </Card>
    </Page>
  );
}

export function PlaceholderPage({ titleKey }: { titleKey: string }) {
  const { t } = useTranslation();
  return (
    <Page title={t(titleKey)}>
      <Card><ScreenState kind="empty" title={t(titleKey)} description={t('page.placeholder')} /></Card>
    </Page>
  );
}
