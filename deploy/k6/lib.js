// k6 library & search (M03 §12): on the synthetic dataset (10k documents, 100k clauses) in tenant test-b.
//   1. Epms__Seed__LoadDocuments=10000 dotnet run --project backend/src/Epms.Host -- seed
//   2. k6 run deploy/k6/lib.js                      (API on http://127.0.0.1:8080)
// Thresholds: /search p95 < 2 s and Library list p95 < 500 ms at 50 VUs; errors < 1 %.
import http from 'k6/http';
import { check, sleep } from 'k6';

const BASE = __ENV.BASE || 'http://127.0.0.1:8080';
const DURATION = __ENV.DURATION || '60s';
const HOST = __ENV.TENANT_HOST || 'test-b.localhost';
// Per-user rate limit is 600/min, so 50 VUs pacing ~1 req/s are spread over the tenant's dev identities that hold
// doc.view_published on the whole published side (u08 investigator and u09 tenant admin get 403; u10 external sees only assigned documents).
const USERS = ['u01', 'u02', 'u03', 'u04', 'u05', 'u06', 'u07'];
const QUERIES = ['information security', 'encryption evidence', 'travel and expenses', 'incident response escalation', 'vendor risk',
  'أمن المعلومات', 'حماية البيانات', 'السفر والمصروفات', 'STD-LD-00042', 'audit retention', 'password management', 'استمرارية الأعمال'];
const headers = () => ({ Host: HOST, 'X-Dev-User': USERS[Math.floor(Math.random() * USERS.length)], 'Accept-Language': 'en' });

export const options = {
  scenarios: {
    search: { executor: 'constant-vus', exec: 'search', vus: 25, duration: DURATION },
    library: { executor: 'constant-vus', exec: 'library', vus: 25, duration: DURATION },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{scenario:search}': ['p(95)<2000'],
    'http_req_duration{scenario:library}': ['p(95)<500'],
  },
};

export function search() {
  const q = QUERIES[Math.floor(Math.random() * QUERIES.length)];
  const r = http.get(`${BASE}/api/v1/lib/search?q=${encodeURIComponent(q)}&limit=20`, { headers: headers() });
  check(r, { 'search 200': (x) => x.status === 200, 'has hits': (x) => (x.json('total') ?? 0) > 0 });
  sleep(1);
}

export function library() {
  const scope = Math.random() < 0.5 ? 'all' : 'mine';
  const r = http.get(`${BASE}/api/v1/lib/documents?view=library&scope=${scope}&limit=50`, { headers: headers() });
  check(r, { 'list 200': (x) => x.status === 200 });
  sleep(1);
}
