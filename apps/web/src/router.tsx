import { lazy, Suspense } from 'react';
import { createRootRoute, createRoute, createRouter, Navigate, Outlet, useParams, useRouterState } from '@tanstack/react-router';
import { anyOf, perm, type Rule } from '@epms/permissions';
import { Card, ScreenState } from '@epms/ui';
import { AppShell, BareShell } from './shell/AppShell';
import { LoginPage, type LoginSearch } from './modules/iam/pages/LoginPage';
import { itemForPage } from './shell/nav';
import { useSession } from './lib/session';
import { ForbiddenPage, NotFoundPage, Page, PlaceholderPage, RouteErrorPage } from './pages/system';
import { devTools } from './lib/env';
import { iamPages } from './modules/iam/routes';
import { admPages } from './modules/adm/routes';
import { DocumentPage, documentSearch, libPages, LibSearchPage } from './modules/lib/routes';
import type { SearchParams } from './modules/lib/types';
import { autPages, EditorPage, NewDocumentPage } from './modules/authoring/routes';
import { VersionsPage } from './modules/versions/routes';
import { TranslatePage } from './modules/loc/routes';
import { ntfPages } from './modules/ntf/routes';
import { ApprovalPage, WorkflowDesignerPage, wfPages } from './modules/wf/routes';
import { PartnerLibraryPage, PublicDocumentPage, PublishPage } from './modules/pub/routes';
import { CampaignPage, attPages } from './modules/att/routes';
import { QuizBuilderPage } from './modules/trn/routes';
import { OwnerQuestionsPage, TasksPage, ownerInboxRule, prtPages } from './modules/prt/routes';
import { revPages } from './modules/rev/routes';
import { ExceptionPage, excPages } from './modules/exc/routes';
import { ControlPage, FrameworkImportPage, FrameworkPage, cmpPages } from './modules/cmp/routes';
import { CasePage, FollowUpPage, PublicReportPage, vioPages } from './modules/vio/routes';
import { rptPages } from './modules/rpt/routes';
import { tenPages } from './modules/ten/routes';
import { audPages } from './modules/aud/routes';
import { intPages, LinkChatPage } from './modules/int/routes';
import type { TranslateSearch } from './modules/loc/pages/TranslatePage';

/** Module screens by page id; pages without one show the placeholder until their module lands. */
const PAGES: Record<string, React.ComponentType> = { ...iamPages, ...admPages, ...libPages, ...autPages, ...ntfPages, ...wfPages, ...attPages, ...prtPages, ...revPages, ...excPages, ...cmpPages, ...vioPages, ...rptPages, ...tenPages, ...audPages, ...intPages };

/** Pages an external person (Partner Portal, PUB-06) sees instead: the library lists only what is assigned to them. */
const EXTERNAL_PAGES: Record<string, React.ComponentType> = { library: PartnerLibraryPage };

/** Pages outside the sidebar and the permission that opens them. */
const EXTRA_PAGES: Record<string, { rule: Rule; titleKey: string }> = {
  profile: { rule: perm('self.service'), titleKey: 'nav.profile' },
  notifications: { rule: perm('self.service'), titleKey: 'nav.notifications' },
  // Shown under "Import center" in the sidebar, but it needs the people-import permission itself.
  'user-import': { rule: perm('users.import'), titleKey: 'uimp.title' },
};

const Loading = () => <Page><Card><ScreenState kind="loading" /></Card></Page>;

/** Shows the forbidden state (not a redirect) when the permission is missing. The API enforces it independently. */
/** Permission gate (SDC-23); `flag` also requires a tenant feature flag (TEN-04), so a plan-gated screen is forbidden when it is off. */
function Guard({ rule, flag, children }: { rule: Rule; flag?: string; children: React.ReactNode }) {
  const { loading, error, can, flags } = useSession();
  if (loading) return <Page><Card><ScreenState kind="loading" /></Card></Page>;
  if (error) return <Page><Card className="mt-6 max-w-xl mx-auto"><ScreenState kind="error" traceId={error.traceId} onRetry={() => window.location.reload()} /></Card></Page>;
  return can(rule) && (!flag || flags[flag]) ? <>{children}</> : <ForbiddenPage />;
}

/** The sign-in page, public documents and the public speak-up pages have no sidebar or header. */
function RootLayout() {
  const bare = useRouterState({ select: (st) => st.location.pathname.startsWith('/login') || st.location.pathname.startsWith('/public/') || st.location.pathname.startsWith('/speak-up/') || st.location.pathname === '/link-chat' });
  return bare ? <BareShell><Outlet /></BareShell> : <AppShell><Outlet /></AppShell>;
}

const rootRoute = createRootRoute({
  validateSearch: (s: Record<string, unknown>): { modal?: string } => (typeof s.modal === 'string' ? { modal: s.modal } : {}),
  component: RootLayout,
  notFoundComponent: NotFoundPage,
  errorComponent: RouteErrorPage,
});

const indexRoute = createRoute({ getParentRoute: () => rootRoute, path: '/', component: () => <Navigate to="/$page" params={{ page: 'tasks' }} replace /> });
const tasksRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/tasks',
  validateSearch: (s: Record<string, unknown>): { type?: string } => (typeof s.type === 'string' ? { type: s.type } : {}),
  component: () => <Guard rule={perm('self.service')}><Suspense fallback={<Loading />}><TasksPage /></Suspense></Guard>,
});
// Owner inbox (M12 §7.2). Declared as its own path, so it wins over /documents/$code.
const ownerQuestionsRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/questions',
  validateSearch: (s: Record<string, unknown>): { document?: string } => (typeof s.document === 'string' ? { document: s.document } : {}),
  component: () => <Guard rule={ownerInboxRule}><Suspense fallback={<Loading />}><OwnerQuestionsPage /></Suspense></Guard>,
});
const strings = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : typeof v === 'string' ? [v] : []);
const searchRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/search',
  validateSearch: (s: Record<string, unknown>): SearchParams => {
    const out: SearchParams = {};
    if (typeof s.q === 'string') out.q = s.q;
    if (typeof s.modal === 'string') out.modal = s.modal;
    for (const k of ['type', 'cat', 'lang'] as const) { const v = strings(s[k]); if (v.length) out[k] = v; }
    return out;
  },
  component: () => <Guard rule={perm('doc.view_published')}><Suspense fallback={<Loading />}><LibSearchPage /></Suspense></Guard>,
});
// Document page (M03 §7.3): anyone who reads documents; the API returns 404 for documents the reader can't see.
const documentRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/$code',
  component: () => <Guard rule={anyOf(perm('doc.view_published'), perm('doc.view_drafts'))}><Suspense fallback={<Loading />}><DocumentPage /></Suspense></Guard>,
  // G-M12-2 / G-M12-3: the open tab and the content language are kept in the URL (shareable, survive a reload).
  validateSearch: documentSearch,
});
// New document wizard and editor (M04 §7.1–7.2). The API enforces edit and draft visibility itself.
const newDocumentRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/new',
  component: () => <Guard rule={perm('doc.edit')}><Suspense fallback={<Loading />}><NewDocumentPage /></Suspense></Guard>,
});
const editorRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/$code/edit',
  component: () => <Guard rule={anyOf(perm('doc.edit'), perm('doc.view_drafts'))}><Suspense fallback={<Loading />}><EditorPage /></Suspense></Guard>,
});
// Version history and compare (M05 §7.1). The API applies VER-06 and answers 404 for what the reader can't see.
const versionsRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/$code/versions',
  component: () => <Guard rule={anyOf(perm('doc.view_published'), perm('doc.view_drafts'))}><Suspense fallback={<Loading />}><VersionsPage /></Suspense></Guard>,
});
// Translation editor (M06 §7.1). The API answers 404 for an invisible version and 403 for readers who neither edit nor review it.
const translateRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/$code/translate',
  validateSearch: (s: Record<string, unknown>): TranslateSearch => (s.lang === 'en' || s.lang === 'ar' ? { lang: s.lang } : {}),
  component: () => <Guard rule={anyOf(perm('doc.edit'), perm('doc.view_drafts'))}><Suspense fallback={<Loading />}><TranslatePage /></Suspense></Guard>,
});
// The spec's path for bulk import; the sidebar item lives at /import.
const documentImportRoute = createRoute({ getParentRoute: () => rootRoute, path: '/documents/import', component: () => <Navigate to="/$page" params={{ page: 'import' }} replace /> });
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
// Approval task (M08 §7.4), by task code (WT-2291). The API answers 404 for tasks the caller may not see.
const approvalRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/approvals/$taskId',
  component: () => <Guard rule={anyOf(perm('wf.review_approve'), perm('exc.approve'), perm('audit.view'))}><Suspense fallback={<Loading />}><ApprovalPage /></Suspense></Guard>,
});
// Workflow designer (M08 §7.2).
const workflowRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/workflows/$id',
  component: () => <Guard rule={perm('config.documents')}><Suspense fallback={<Loading />}><WorkflowDesignerPage /></Suspense></Guard>,
});
// Publish wizard (M09 §7.1). The API answers 409 when the document has no approved version.
const publishRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/$code/publish',
  component: () => <Guard rule={perm('pub.publish_retire')}><Suspense fallback={<Loading />}><PublishPage /></Suspense></Guard>,
});
// Public document (PUB-07): no sign-in; the API answers 404 unless the tenant flag, the link and the document allow it.
const publicRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/public/$tenant/docs/$slug',
  component: () => <Suspense fallback={null}><PublicDocumentPage /></Suspense>,
});
// Public speak-up pages (M16 §7.3): no sign-in, no identity; the API answers a neutral 404 when the tenant has the module off.
const speakUpFollowRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/speak-up/follow-up',
  component: () => <Suspense fallback={null}><FollowUpPage /></Suspense>,
});
const speakUpReportRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/speak-up/report',
  component: () => <Suspense fallback={null}><PublicReportPage /></Suspense>,
});
// Case workspace (M16 §7.5). The API answers 404 to anyone outside the case team, whatever their permissions.
const caseRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/cases/$ref',
  component: () => <Guard rule={perm('vio.manage_cases')} flag="violations"><Suspense fallback={<Loading />}><CasePage /></Suspense></Guard>,
});
// Campaign detail (M10 §7.4). The API answers 403 without att.manage_campaigns or att.view_status:all.
const campaignRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/campaigns/$id',
  component: () => <Guard rule={anyOf(perm('att.manage_campaigns'), perm('att.view_status', 'all'))}><Suspense fallback={<Loading />}><CampaignPage /></Suspense></Guard>,
});
// Quiz builder (M11 §7.1): the working version unless ?version=. The API answers 403 without edit rights.
const quizRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/documents/$code/quiz',
  validateSearch: (s: Record<string, unknown>): { version?: string } => (typeof s.version === 'string' ? { version: s.version } : {}),
  component: () => <Guard rule={perm('doc.edit')}><Suspense fallback={<Loading />}><QuizBuilderPage /></Suspense></Guard>,
});
// Exception detail (M14 §7.3), by code (EXC-0047). The API answers 404 for exceptions outside the caller's scope (SDC-05).
const exceptionRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/exceptions/$code',
  component: () => <Guard flag="exceptions" rule={anyOf(perm('exc.request'), perm('exc.approve'), perm('exc.view'), perm('doc.edit'))}><Suspense fallback={<Loading />}><ExceptionPage /></Suspense></Guard>,
});
// Frameworks & mapping (M15): the import wizard (?target=&mode=), a framework by id and a control by code. The API scopes the data (cmp.manage_mapping).
const frameworkImportRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/frameworks/import',
  validateSearch: (s: Record<string, unknown>): { target?: string; mode?: string } => ({
    ...(typeof s.target === 'string' && /^[0-9a-f-]{36}$/i.test(s.target) ? { target: s.target } : {}),
    ...(s.mode === 'update' || s.mode === 'version' ? { mode: s.mode } : {}),
  }),
  component: () => <Guard rule={perm('cmp.manage_mapping', 'all')}><Suspense fallback={<Loading />}><FrameworkImportPage /></Suspense></Guard>,
});
const frameworkRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/frameworks/$id',
  validateSearch: (s: Record<string, unknown>): { tab?: string; domain?: string } => ({
    ...(s.tab === 'domains' || s.tab === 'changes' ? { tab: s.tab } : {}),
    ...(typeof s.domain === 'string' && /^[0-9a-f-]{36}$/i.test(s.domain) ? { domain: s.domain } : {}),
  }),
  component: () => <Guard rule={perm('cmp.manage_mapping', 'all', 'view')}><Suspense fallback={<Loading />}><FrameworkPage /></Suspense></Guard>,
});
const controlRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/controls/$code',
  component: () => <Guard rule={perm('cmp.manage_mapping', 'all', 'view')}><Suspense fallback={<Loading />}><ControlPage /></Suspense></Guard>,
});
// Chat account linking (M20 §7.4): the Teams/Slack bot sends the signed-in person here with a one-time token; no sidebar.
const linkChatRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/link-chat',
  validateSearch: (s: Record<string, unknown>): { token?: string } => (typeof s.token === 'string' && s.token.length <= 512 ? { token: s.token } : {}),
  component: () => <Guard rule={perm('self.service')}><Suspense fallback={<Loading />}><LinkChatPage /></Suspense></Guard>,
});
const forbiddenRoute = createRoute({ getParentRoute: () => rootRoute, path: '/403', component: ForbiddenPage });

function ModulePage() {
  const { page } = useParams({ from: '/$page' });
  const { me } = useSession();
  const item = itemForPage(page);
  const extra = EXTRA_PAGES[page];
  if (!item && !extra) return <NotFoundPage />;
  const rule = extra?.rule ?? item!.permission;
  const Screen = (me?.user?.isExternal ? EXTERNAL_PAGES[page] : undefined) ?? PAGES[page];
  return <Guard rule={rule} flag={item?.flag}>{Screen ? <Suspense fallback={<Loading />}><Screen /></Suspense> : <PlaceholderPage titleKey={item?.labelKey ?? extra!.titleKey} />}</Guard>;
}
const pageRoute = createRoute({
  getParentRoute: () => rootRoute, path: '/$page', component: ModulePage,
  validateSearch: (s: Record<string, unknown>): { modal?: string; section?: string; tab?: string; doc?: string; cycle?: string; date?: string; cell?: string; status?: string; risk?: string; department?: string; document?: string; period?: 'ytd' | 'qtr' | '30d'; scope?: 'org' | 'team' | 'own'; export?: string } => ({
    ...(typeof s.modal === 'string' ? { modal: s.modal } : {}), ...(typeof s.section === 'string' ? { section: s.section } : {}),
    ...(typeof s.tab === 'string' ? { tab: s.tab } : {}), ...(typeof s.doc === 'string' ? { doc: s.doc } : {}),
    // M13 Reviews: the outcome modal's cycle and the calendar day (YYYY-MM-DD).
    ...(typeof s.cycle === 'string' ? { cycle: s.cycle } : {}), ...(typeof s.date === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(s.date) ? { date: s.date } : {}),
    // M14 register: the risk-matrix cell (likelihood-impact) and the status filter (also the Documents workspace, e.g. in_review).
    ...(typeof s.cell === 'string' && /^[1-5]-[1-5]$/.test(s.cell) ? { cell: s.cell } : {}), ...(typeof s.status === 'string' && /^[a-z_,]{1,80}$/.test(s.status) ? { status: s.status } : {}),
    // M14 register filters (G-M14-2): risk level(s), department (org unit code), document code.
    ...(typeof s.risk === 'string' && /^[a-z,]{1,40}$/.test(s.risk) ? { risk: s.risk } : {}),
    ...(typeof s.department === 'string' && /^[\w.-]{1,40}$/.test(s.department) ? { department: s.department } : {}),
    ...(typeof s.document === 'string' && /^[\w.-]{1,60}$/.test(s.document) ? { document: s.document } : {}),
    // M17 reporting: the period, the scope and the export a delivery e-mail links to.
    ...(s.period === '30d' || s.period === 'qtr' || s.period === 'ytd' ? { period: s.period } : {}),
    ...(s.scope === 'org' || s.scope === 'team' || s.scope === 'own' ? { scope: s.scope } : {}),
    ...(typeof s.export === 'string' && /^[0-9a-f-]{36}$/i.test(s.export) ? { export: s.export } : {}),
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

const routeTree = rootRoute.addChildren([indexRoute, loginRoute, tasksRoute, ownerQuestionsRoute, searchRoute, documentImportRoute, newDocumentRoute, editorRoute, versionsRoute, translateRoute, publishRoute, quizRoute, documentRoute, approvalRoute, exceptionRoute, frameworkImportRoute, frameworkRoute, controlRoute, workflowRoute, publicRoute, speakUpFollowRoute, speakUpReportRoute, caseRoute, campaignRoute, linkChatRoute, forbiddenRoute, pageRoute, ...devRoutes]);

export const router = createRouter({ routeTree, defaultPreload: 'intent', scrollRestoration: true });

declare module '@tanstack/react-router' {
  interface Register { router: typeof router }
}
