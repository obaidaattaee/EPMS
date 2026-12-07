// CI gate (M00-US-07): every key must exist in both en and ar, with non-empty values and matching {{placeholders}}.
import { readFileSync } from 'node:fs';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const dir = resolve(dirname(fileURLToPath(import.meta.url)), '../src/locales');
const en = JSON.parse(readFileSync(resolve(dir, 'en.json'), 'utf8'));
const ar = JSON.parse(readFileSync(resolve(dir, 'ar.json'), 'utf8'));
const vars = (s) => [...new Set([...String(s).matchAll(/\{\{\s*(\w+)\s*\}\}/g)].map((m) => m[1]))].sort().join(',');
// Plural forms (i18next): English uses _one/_other, Arabic _zero/_one/_two/_few/_many/_other, so the forms are compared per base key.
// Arabic singular and dual forms may spell the number out ("يوم", "يومان"), so {{count}} (and {{n}}, its formatted copy) is not required in them.
const PLURAL = /_(zero|one|two|few|many|other)$/;
const base = (k) => k.replace(PLURAL, '');
const plurals = (o) => new Set(Object.keys(o).filter((k) => PLURAL.test(k) && `${base(k)}_other` in o).map(base));
const enP = plurals(en), arP = plurals(ar);
const problems = [];
for (const k of Object.keys(en)) if (!(k in ar) && !(PLURAL.test(k) && arP.has(base(k)))) problems.push(`missing in ar: ${k}`);
for (const k of Object.keys(ar)) if (!(k in en) && !(PLURAL.test(k) && enP.has(base(k)))) problems.push(`missing in en: ${k}`);
for (const b of enP) {
  if (!arP.has(b)) { problems.push(`plural forms missing in ar: ${b}`); continue; }
  for (const f of ['one', 'other']) if (!(`${b}_${f}` in en)) problems.push(`missing in en: ${b}_${f}`);
  for (const f of ['zero', 'one', 'two', 'few', 'many', 'other']) if (!(`${b}_${f}` in ar)) problems.push(`missing in ar: ${b}_${f}`);
}
const noCount = (s) => vars(s).split(',').filter((v) => v && v !== 'count' && v !== 'n').join(','); // n = the formatted count
for (const k of Object.keys(en)) {
  if (!(k in ar)) continue;
  if (!String(en[k]).trim() || !String(ar[k]).trim()) problems.push(`empty value: ${k}`);
  if (PLURAL.test(k) && enP.has(base(k))) {
    if (noCount(en[k]) !== noCount(ar[k])) problems.push(`placeholder mismatch: ${k}`);
    if (k.endsWith('_other') && vars(en[k]) !== vars(ar[k])) problems.push(`placeholder mismatch: ${k}`);
  } else if (vars(en[k]) !== vars(ar[k])) problems.push(`placeholder mismatch: ${k}`);
}
if (problems.length) {
  console.error(`i18n parity failed (${problems.length}):\n  ${problems.join('\n  ')}`);
  process.exit(1);
}
console.log(`i18n parity ok: ${Object.keys(en).length} keys in en and ar`);
