// CI gate (M00-US-07): every key must exist in both en and ar, with non-empty values and matching {{placeholders}}.
import { readFileSync } from 'node:fs';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const dir = resolve(dirname(fileURLToPath(import.meta.url)), '../src/locales');
const en = JSON.parse(readFileSync(resolve(dir, 'en.json'), 'utf8'));
const ar = JSON.parse(readFileSync(resolve(dir, 'ar.json'), 'utf8'));
const vars = (s) => [...String(s).matchAll(/\{\{\s*(\w+)\s*\}\}/g)].map((m) => m[1]).sort().join(',');
const problems = [];
for (const k of Object.keys(en)) if (!(k in ar)) problems.push(`missing in ar: ${k}`);
for (const k of Object.keys(ar)) if (!(k in en)) problems.push(`missing in en: ${k}`);
for (const k of Object.keys(en)) {
  if (k in ar) {
    if (!String(en[k]).trim() || !String(ar[k]).trim()) problems.push(`empty value: ${k}`);
    if (vars(en[k]) !== vars(ar[k])) problems.push(`placeholder mismatch: ${k}`);
  }
}
if (problems.length) {
  console.error(`i18n parity failed (${problems.length}):\n  ${problems.join('\n  ')}`);
  process.exit(1);
}
console.log(`i18n parity ok: ${Object.keys(en).length} keys in en and ar`);
