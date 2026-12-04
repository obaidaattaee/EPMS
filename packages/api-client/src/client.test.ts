import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, configureApi, headersFor, request, traceIdFrom } from './client';

describe('api client', () => {
  afterEach(() => vi.restoreAllMocks());

  it('parses the trace id from traceparent', () => {
    expect(traceIdFrom('00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01')).toBe('4bf92f3577b34da6a3ce929d0e0e4736');
    expect(traceIdFrom(null)).toBeUndefined();
  });

  it('sends dev identity, language and an idempotency key on POST', () => {
    configureApi({ language: () => 'ar', devIdentity: () => ({ user: 'u05', extraPermissions: ['wf.review_approve'] }) });
    const h = headersFor({ method: 'POST', body: {} });
    expect(h['X-Dev-User']).toBe('u05');
    expect(h['X-Dev-Permissions']).toBe('wf.review_approve');
    expect(h['Accept-Language']).toBe('ar');
    expect(h['Idempotency-Key']).toMatch(/[0-9a-f-]{36}/);
    expect(headersFor({ method: 'GET' })['Idempotency-Key']).toBeUndefined();
  });

  it('sends the CSRF token on mutations only (M01 cookie sessions)', () => {
    configureApi({ devIdentity: () => null, csrfToken: () => 'abc123' });
    expect(headersFor({ method: 'PATCH', body: {} })['X-CSRF-Token']).toBe('abc123');
    expect(headersFor({ method: 'DELETE' })['X-CSRF-Token']).toBe('abc123');
    expect(headersFor({ method: 'GET' })['X-CSRF-Token']).toBeUndefined();
    expect(headersFor({ method: 'GET' })['X-Dev-User']).toBeUndefined();
    configureApi({ csrfToken: () => null });
  });

  it('turns problem details into ApiError with code, field errors and trace id', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ title: 'Invalid', code: 'validation_failed', errors: { name: ['Required'] } }), {
      status: 400, headers: { 'Content-Type': 'application/problem+json', traceparent: '00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01' },
    })));
    const err = await request('/sample/items').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    const e = err as ApiError;
    expect(e.code).toBe('validation_failed');
    expect(e.fieldErrors.name).toEqual(['Required']);
    expect(e.traceId).toBe('4bf92f3577b34da6a3ce929d0e0e4736');
  });

  it('accepts empty bodies (202 Accepted)', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 202 })));
    await expect(request('/kernel/files/x/complete', { method: 'POST' })).resolves.toMatchObject({ data: undefined });
  });
});
