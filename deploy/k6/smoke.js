// k6 smoke (M00 gate): /health/ready and the Sample list at 200 RPS, p95 < 200 ms, errors < 1 %.
//   k6 run deploy/k6/smoke.js                      (API on http://127.0.0.1:8080, tenant nour)
//   k6 run -e BASE=http://127.0.0.1:8080 -e RPS=200 -e DURATION=30s deploy/k6/smoke.js
import http from 'k6/http';
import { check } from 'k6';

const BASE = __ENV.BASE || 'http://127.0.0.1:8080';
const RPS = Number(__ENV.RPS || 200);
const DURATION = __ENV.DURATION || '30s';
// The API rate-limits each user (600/min), so the load is spread over the dev identities that hold self.service
// (u01..u10; u11/u12 correctly get 403 on the Sample list).
const USERS = Array.from({ length: 10 }, (_, i) => `u${String(i + 1).padStart(2, '0')}`);
const headersFor = () => ({ Host: 'nour.localhost', 'X-Dev-User': USERS[Math.floor(Math.random() * USERS.length)], 'Accept-Language': 'en' });

const scenario = (exec) => ({
  executor: 'constant-arrival-rate', exec, rate: RPS / 2, timeUnit: '1s', duration: DURATION,
  preAllocatedVUs: 50, maxVUs: 200,
});

export const options = {
  scenarios: { health: scenario('health'), list: scenario('list') },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{scenario:health}': ['p(95)<200'],
    'http_req_duration{scenario:list}': ['p(95)<200'],
  },
};

export function health() {
  const r = http.get(`${BASE}/health/ready`, { headers: headersFor() });
  check(r, { 'ready 200': (x) => x.status === 200 });
}

export function list() {
  const r = http.get(`${BASE}/api/v1/sample/items?limit=25`, { headers: headersFor() });
  check(r, { 'list 200': (x) => x.status === 200, 'has items': (x) => Array.isArray(x.json('items')) });
}
