/** Thin fetch wrapper for /api/v1: dev identity headers, language, idempotency keys, ETags and RFC 9457 problems. */

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly traceId: string | undefined;
  readonly fieldErrors: Record<string, string[]>;
  constructor(status: number, problem: ProblemDetails, traceId?: string) {
    super(problem.title ?? `HTTP ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.code = problem.code ?? `http_${status}`;
    this.traceId = problem.traceId ?? traceId;
    this.fieldErrors = problem.errors ?? {};
  }
}

export interface DevIdentitySelection { user: string; extraPermissions?: string[] }

export interface ApiConfig {
  baseUrl: string;
  language: () => string;
  devIdentity: () => DevIdentitySelection | null;
  /** CSRF token from /me; sent on every mutation of a cookie session (M01). */
  csrfToken: () => string | null;
}

let config: ApiConfig = { baseUrl: '/api/v1', language: () => 'en', devIdentity: () => null, csrfToken: () => null };
export const configureApi = (c: Partial<ApiConfig>) => { config = { ...config, ...c }; };

/** W3C traceparent → trace id (the 32-hex second field). */
export function traceIdFrom(traceparent: string | null): string | undefined {
  const parts = traceparent?.split('-');
  return parts && parts.length >= 3 && /^[0-9a-f]{32}$/.test(parts[1] ?? '') ? parts[1] : undefined;
}

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';
  body?: unknown;
  ifMatch?: string;
  idempotencyKey?: string;
  signal?: AbortSignal;
  raw?: boolean;
}

export interface ApiResponse<T> { data: T; etag: string | null; traceId: string | undefined }

export function headersFor(opts: RequestOptions = {}): Record<string, string> {
  const h: Record<string, string> = { Accept: 'application/json', 'Accept-Language': config.language() };
  const dev = config.devIdentity();
  if (dev) {
    h['X-Dev-User'] = dev.user;
    if (dev.extraPermissions?.length) h['X-Dev-Permissions'] = dev.extraPermissions.join(',');
  }
  if (opts.body !== undefined && !(opts.body instanceof Blob)) h['Content-Type'] = 'application/json';
  if (opts.ifMatch) h['If-Match'] = opts.ifMatch;
  const method = opts.method ?? 'GET';
  if (method === 'POST') h['Idempotency-Key'] = opts.idempotencyKey ?? crypto.randomUUID();
  const csrf = method === 'GET' ? null : config.csrfToken();
  if (csrf) h['X-CSRF-Token'] = csrf;
  return h;
}

export async function request<T>(path: string, opts: RequestOptions = {}): Promise<ApiResponse<T>> {
  const url = /^(https?:)?\/\/|^\/(api|bff)\//.test(path) ? path : `${config.baseUrl}${path}`;
  const res = await fetch(url, {
    method: opts.method ?? 'GET',
    headers: headersFor(opts),
    body: opts.body === undefined ? undefined : opts.body instanceof Blob ? opts.body : JSON.stringify(opts.body),
    signal: opts.signal,
    credentials: 'same-origin',
  });
  const traceId = traceIdFrom(res.headers.get('traceparent'));
  if (!res.ok) {
    let problem: ProblemDetails = {};
    try {
      problem = (await res.json()) as ProblemDetails;
    } catch {
      /* non-JSON error body */
    }
    throw new ApiError(res.status, problem, traceId);
  }
  let data: unknown;
  if (opts.raw) data = await res.blob();
  else {
    // 202/204 and some 200s carry no body.
    const text = res.status === 204 ? '' : await res.text();
    data = text ? JSON.parse(text) : undefined;
  }
  return { data: data as T, etag: res.headers.get('ETag'), traceId };
}

export const api = {
  get: <T>(path: string, signal?: AbortSignal) => request<T>(path, { signal }).then((r) => r.data),
  post: <T>(path: string, body?: unknown, idempotencyKey?: string) => request<T>(path, { method: 'POST', body, idempotencyKey }).then((r) => r.data),
  put: <T>(path: string, body: unknown, ifMatch?: string) => request<T>(path, { method: 'PUT', body, ifMatch }),
  patch: <T>(path: string, body: unknown, ifMatch?: string) => request<T>(path, { method: 'PATCH', body, ifMatch }).then((r) => r.data),
  delete: <T = void>(path: string) => request<T>(path, { method: 'DELETE' }).then((r) => r.data),
};

export interface Page<T> { items: T[]; nextCursor: string | null; total?: number }
