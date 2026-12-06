import { request } from 'node:http';
import { request as requestTls } from 'node:https';

export interface ApiConfig {
  /** Where the API listens, e.g. http://127.0.0.1:8080. */
  baseUrl: string;
  /** The tenant's Host header; `{slug}` is replaced (the API resolves the tenant from the host), e.g. {slug}.localhost:8080. */
  hostTemplate: string;
  internalKey: string;
}

export interface StateLoad {
  state: string | null;
  content: unknown;
  editable: boolean;
}

export class ApiError extends Error {
  constructor(readonly status: number, body: string) {
    super(`API ${status}: ${body.slice(0, 300)}`);
  }
}

/** The API's internal store hook (/api/v1/internal/aut). Uses node:http so the tenant Host header can be set. */
export class InternalApi {
  constructor(private readonly cfg: ApiConfig) {}

  load(tenant: string, variant: string): Promise<StateLoad> {
    return this.call<StateLoad>('GET', tenant, `/api/v1/internal/aut/variants/${encodeURIComponent(variant)}/state`);
  }

  async store(tenant: string, variant: string, body: { state: string; content: unknown; editors: string[]; initial?: boolean }): Promise<void> {
    await this.call('PUT', tenant, `/api/v1/internal/aut/variants/${encodeURIComponent(variant)}/state`, body);
  }

  private call<T>(method: string, tenant: string, path: string, body?: unknown): Promise<T> {
    const url = new URL(path, this.cfg.baseUrl);
    const payload = body === undefined ? undefined : Buffer.from(JSON.stringify(body), 'utf8');
    const send = url.protocol === 'https:' ? requestTls : request;
    return new Promise<T>((resolve, reject) => {
      const req = send(
        url,
        {
          method,
          headers: {
            Host: this.cfg.hostTemplate.replace('{slug}', tenant),
            'X-Internal-Key': this.cfg.internalKey,
            Accept: 'application/json',
            ...(payload ? { 'Content-Type': 'application/json', 'Content-Length': payload.length } : {}),
          },
          timeout: 15000,
        },
        (res) => {
          const chunks: Buffer[] = [];
          res.on('data', (c: Buffer) => chunks.push(c));
          res.on('end', () => {
            const text = Buffer.concat(chunks).toString('utf8');
            const status = res.statusCode ?? 0;
            if (status < 200 || status >= 300) return reject(new ApiError(status, text));
            resolve((text ? JSON.parse(text) : undefined) as T);
          });
        },
      );
      req.on('timeout', () => req.destroy(new Error('API timeout')));
      req.on('error', reject);
      if (payload) req.write(payload);
      req.end();
    });
  }
}
