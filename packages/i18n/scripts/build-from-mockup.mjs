// One-off generator: shell strings from the mockup (mockup/js/i18n.js) + React-only extras → src/locales/{en,ar}.json.
import vm from 'node:vm';
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import extras from './extras.mjs';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const ctx = {}; vm.createContext(ctx);
vm.runInContext(readFileSync(resolve(root, 'mockup/js/i18n.js'), 'utf8').replace(/window\./g, 'globalThis.'), ctx);
const I = ctx.I18N;
const prefixes = ['app.', 'g.', 'nav.', 'hdr.', 'state.', 'role.', 'toast.'];
const en = {}, ar = {};
for (const k of Object.keys(I.en).filter((k) => prefixes.some((p) => k.startsWith(p)))) { en[k] = I.en[k]; ar[k] = I.ar[k]; }
for (const [k, [e, a]] of Object.entries(extras)) { en[k] = e; ar[k] = a; }
const sort = (o) => Object.fromEntries(Object.keys(o).sort().map((k) => [k, o[k]]));
const out = resolve(root, 'packages/i18n/src/locales'); mkdirSync(out, { recursive: true });
writeFileSync(resolve(out, 'en.json'), JSON.stringify(sort(en), null, 2) + '\n');
writeFileSync(resolve(out, 'ar.json'), JSON.stringify(sort(ar), null, 2) + '\n');
console.log(`wrote ${Object.keys(en).length} keys`);
