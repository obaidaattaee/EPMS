/** Operator API client: same-origin /api/v1/operator (proxied in dev), cookie session + CSRF, RFC 9457 problems. */

export interface Problem { code?: string; title?: string; detail?: string; traceId?: string; errors?: Record<string, string[]>; kind?: string }

export class OpApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly traceId: string | undefined;
  readonly fieldErrors: Record<string, string[]>;
  constructor(status: number, p: Problem) {
    super(p.title ?? `HTTP ${status}`);
    this.status = status;
    this.code = p.code ?? `http_${status}`;
    this.traceId = p.traceId;
    this.fieldErrors = p.errors ?? {};
  }
}

/** Dev/test identity (X-Dev-Operator): only when the image is built with VITE_DEV_ROUTES=true; the API ignores it unless DevAuth is on. */
export const devTools = import.meta.env.VITE_DEV_ROUTES === 'true';
export const DEV_OPERATOR_KEY = 'epms.devOperator';
const devOperator = () => {
  if (!devTools) return null;
  try { return localStorage.getItem(DEV_OPERATOR_KEY) ?? 'faris'; } catch { return 'faris'; }
};

let csrf: string | null = null;
let language = () => 'en';
export const setCsrf = (token: string | null) => { csrf = token; };
export const setLanguage = (fn: () => string) => { language = fn; };

export const BASE = '/api/v1/operator';

export async function request<T>(path: string, init: { method?: string; body?: unknown; raw?: boolean } = {}): Promise<T> {
  const method = init.method ?? 'GET';
  const headers: Record<string, string> = { Accept: 'application/json', 'Accept-Language': language() };
  const dev = devOperator();
  if (dev) headers['X-Dev-Operator'] = dev;
  if (init.body !== undefined) headers['Content-Type'] = 'application/json';
  if (method !== 'GET') {
    if (csrf) headers['X-CSRF-Token'] = csrf;
    if (method === 'POST') headers['Idempotency-Key'] = crypto.randomUUID();
  }
  const url = path.startsWith('/') && !path.startsWith(BASE) && !path.startsWith('/operator-bff') ? `${BASE}${path}` : path;
  const res = await fetch(url, { method, headers, body: init.body === undefined ? undefined : JSON.stringify(init.body), credentials: 'same-origin' });
  if (!res.ok) {
    let p: Problem = {};
    try { p = (await res.json()) as Problem; } catch { /* not JSON */ }
    throw new OpApiError(res.status, p);
  }
  if (init.raw) return (await res.blob()) as T;
  const text = res.status === 204 ? '' : await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const api = {
  get: <T>(p: string) => request<T>(p),
  post: <T>(p: string, body?: unknown) => request<T>(p, { method: 'POST', body: body ?? {} }),
  put: <T>(p: string, body: unknown) => request<T>(p, { method: 'PUT', body }),
  patch: <T>(p: string, body: unknown) => request<T>(p, { method: 'PATCH', body }),
};
