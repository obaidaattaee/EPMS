import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from './App';
import { ME, NOUR, PLANS, go, mockApi } from './test-utils';

vi.mock('@epms/ui', async (orig) => ({
  ...(await orig<typeof import('@epms/ui')>()),
  Chart: ({ label }: { label: string }) => <div role="img" aria-label={label} />,
}));

const STATS = { tenants: 8, users: 54210, uptime30d: 99.97, aiTokensMonth: 14_900_000, usersByRegion: [{ region: 'ksa', users: 40000 }], tenantsByEdition: [{ edition: 'shared', tenants: 6 }], platformUsers: [{ month: '2026-01', users: 18000 }] };
const ACCESS = [
  { id: 'r1', tenantId: NOUR.id, tenantSlug: 'nour', tenantNameEn: NOUR.nameEn, tenantNameAr: NOUR.nameAr, reason: 'Investigate slow search (ticket #4471)', ticketRef: '#4471', windowHours: 2, status: 'pending', active: false, requestedBy: 'Ops · Faris', requestedAt: '2026-12-15T10:00:00Z', decidedAt: null, startsAt: null, endsAt: null, remainingMinutes: null },
  { id: 'r2', tenantId: NOUR.id, tenantSlug: 'nour', tenantNameEn: NOUR.nameEn, tenantNameAr: NOUR.nameAr, reason: 'Assist framework import mapping', ticketRef: null, windowHours: 4, status: 'approved', active: true, requestedBy: 'Ops · Lama', requestedAt: '2026-12-15T09:00:00Z', decidedAt: '2026-12-15T09:10:00Z', startsAt: '2026-12-15T09:10:00Z', endsAt: '2026-12-15T13:10:00Z', remainingMinutes: 95 },
];
const detail = (over: Record<string, unknown> = {}) => ({
  tenant: { ...NOUR, legalEntity: 'Nour Holding Co. LLC', primaryContactEmail: 'it@nour.sa', subdomain: 'nour', customDomain: null, customDomainStatus: null, defaultLanguage: 'en', languages: ['en', 'ar'], trialEndsAt: null },
  kpis: { activeUsers: 1284, documents: 312, storageBytes: 48 * 1024 ** 3, aiTokensMonth: 4_200_000, activeUsersTrend: [1, 2, 3] },
  dau: [{ day: '2026-12-01', users: 700 }],
  features: [{ key: 'ai.assistant', enabled: true, planEnabled: true, overridden: false, reason: null }, { key: 'siem.streaming', enabled: true, planEnabled: false, overridden: true, reason: 'Pilot' }],
  termination: null, regionMigrations: [], ...over,
});

const signedIn = (extra: Record<string, unknown> = {}) => mockApi({
  'GET /me': ME, 'GET /stats': STATS, 'GET /tenants': { items: [NOUR], nextCursor: null, total: 1 }, 'GET /access-requests': ACCESS, 'GET /plans': PLANS,
  'GET /regions': [{ key: 'ksa', nameEn: 'Saudi Arabia', nameAr: 'السعودية', cityEn: 'Riyadh', cityAr: 'الرياض', noteEn: 'CST-registered', noteAr: 'مسجّل لدى الهيئة' }],
  ...extra,
});

beforeEach(() => { localStorage.clear(); });
afterEach(() => { vi.unstubAllGlobals(); go('/'); });

describe('sign-in', () => {
  it('shows the operator sign-in on 401 and links to the operator BFF', async () => {
    mockApi({ 'GET /me': { status: 401, code: 'operator_unauthenticated' } });
    go('/tenants');
    render(<App />);
    const link = await screen.findByTestId('op-signin');
    expect(link.getAttribute('href')).toBe('/operator-bff/login?returnUrl=%2Ftenants');
  });
  it('explains that MFA is required', async () => {
    mockApi({ 'GET /me': { status: 403, code: 'mfa_required' } });
    render(<App />);
    expect(await screen.findByTestId('op-mfa')).toHaveTextContent(/two-step|MFA/i);
  });
});

describe('tenants', () => {
  it('shows the platform menu with the pending access badge, hero stats and usage rows (no content)', async () => {
    signedIn();
    go('/tenants');
    render(<App />);
    expect(await screen.findByTestId('op-tenant-row')).toHaveTextContent('Nour Holding Co.');
    const nav = screen.getByRole('navigation');
    for (const label of ['Tenants', 'Plans', 'Health', 'Operator access']) expect(nav).toHaveTextContent(label);
    expect(await within(nav).findByTestId('nav-badge')).toHaveTextContent('1');
    expect(screen.getByTestId('op-hero-stats')).toHaveTextContent('54,210');
    expect(screen.getByTestId('op-tenant-row')).toHaveTextContent('nour.epms.example');
    expect(screen.getByText(/no tenant content is visible here/i)).toBeInTheDocument();
  });
  it('hides New tenant without the manage permission', async () => {
    signedIn({ 'GET /me': { ...ME, permissions: ['platform.tenants.view'] } });
    go('/tenants');
    render(<App />);
    await screen.findByTestId('op-tenant-row');
    expect(screen.queryByTestId('op-new-tenant')).toBeNull();
    expect(screen.getByRole('navigation')).not.toHaveTextContent('Operator access');
  });
});

describe('new tenant wizard', () => {
  it('blocks a taken subdomain, then creates the tenant and shows provisioning', async () => {
    const user = userEvent.setup();
    let polls = 0;
    const { calls } = signedIn({
      'GET /subdomains/nour/availability': { name: 'nour', available: false, reason: 'taken' },
      'GET /subdomains/acme/availability': { name: 'acme', available: true, reason: null },
      'POST /tenants': { tenantId: 't-acme', status: 'provisioning', steps: ['kms', 'identity', 'database', 'search', 'invitation'].map((key) => ({ key, status: key === 'kms' ? 'done' : 'pending' })) },
      'GET /tenants/t-acme/provisioning': () => { polls++; return { tenantId: 't-acme', status: 'active', steps: ['kms', 'identity', 'database', 'search', 'invitation'].map((key) => ({ key, status: 'done' })) }; },
    });
    go('/tenants/new');
    render(<App />);
    await user.click(await screen.findByTestId('op-new-next'));
    expect(screen.getAllByText('Required').length).toBeGreaterThan(0);
    await user.type(screen.getByTestId('op-new-name'), 'Acme Industries');
    await user.type(screen.getByTestId('op-new-legal'), 'Acme Industries LLC');
    await user.click(screen.getByTestId('op-new-next'));
    await user.click(await screen.findByTestId('op-region-ksa'));
    expect(screen.getByText(/cannot be changed later/i)).toBeInTheDocument();
    await user.click(screen.getByTestId('op-new-next'));
    await user.click(await screen.findByTestId('op-plan-enterprise'));
    await user.click(screen.getByTestId('op-new-next'));
    await user.type(await screen.findByTestId('op-new-sub'), 'nour');
    await waitFor(() => expect(screen.getByTestId('op-sub-status')).toHaveAttribute('data-state', 'taken'));
    expect(screen.getByTestId('op-sub-status')).toHaveTextContent('Taken');
    expect(screen.getByTestId('op-new-next')).toBeDisabled();
    await user.clear(screen.getByTestId('op-new-sub'));
    await user.type(screen.getByTestId('op-new-sub'), 'admin');
    expect(screen.getByTestId('op-sub-status')).toHaveAttribute('data-state', 'reserved');
    await user.clear(screen.getByTestId('op-new-sub'));
    await user.type(screen.getByTestId('op-new-sub'), 'acme');
    await waitFor(() => expect(screen.getByTestId('op-sub-status')).toHaveTextContent('Available ✓'));
    await user.type(screen.getByTestId('op-new-admin'), 'admin@acme.com');
    await user.click(screen.getByTestId('op-new-next'));
    expect(screen.getByTestId('op-new-summary')).toHaveTextContent('acme.epms.example');
    await user.click(screen.getByTestId('op-new-next'));
    expect(await screen.findByTestId('op-prov-steps')).toBeInTheDocument();
    const post = calls.find((c) => c.method === 'POST' && c.path === '/tenants')!;
    expect(post.body).toMatchObject({ nameEn: 'Acme Industries', region: 'ksa', edition: 'shared', planId: 'p-ent', subdomain: 'acme', adminEmail: 'admin@acme.com' });
    expect(post.headers['X-CSRF-Token']).toBe('csrf-1');
    await waitFor(() => expect(screen.getByText('Tenant created')).toBeInTheDocument(), { timeout: 4000 });
    expect(polls).toBeGreaterThan(0);
  });
});

describe('tenant detail', () => {
  it('marks overrides, asks a reason before a flag change and sends it', async () => {
    const user = userEvent.setup();
    const { calls } = signedIn({ [`GET /tenants/${NOUR.id}`]: detail(), [`PUT /tenants/${NOUR.id}/features/ai.assistant`]: detail() });
    go(`/tenants/${NOUR.id}`);
    render(<App />);
    expect(await screen.findByTestId('op-tenant-name')).toHaveTextContent('Nour Holding Co.');
    const siem = screen.getByTestId('op-flags').querySelector('[data-flag="siem.streaming"]')!;
    expect(siem).toHaveTextContent('Override');
    await user.click(screen.getByTestId('op-flag-ai.assistant'));
    const confirm = await screen.findByTestId('op-flag-confirm');
    expect(confirm).toBeDisabled();
    await user.type(screen.getByTestId('op-flag-reason'), 'Plan downgrade pilot');
    await user.click(confirm);
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT')).toBe(true));
    expect(calls.find((c) => c.method === 'PUT')!.body).toEqual({ enabled: false, reason: 'Plan downgrade pilot' });
  });

  it('keeps Start termination disabled until the name matches exactly', async () => {
    const user = userEvent.setup();
    const { calls } = signedIn({ [`GET /tenants/${NOUR.id}`]: detail(), [`POST /tenants/${NOUR.id}/terminate`]: detail({ termination: { status: 'exporting', requestedAt: '2026-12-16T00:00:00Z', retentionDays: 30, purgeAfter: null, legalHold: false, exportReady: false, certificateReady: false, purgedAt: null, steps: [{ key: 'export', status: 'active' }] } }) });
    go(`/tenants/${NOUR.id}?modal=term`);
    render(<App />);
    const start = await screen.findByTestId('op-term-start');
    expect(screen.getByTestId('op-term-modal')).toHaveTextContent('Retention window — 30 days');
    await user.type(screen.getByTestId('op-term-name'), 'nour holding co.');
    expect(start).toBeDisabled();
    await user.clear(screen.getByTestId('op-term-name'));
    await user.type(screen.getByTestId('op-term-name'), 'Nour Holding Co.');
    expect(start).toBeEnabled();
    await user.click(start);
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/terminate'))?.body).toEqual({ confirmName: 'Nour Holding Co.' }));
  });

  it('shows the export and certificate links and the legal hold on a terminating tenant', async () => {
    signedIn({ [`GET /tenants/${NOUR.id}`]: detail({ tenant: { ...detail().tenant, status: 'terminating' }, termination: { status: 'blocked', requestedAt: '2026-12-01T00:00:00Z', retentionDays: 0, purgeAfter: '2026-12-01T00:00:00Z', legalHold: true, exportReady: true, certificateReady: false, purgedAt: null, steps: [{ key: 'export', status: 'done' }, { key: 'retention', status: 'done' }, { key: 'purge', status: 'blocked' }, { key: 'certificate', status: 'pending' }] } }) });
    go(`/tenants/${NOUR.id}?modal=term`);
    render(<App />);
    expect(await screen.findByTestId('op-term-export')).toHaveAttribute('href', `/api/v1/operator/tenants/${NOUR.id}/termination/export`);
    expect(screen.getByTestId('op-term-hold')).toHaveTextContent('Blocked by legal hold');
    expect(screen.queryByTestId('op-term-start')).toBeNull();
    expect(screen.queryByTestId('op-suspend')).toBeNull();
  });

  it('a tampered id shows not found', async () => {
    signedIn();
    go('/tenants/00000000-0000-0000-0000-000000000000');
    render(<App />);
    expect(await screen.findByText(/not found|couldn.t find/i)).toBeInTheDocument();
  });
});

describe('operator access', () => {
  it('validates the reason, sends the request and offers a read-only session for an active grant', async () => {
    const user = userEvent.setup();
    const open = vi.fn();
    vi.stubGlobal('open', open);
    const { calls } = signedIn({ 'POST /access-requests': ACCESS[0], 'POST /access-requests/r2/session': { url: 'http://nour.localhost:5173/bff/operator-session?token=x' } });
    vi.stubGlobal('open', open);
    go('/access');
    render(<App />);
    const rows = await screen.findAllByTestId('op-access-row');
    expect(rows).toHaveLength(2);
    expect(rows[1]).toHaveTextContent('1 h 35 min left');
    await user.click(within(rows[1]!).getByTestId('op-access-open'));
    await waitFor(() => expect(open).toHaveBeenCalledWith('http://nour.localhost:5173/bff/operator-session?token=x', '_blank', 'noopener'));
    await user.click(screen.getByTestId('op-access-new'));
    await user.click(await screen.findByTestId('op-access-send'));
    expect(screen.getByText(/at least 10 characters/i)).toBeInTheDocument();
    await act(async () => { await user.selectOptions(screen.getByTestId('op-access-tenant'), NOUR.id); });
    await user.type(screen.getByTestId('op-access-reason'), 'Support ticket #4471 — slow search');
    await user.selectOptions(screen.getByTestId('op-access-window'), '4');
    await user.click(screen.getByTestId('op-access-send'));
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/access-requests')?.body).toEqual({ tenantId: NOUR.id, reason: 'Support ticket #4471 — slow search', ticketRef: '#4471', windowHours: 4 }));
  });
});

describe('plans and health', () => {
  it('features the plan most tenants use and strikes excluded features', async () => {
    signedIn();
    go('/plans');
    render(<App />);
    const cards = await screen.findAllByTestId('op-plan-card');
    expect(cards).toHaveLength(3);
    expect(cards[1]).toHaveTextContent('Most tenants');
    expect(cards[0]!.querySelector('[data-included="false"]')).toHaveTextContent('AI assistant & authoring');
    expect(screen.getAllByTestId('op-plan-edit')).toHaveLength(3);
  });

  it('turns the banner amber when a service is degraded', async () => {
    const days = Array.from({ length: 90 }, (_, i) => ({ day: new Date(Date.UTC(2026, 8, 1 + i)).toISOString().slice(0, 10), status: i === 89 ? 'degraded' : 'up' }));
    signedIn({ 'GET /health': { status: 'degraded', uptime90d: 99.9, checkedAt: '2026-12-16T10:00:00Z', regions: ['ksa', 'uae', 'eu'],
      services: [{ key: 'ai', status: 'degraded', p95Ms: 820, uptimePct: 99.5, days }], latency: [{ hour: '2026-12-16T09:00:00Z', api: 210, search: 260 }], sloMs: 500,
      incidents: [{ id: 'i1', service: 'ai', severity: 'degraded', titleEn: 'AI assistant latency elevated', titleAr: null, startedAt: '2026-12-10T10:00:00Z', durationMinutes: 42 }] } });
    go('/health');
    render(<App />);
    expect(await screen.findByTestId('op-health-banner')).toHaveAttribute('data-status', 'degraded');
    expect(screen.getByTestId('op-health-banner')).toHaveTextContent('Degraded performance');
    expect(screen.getByTestId('op-service').querySelectorAll('.uptime i.w')).toHaveLength(1);
    expect(screen.getByTestId('op-incidents')).toHaveTextContent('AI assistant latency elevated');
  });
});
