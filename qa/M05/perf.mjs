// M05 performance probe against the running dev API (prompt §12): timeline and compare response times.
//   node qa/M05/perf.mjs   → writes qa/M05/perf.txt
// The 50-version timeline and the 300-clause aligner are also asserted in the automated suites
// (VerTests.A_history_of_fifty_versions_lists_within_300_ms, DiffTests.Three_hundred_clauses_diff_fast).
import { writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const API = process.env.EPMS_API ?? 'http://nour.localhost:8080/api/v1';
const headers = { 'X-Dev-User': 'u05' };
const get = async (url) => { const r = await fetch(API + url, { headers }); if (!r.ok) throw new Error(`${url} → ${r.status}`); return r.json(); };
const p = (xs, q) => xs.slice().sort((a, b) => a - b)[Math.min(xs.length - 1, Math.ceil(q * xs.length) - 1)];

async function time(label, url, runs = 30) {
  await get(url); // warm-up
  const xs = [];
  for (let i = 0; i < runs; i++) { const t = performance.now(); await get(url); xs.push(performance.now() - t); }
  return `${label.padEnd(44)} p50 ${p(xs, 0.5).toFixed(1).padStart(6)} ms   p95 ${p(xs, 0.95).toFixed(1).padStart(6)} ms`;
}

const doc = await get('/lib/documents/POL-IT-0012');
const list = await get(`/ver/documents/${doc.document.id}/versions`);
const by = Object.fromEntries(list.items.map((i) => [i.version.displayLabel, i.version.id]));
const lines = [
  `M05 perf, ${new Date().toISOString()} (dev stack, Windows, single API instance)`,
  await time('timeline POL-IT-0012 (5 versions)', `/ver/documents/${doc.document.id}/versions`),
  await time('compare v3.1→v4.0 EN (in review: not cached)', `/ver/compare?a=${by['v3.1']}&b=${by['v4.0']}&lang=en`),
  await time('compare v3.1→v4.0 AR (in review: not cached)', `/ver/compare?a=${by['v3.1']}&b=${by['v4.0']}&lang=ar`),
  await time('compare v1.0→v3.1 EN (frozen pair: cached)', `/ver/compare?a=${by['v1.0']}&b=${by['v3.1']}&lang=en`),
  await time('published content POL-IT-0012', `/ver/documents/${doc.document.id}/published-content`),
  'Targets: 300-clause diff < 800 ms p95; 50-version timeline < 300 ms.',
];
writeFileSync(path.join(here, 'perf.txt'), lines.join('\n') + '\n');
console.log(lines.join('\n'));
