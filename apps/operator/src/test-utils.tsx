import { vi } from 'vitest';
import { resetQueries } from './lib/query';
import type { Plan } from './lib/types';

export type Handler = (url: URL, init: RequestInit) => unknown;
export interface Call { method: string; path: string; body: unknown; headers: Record<string, string> }

/** Routes fetch by "METHOD /path" (query string ignored unless the key has one). A thrown {status, code} becomes a problem response. */
export function mockApi(routes: Record<string, unknown | Handler>) {
  const calls: Call[] = [];
  const fn = vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const url = new URL(String(input), 'http://operator.localhost');
    const method = (init.method ?? 'GET').toUpperCase();
    const path = url.pathname.replace('/api/v1/operator', '');
    calls.push({ method, path: path + url.search, body: init.body ? JSON.parse(String(init.body)) : undefined, headers: (init.headers ?? {}) as Record<string, string> });
    const key = [`${method} ${path}${url.search}`, `${method} ${path}`].find((k) => k in routes);
    if (!key) return new Response(JSON.stringify({ code: 'not_found' }), { status: 404 });
    const v = routes[key];
    try {
      const data = typeof v === 'function' ? (v as Handler)(url, init) : v;
      if (data && typeof data === 'object' && 'status' in data && 'code' in data && typeof (data as { status: unknown }).status === 'number' && (data as { status: number }).status >= 400)
        return new Response(JSON.stringify(data), { status: (data as { status: number }).status });
      return new Response(data === undefined ? '' : JSON.stringify(data), { status: 200 });
    } catch (e) {
      const p = e as { status: number; code: string };
      return new Response(JSON.stringify({ code: p.code }), { status: p.status });
    }
  });
  vi.stubGlobal('fetch', fn);
  resetQueries();
  return { fn, calls };
}

export const ME = { id: 'op-1', name: 'Ops · Faris', email: 'faris@ops.epms.example', csrfToken: 'csrf-1',
  permissions: ['platform.tenants.view', 'platform.tenants.manage', 'platform.plans.manage', 'platform.access.request', 'platform.health.view'] };

export const NOUR = {
  id: '11111111-1111-1111-1111-111111111111', slug: 'nour', host: 'nour.epms.example', nameEn: 'Nour Holding Co.', nameAr: 'شركة نور القابضة', region: 'ksa', edition: 'shared',
  planId: 'p-ent', planCode: 'enterprise', planNameEn: 'Enterprise', planNameAr: 'المؤسسات', status: 'active', activeUsers: 1284, documents: 312, storageBytes: 48 * 1024 ** 3,
  aiTokens: 4_200_000, health: 99.9, createdAt: '2025-03-01T00:00:00Z',
};

export const PLANS: Plan[] = [
  { id: 'p-bus', code: 'business', version: 1, nameEn: 'Business', nameAr: 'الأعمال', descriptionEn: 'Core', descriptionAr: 'أساسي', userLimit: 1000, storageGb: 100, aiTokensMonth: 0, maxFrameworks: 2, isActive: true, tenants: 2,
    features: { exceptions: true, violations: true } },
  { id: 'p-ent', code: 'enterprise', version: 2, nameEn: 'Enterprise', nameAr: 'المؤسسات', descriptionEn: 'Full', descriptionAr: 'كامل', userLimit: 25000, storageGb: 1000, aiTokensMonth: 5_000_000, maxFrameworks: null, isActive: true, tenants: 5,
    features: { 'ai.assistant': true, 'ai.authoring': true, exceptions: true, violations: true, 'portal.external': true } },
  { id: 'p-gov', code: 'government', version: 1, nameEn: 'Government', nameAr: 'الحكومي', descriptionEn: 'Sovereign', descriptionAr: 'سيادي', userLimit: null, storageGb: 5000, aiTokensMonth: 10_000_000, maxFrameworks: null, isActive: true, tenants: 1,
    features: { 'ai.assistant': true, 'ai.authoring': true, exceptions: true, violations: true, 'portal.external': true, 'hosting.dedicated': true, byok: true } },
];

export const go = (path: string) => window.history.replaceState(null, '', path);
