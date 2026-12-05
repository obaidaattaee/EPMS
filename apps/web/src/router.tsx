import { lazy, Suspense } from 'react';
import { createRootRoute, createRoute, createRouter, Navigate, Outlet, useParams, useRouterState } from '@tanstack/react-router';
import { perm, type Rule } from '@epms/permissions';
import { Card, ScreenState } from '@epms/ui';
import { AppShell, BareShell } from './shell/AppShell';
import { LoginPage, type LoginSearch } from './modules/iam/pages/LoginPage';
import { itemForPage } from './shell/nav';
import { useSession } from './lib/session';
import { TasksPage } from './pages/TasksPage';
import { SearchPage } from './pages/SearchPage';
import { ForbiddenPage, NotFoundPage, Page, PlaceholderPage, RouteErrorPage } from './pages/system';
import { devTools } from './lib/env';
import { iamPages } from './modules/iam/routes';
import { admPages } from './modules/adm/routes';

/** Module screens by page id; pages without one show the placeholder until their module lands. */
const PAGES: Record<string, React.ComponentType> = { ...iamPages, ...admPages };

/** Pages outside the sidebar and the permission that opens them. */
const EXTRA_PAGES: Record<string, { rule: Rule; titleKey: string }> = {
  profile: { rule: perm('self.service'), titleKey: 'nav.profile' },
  notifications: { rule: perm('self.service'), titleKey: 'nav.notifications' },
  // Shown under "Import center" in the sidebar, but it needs the people-import permission itself.
  'user-import': { rule: perm('users.import'), titleKey: 'uimp.title' },
};

const Loading = () => <Page><Card><ScreenState kind="loading" /></Card></Page>;

/** Shows the forbidden state (not a redirect) when the permission is missing. The API enforces it independently. */
function Guard({ rule, children }: { rule: Rule; children: React.ReactNode }) {
  const { loading, error, can } = useSession();
  if (loading) return <Page><Card><ScreenState kind="loading" /></Card></Page>;
  if (error) return <Page><Card className="mt-6 max-w-xl mx-auto"><ScreenState kind="error" traceId={error.traceId} onRetry={() => window.location.reload()} /></Card></Page>;
  return can(rule) ? <>{children}</> : <ForbiddenPage />;
}

/** The sign-in page has no sidebar or header. */
function RootLayout() {
  const bare = useRouterState({ select: (st) => st.location.pathname.startsWith('/login') });
  return bare ? <BareShell><Outlet /></BareShell> : <AppShell><Outlet /></AppShell>;
}

const rootRoute = createRootRoute({
  validateSearch: (s: Record<string, unknown>): { modal?: string } => (typeof s.modal === 'string' ? { modal: s.modal } : {}),
  component: RootLayout,
  notFoundComponent: NotFoundPage,
  errorComponent: RouteErrorPage,
});

const indexRoute = createRoute({ getParentRoute: () => rootRoute, path: '/', component: () => <Navigate to="/$page" params={{ page: 'tasks' }} replace /> });
const tasksRoute = createRoute({ getParentRoute: () => rootRoute, path: '/tasks', component: () => <Guard rule={perm('self.service')}><TasksPage /></Guard> });
const searchRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/search',
  validateSearch: (s: Record<string, unknown>): { q?: string; modal?: string } => ({ ...(typeof s.q === 'string' ? { q: s.q } : {}), ...(typeof s.modal === 'string' ? { modal: s.modal } : {}) }),
  component: () => <Guard rule={perm('doc.view_published')}><SearchPage /></Guard>,
});
const loginRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/login',
  validateSearch: (s: Record<string, unknown>): LoginSearch => {
    const out: LoginSearch = {};
    if (typeof s.error === 'string') out.error = s.error;
    if (typeof s.returnUrl === 'string') out.returnUrl = s.returnUrl;
    if (s.signedOut !== undefined) out.signedOut = 1;
    return out;
  },
  component: LoginPage,
});
const forbiddenRoute = createRoute({ getParentRoute: () => rootRoute, path: '/403', component: ForbiddenPage });

function ModulePage() {
  const { page } = useParams({ from: '/$page' });
  const item = itemForPage(page);
  const extra = EXTRA_PAGES[page];
  if (!item && !extra) return <NotFoundPage />;
  const rule = extra?.rule ?? item!.permission;
  const Screen = PAGES[page];
  return <Guard rule={rule}>{Screen ? <Suspense fallback={<Loading />}><Screen /></Suspense> : <PlaceholderPage titleKey={item?.labelKey ?? extra!.titleKey} />}</Guard>;
}
const pageRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/$page', component: ModulePage,
  validateSearch: (s: Record<string, unknown>): { modal?: string; section?: string } => ({
    ...(typeof s.modal === 'string' ? { modal: s.modal } : {}), ...(typeof s.section === 'string' ? { section: s.section } : {}),
  }),
});

// Dev pages are code-split: ECharts and the kit never load for normal users.
const DesignKitPage = lazy(() => import('./pages/DesignKitPage').then((m) => ({ default: m.DesignKitPage })));
const SamplePage = lazy(() => import('./pages/SamplePage').then((m) => ({ default: m.SamplePage })));

// Dev-only routes: see src/lib/env.ts.
const devRoutes = devTools
  ? [
      createRoute({ getParentRoute: () => rootRoute, path: '/dev/design-kit', component: () => <Suspense fallback={<Loading />}><DesignKitPage /></Suspense> }),
      createRoute({ getParentRoute: () => rootRoute, path: '/dev/sample', component: () => <Guard rule={perm('self.service')}><Suspense fallback={<Loading />}><SamplePage /></Suspense></Guard> }),
    ]
  : [];

const routeTree = rootRoute.addChildren([indexRoute, loginRoute, tasksRoute, searchRoute, forbiddenRoute, pageRoute, ...devRoutes]);

export const router = createRouter({ routeTree, defaultPreload: 'intent', scrollRestoration: true });

declare module '@tanstack/react-router' {
  interface Register { router: typeof router }
}
