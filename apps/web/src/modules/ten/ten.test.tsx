import type { ReactNode } from 'react';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { isDomain, quotaLevel } from './lib';
import { isComplete } from './pages/OnboardingPage';
import type { OperatorAccessRow } from './types';

const session = vi.hoisted(() => ({ perms: new Set<string>(['self.service', 'config.org', 'operator_access.approve']) }));
vi.mock('../../lib/session', () => ({
  useSession: () => ({ me: { userId: 'u09' }, can: (r: unknown) => session.perms.has(String((r as { perm: string }).perm)) }),
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params, className, ...rest }: { children: ReactNode; to: string; params?: Record<string, string>; className?: string }) =>
    <a href={params?.page ? `/${params.page}` : to} className={className} {...(rest as object)}>{children}</a>,
}));
vi.mock('@epms/ui', async (orig) => ({ ...(await orig<typeof import('@epms/ui')>()), Chart: ({ label }: { label: string }) => <div role="img" aria-label={label} /> }));

type Route = unknown | ((init: RequestInit) => unknown);
function mockFetch(routes: Record<string, Route>) {
  const calls: { method: string; path: string; body: unknown }[] = [];
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const url = new URL(String(input), 'http://nour.localhost');
    const method = (init.method ?? 'GET').toUpperCase();
    const path = url.pathname.replace('/api/v1', '');
    calls.push({ method, path, body: init.body ? JSON.parse(String(init.body)) : undefined });
    const v = routes[`${method} ${path}`];
    if (v === undefined) return new Response(JSON.stringify({ code: 'not_found', title: 'Not found' }), { status: 404 });
    const data = typeof v === 'function' ? (v as (i: RequestInit) => unknown)(init) : v;
    if (data && typeof data === 'object' && 'status' in (data as object) && typeof (data as { status: unknown }).status === 'number')
      return new Response(JSON.stringify(data), { status: (data as { status: number }).status });
    return new Response(JSON.stringify(data), { status: 200 });
  }));
  return calls;
}
function wrap(ui: ReactNode) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={qc}>{ui}</QueryClientProvider>);
}

beforeEach(() => { localStorage.clear(); sessionStorage.clear(); session.perms = new Set(['self.service', 'config.org', 'operator_access.approve']); });
afterEach(() => vi.unstubAllGlobals());

describe('rules', () => {
  it('quota levels: warn from 80 %, blocked at 100 %', () => {
    expect(quotaLevel(79.9)).toBe('ok');
    expect(quotaLevel(80)).toBe('warn');
    expect(quotaLevel(100)).toBe('blocked');
    expect(quotaLevel(130)).toBe('blocked');
  });
  it('custom domain shape', () => {
    expect(isDomain('policies.nour.example')).toBe(true);
    expect(isDomain('Policies.Nour.Example')).toBe(true);
    expect(isDomain('nour')).toBe(false);
    expect(isDomain('https://policies.nour.example')).toBe(false);
    expect(isDomain('-bad.example.com')).toBe(false);
    expect(isDomain('10.0.0.1')).toBe(false);
  });
  it('a skipped onboarding step counts as complete', () => {
    expect(isComplete({ key: 'sso', status: 'skipped', auto: false, completedAt: null, skipReason: 'later' })).toBe(true);
    expect(isComplete({ key: 'sso', status: 'pending', auto: true, completedAt: null, skipReason: null })).toBe(false);
  });
});

const SUB = {
  plan: { id: 'p', code: 'enterprise', nameEn: 'Enterprise', nameAr: 'المؤسسات', descriptionEn: '', descriptionAr: '' }, edition: 'shared', region: 'ksa', renewsAt: '2027-01-10T00:00:00Z',
  features: [{ key: 'ai.assistant', enabled: true }, { key: 'byok', enabled: false }],
  quotas: [{ kind: 'users', used: 850, limit: 1000, pct: 85 }, { kind: 'storage', used: 100 * 1024 ** 3, limit: 100 * 1024 ** 3, pct: 100 }, { kind: 'ai_tokens', used: 10, limit: 1000, pct: 1 }, { kind: 'documents', used: 30, limit: null, pct: 0 }],
  trend: [{ month: '2026-01', activeUsers: 700, storageBytes: 10 * 1024 ** 3 }],
};

describe('subscription page', () => {
  it('colours quotas at 80 % and 100 % and shows the fixed region', async () => {
    mockFetch({ 'GET /tenant/subscription': SUB });
    const { SubscriptionPage } = await import('./pages/SubscriptionPage');
    wrap(<SubscriptionPage />);
    const cards = await screen.findAllByTestId('ten-quota');
    expect(cards.map((c) => c.getAttribute('data-level'))).toEqual(['warn', 'blocked', 'ok', 'ok']);
    expect(within(cards[0]!).getByTestId('ten-quota-line')).toHaveTextContent('Above 80% — consider upgrading');
    expect(within(cards[1]!).getByTestId('ten-quota-line')).toHaveTextContent('new items are blocked');
    expect(cards[1]).toHaveTextContent('100 GB / 100 GB');
    expect(cards[3]).toHaveTextContent('unlimited');
    expect(screen.getByTestId('ten-region')).toHaveTextContent('Data region: KSA (Riyadh) — fixed');
    expect(screen.getByTestId('ten-plan')).toHaveTextContent('AI assistant');
    expect(screen.getByTestId('ten-plan')).not.toHaveTextContent('BYOK');
    expect(screen.getByText(/only new creations are blocked/)).toBeInTheDocument();
  });
});

describe('quota banner', () => {
  it('shows tenant admins the 100 % state and can be dismissed', async () => {
    mockFetch({ 'GET /tenant/quota-status': { quotas: [{ kind: 'storage', pct: 100, blocked: true }, { kind: 'users', pct: 85, blocked: false }] } });
    const { QuotaBanner } = await import('./QuotaBanner');
    wrap(<QuotaBanner />);
    const banner = await screen.findByTestId('quota-banner');
    expect(banner).toHaveAttribute('data-level', '100');
    expect(banner).toHaveTextContent('Storage · Users');
    await userEvent.click(screen.getByTestId('quota-banner-dismiss'));
    expect(screen.queryByTestId('quota-banner')).toBeNull();
  });
  it('is hidden from people without config.org', async () => {
    session.perms = new Set(['self.service']);
    mockFetch({ 'GET /tenant/quota-status': { quotas: [{ kind: 'storage', pct: 100, blocked: true }] } });
    const { QuotaBanner } = await import('./QuotaBanner');
    const { container } = wrap(<QuotaBanner />);
    await waitFor(() => expect(fetch).toHaveBeenCalled());
    await act(async () => { await new Promise((r) => setTimeout(r, 20)); });
    expect(container.querySelector('[data-testid="quota-banner"]')).toBeNull();
  });
});

describe('operator access section', () => {
  it('approves a pending request and revokes an active one', async () => {
    let rows: OperatorAccessRow[] = [
      { id: 'a', operatorName: 'Ops · Faris', reason: 'Investigate slow search (ticket #4471)', ticketRef: '#4471', windowHours: 2, status: 'pending', active: false, requestedAt: '2026-12-16T08:00:00Z', startsAt: null, endsAt: null },
      { id: 'b', operatorName: 'Ops · Lama', reason: 'Assist framework import mapping', ticketRef: null, windowHours: 4, status: 'approved', active: true, requestedAt: '2026-12-16T07:00:00Z', startsAt: '2026-12-16T07:05:00Z', endsAt: '2026-12-16T11:05:00Z' },
    ];
    const calls = mockFetch({
      'GET /tenant/operator-access': () => rows,
      'POST /tenant/operator-access/a/approve': () => { rows = rows.map((r) => (r.id === 'a' ? { ...r, status: 'approved', active: true, endsAt: '2026-12-16T12:00:00Z' } : r)); return rows[0]; },
      'POST /tenant/operator-access/b/revoke': () => { rows = rows.map((r) => (r.id === 'b' ? { ...r, status: 'revoked', active: false } : r)); return rows[1]; },
    });
    const { OperatorAccessSection } = await import('./OperatorAccessSection');
    wrap(<OperatorAccessSection />);
    const list = await screen.findAllByTestId('ten-op-row');
    expect(list[0]).toHaveAttribute('data-status', 'pending');
    expect(within(list[1]!).getByTestId('ten-op-until')).toBeInTheDocument();
    await userEvent.click(within(list[0]!).getByTestId('ten-op-approve'));
    await waitFor(() => expect(screen.getAllByTestId('ten-op-row')[0]).toHaveAttribute('data-active', 'true'));
    await userEvent.click(within(screen.getAllByTestId('ten-op-row')[1]!).getByTestId('ten-op-revoke'));
    await waitFor(() => expect(screen.getAllByTestId('ten-op-row')[1]).toHaveAttribute('data-status', 'revoked'));
    expect(calls.filter((c) => c.method === 'POST').map((c) => c.path)).toEqual(['/tenant/operator-access/a/approve', '/tenant/operator-access/b/revoke']);
    expect(screen.getByText(/tagged "operator"/)).toBeInTheDocument();
  });
});

describe('domains page', () => {
  it('validates the domain, then shows the CNAME and TXT records', async () => {
    const calls = mockFetch({
      'GET /tenant/domains': { subdomain: 'nour', host: 'nour.epms.example', customDomain: null, customDomainStatus: null, records: [], failureReason: null },
      'PUT /tenant/custom-domain': { subdomain: 'nour', host: 'nour.epms.example', customDomain: 'policies.nour.example', customDomainStatus: 'pending_dns', failureReason: null,
        records: [{ type: 'CNAME', name: 'policies.nour.example', value: 'nour.epms.example' }, { type: 'TXT', name: '_epms.policies.nour.example', value: 'epms-verify=abc' }] },
      'GET /me/tenants': [{ slug: 'nour', nameEn: 'Nour Holding Co.', nameAr: 'شركة نور القابضة', current: true, url: 'http://nour.localhost:5173' }, { slug: 'test-b', nameEn: 'Test Tenant B', nameAr: 'ب', current: false, url: 'http://test-b.localhost:5173' }],
    });
    const { DomainsPage } = await import('./pages/DomainsPage');
    wrap(<DomainsPage />);
    expect(await screen.findByTestId('ten-dom-host')).toHaveTextContent('https://nour.epms.example');
    await userEvent.type(screen.getByTestId('ten-dom-input'), 'not a domain');
    await userEvent.click(screen.getByTestId('ten-dom-add'));
    expect(screen.getByText('Enter a valid domain name')).toBeInTheDocument();
    await userEvent.clear(screen.getByTestId('ten-dom-input'));
    await userEvent.type(screen.getByTestId('ten-dom-input'), 'Policies.Nour.Example');
    await userEvent.click(screen.getByTestId('ten-dom-add'));
    expect(await screen.findByTestId('ten-dom-status')).toHaveAttribute('data-status', 'pending_dns');
    expect(screen.getByTestId('ten-dom-records')).toHaveTextContent('CNAME');
    expect(screen.getByTestId('ten-dom-records')).toHaveTextContent('epms-verify=abc');
    expect(calls.find((c) => c.method === 'PUT')!.body).toEqual({ domain: 'policies.nour.example' });
    const orgs = await screen.findAllByTestId('ten-org');
    expect(orgs).toHaveLength(2);
    expect(orgs[0]).toHaveAttribute('data-current', 'true');
  });
});

describe('onboarding page', () => {
  const steps = (over: Record<string, string> = {}) => ['admin', 'languages', 'branding', 'sso', 'org_data', 'frameworks']
    .map((key) => ({ key, status: over[key] ?? (key === 'admin' || key === 'languages' ? 'done' : 'pending'), auto: key === 'sso' || key === 'org_data', completedAt: null, skipReason: null }));
  it('shows progress, opens the first open step and needs a reason to skip', async () => {
    let state = { tenantNameEn: 'Acme Industries', tenantNameAr: 'أكمي', admin: { name: 'Acme Admin', email: 'admin@acme.example' }, done: 2, total: 6, pct: 33, steps: steps() };
    const calls = mockFetch({
      'GET /tenant/onboarding': () => state,
      'PUT /tenant/onboarding/branding': (init: RequestInit) => {
        const b = JSON.parse(String(init.body)) as { status: string };
        state = { ...state, done: 3, pct: 50, steps: steps({ branding: b.status }) };
        return state;
      },
    });
    const { OnboardingPage } = await import('./pages/OnboardingPage');
    wrap(<OnboardingPage />);
    expect(await screen.findByTestId('ten-onb-count')).toHaveTextContent('2 of 6 setup steps complete');
    expect(screen.getByTestId('ten-onboarding')).toHaveTextContent('Welcome to EPMS, Acme Industries');
    expect(screen.getAllByTestId('ten-onb-step')).toHaveLength(6);
    expect(screen.getByTestId('ten-onb-status')).toHaveTextContent('Pending');
    await userEvent.click(screen.getByTestId('ten-onb-skip'));
    expect(screen.getByTestId('ten-onb-skip-confirm')).toBeDisabled();
    await userEvent.type(screen.getByTestId('ten-onb-skip-reason'), 'Brand pack arrives next month');
    await userEvent.click(screen.getByTestId('ten-onb-skip-confirm'));
    await waitFor(() => expect(screen.getByTestId('ten-onb-pct')).toHaveTextContent('50%'));
    expect(calls.find((c) => c.method === 'PUT')!.body).toEqual({ status: 'skipped', reason: 'Brand pack arrives next month' });
  });
  it('shows the RTL tag next to Arabic on the languages step', async () => {
    mockFetch({ 'GET /tenant/onboarding': { tenantNameEn: 'Acme', tenantNameAr: 'أكمي', admin: null, done: 0, total: 6, pct: 0, steps: steps({ admin: 'pending', languages: 'pending' }) } });
    const { OnboardingPage } = await import('./pages/OnboardingPage');
    wrap(<OnboardingPage />);
    await userEvent.click((await screen.findAllByTestId('ten-onb-step'))[1]!);
    expect(screen.getByTestId('ten-onb-rtl')).toHaveTextContent('RTL');
  });
});
