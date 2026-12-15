import { useEffect } from 'react';
import { useTranslation } from '@epms/i18n';
import { Card, DirectionProvider, ScreenState, Toaster } from '@epms/ui';
import { setLanguage } from './lib/api';
import { matchRoute, sectionOf, useLocation, type Route } from './lib/router';
import { P, SessionProvider, useMeQuery, useOperator } from './lib/session';
import { Shell } from './shell/Shell';
import { LoginPage } from './pages/LoginPage';
import { TenantsPage } from './pages/TenantsPage';
import { TenantPage } from './pages/TenantPage';
import { NewTenantPage } from './pages/NewTenantPage';
import { PlansPage } from './pages/PlansPage';
import { AccessPage } from './pages/AccessPage';
import { HealthPage } from './pages/HealthPage';

const TITLES: Record<Route['id'], string> = {
  tenants: 'nav.tenants', 'tenant-new': 'op.tenants.new', tenant: 'op.tenant.title', plans: 'op.nav.plans', access: 'op.nav.access', health: 'op.nav.health',
  login: 'op.login.title', notFound: 'state.notfound.t',
};
/** Platform permission each route needs (the API checks it again). */
const NEEDS: Partial<Record<Route['id'], string>> = {
  tenants: P.tenantsView, tenant: P.tenantsView, 'tenant-new': P.tenantsManage, plans: P.tenantsView, access: P.accessRequest, health: P.healthView,
};

function Screen({ route }: { route: Route }) {
  const { can } = useOperator();
  const need = NEEDS[route.id];
  if (need && !can(need)) return <div className="page"><Card className="mt-6 max-w-xl mx-auto"><ScreenState kind="forbidden" homeHref="/tenants" /></Card></div>;
  switch (route.id) {
    case 'tenants': return <TenantsPage />;
    case 'tenant': return <TenantPage tenantId={route.tenantId} />;
    case 'tenant-new': return <NewTenantPage />;
    case 'plans': return <PlansPage />;
    case 'access': return <AccessPage />;
    case 'health': return <HealthPage />;
    default: return <div className="page"><Card className="mt-6 max-w-xl mx-auto"><ScreenState kind="notFound" homeHref="/tenants" /></Card></div>;
  }
}

/** Operator console (M19 §7.1): separate app, separate realm, platform permissions only. */
export function App() {
  const { t, i18n } = useTranslation();
  useEffect(() => { setLanguage(() => i18n.language || 'en'); }, [i18n]);
  const { pathname, search } = useLocation();
  const me = useMeQuery();
  const dir = i18n.language === 'ar' ? 'rtl' : 'ltr';
  const route = matchRoute(pathname);

  let body;
  if (me.loading) body = <div className="min-h-screen grid place-items-center"><ScreenState kind="loading" /></div>;
  else if (!me.data) {
    const code = me.error?.code;
    if (me.error?.status === 401 || code === 'operator_unauthenticated') body = <LoginPage reason={search.get('signedOut') ? 'signed_out' : undefined} />;
    else if (code === 'mfa_required') body = <LoginPage reason="mfa_required" />;
    else body = <div className="min-h-screen grid place-items-center p-4"><Card className="max-w-xl w-full"><ScreenState kind="error" traceId={me.error?.traceId} onRetry={me.refetch} /></Card></div>;
  } else if (route.id === 'login') {
    body = <LoginPage />;
  } else {
    body = (
      <SessionProvider me={me.data}>
        <Shell section={sectionOf(route)} title={t(TITLES[route.id])}><Screen route={route} /></Shell>
      </SessionProvider>
    );
  }
  return <DirectionProvider dir={dir}>{body}<Toaster dir={dir} /></DirectionProvider>;
}
