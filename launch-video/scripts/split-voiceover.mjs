// Split a narration recording into its 10 lines and time the Pro video to it.
//
// usage: node scripts/split-voiceover.mjs <en|ar> [input.wav]
//   reads   voiceover/vo-<lang>.wav  (16-bit PCM WAV; convert MP3 first with `npx remotion ffmpeg`)
//   writes  public/vo/<lang>/01.wav … 10.wav
//   updates src/pro/timing/<lang>.json  (scene durations + where each line starts)
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";

const lang = process.argv[2];
if (!["en", "ar"].includes(lang)) throw new Error("usage: split-voiceover.mjs <en|ar>");
const root = new URL("../", import.meta.url);
const LINES = 10;
const FPS = 30;
const FADE = 14;
// Default scene lengths (frames) — the floor; scenes only grow to fit the voice.
const BASE = [120, 90, 180, 150, 150, 150, 150, 165, 120, 165];
const LEAD = [10, 12, 16, 16, 16, 16, 16, 18, 14, 18]; // frames of picture before the voice starts

/* ---------- read WAV ---------- */
const buf = readFileSync(process.argv[3] ?? new URL(`voiceover/vo-${lang}.wav`, root));
if (buf.toString("ascii", 0, 4) !== "RIFF") throw new Error("not a WAV file");
let pos = 12, fmt, data;
while (pos < buf.length) {
  const id = buf.toString("ascii", pos, pos + 4), size = buf.readUInt32LE(pos + 4);
  if (id === "fmt ") fmt = { ch: buf.readUInt16LE(pos + 10), sr: buf.readUInt32LE(pos + 12), bits: buf.readUInt16LE(pos + 22), fmt: buf.readUInt16LE(pos + 8) };
  if (id === "data") data = buf.subarray(pos + 8, pos + 8 + size);
  pos += 8 + size + (size % 2);
}
if (!fmt || !data || fmt.bits !== 16 || fmt.fmt !== 1) throw new Error(`need 16-bit PCM WAV, got ${JSON.stringify(fmt)}`);
const { sr, ch } = fmt;
const n = data.length / 2 / ch;
const mono = new Float32Array(n);
for (let i = 0; i < n; i++) {
  let s = 0;
  for (let c = 0; c < ch; c++) s += data.readInt16LE((i * ch + c) * 2);
  mono[i] = s / ch / 32768;
}
console.log(`vo-${lang}.wav: ${(n / sr).toFixed(2)}s, ${sr} Hz, ${ch} ch`);
// Normalise loudness: speech RMS to about -16 dBFS, peaks capped at -1 dBFS.
{
  let sum = 0, cnt = 0, peak = 0;
  for (let i = 0; i < n; i++) {
    const v = Math.abs(mono[i]);
    peak = Math.max(peak, v);
    if (v > 0.02) { sum += v * v; cnt++; }
  }
  const speechRms = Math.sqrt(sum / Math.max(1, cnt));
  const g = Math.min(10 ** (-16 / 20) / speechRms, 0.89 / peak);
  for (let i = 0; i < n; i++) mono[i] *= g;
  console.log(`gain ${(20 * Math.log10(g)).toFixed(1)} dB`);
}

/* ---------- find speech / silence (20 ms windows) ---------- */
const win = Math.round(sr * 0.02);
const nw = Math.floor(n / win);
const rms = new Float32Array(nw);
for (let w = 0; w < nw; w++) {
  let s = 0;
  for (let i = w * win; i < (w + 1) * win; i++) s += mono[i] * mono[i];
  rms[w] = Math.sqrt(s / win);
}
const sorted = Array.from(rms).sort((a, b) => a - b);
const floor = sorted[Math.floor(nw * 0.1)], loud = sorted[Math.floor(nw * 0.95)];
const thr = floor + (loud - floor) * 0.06;
const speech = Array.from(rms, (v) => v > thr);
// Candidate pauses (>= 200 ms) between first and last speech.
const gaps = [];
let first = speech.indexOf(true), last = speech.lastIndexOf(true);
for (let w = first; w <= last; ) {
  if (!speech[w]) {
    let e = w;
    while (e <= last && !speech[e]) e++;
    if ((e - w) * 20 >= 200) gaps.push({ a: w, b: e });
    w = e;
  } else w++;
}
// Pick the 9 line breaks with dynamic programming: each line's length should match
// its share of the script's characters, and longer pauses are preferred as breaks.
// (TTS often leaves pauses inside a line about as long as those between lines.)
const script = readFileSync(new URL(`voiceover/script.${lang}.txt`, root), "utf8")
  .trim()
  .split(/\r?\n/)
  .map((l) => l.replace(/[\u064B-\u0652]/g, "").length); // ignore Arabic diacritics
if (script.length !== LINES) throw new Error(`script.${lang}.txt must have ${LINES} lines`);
const C = script.reduce((x, y) => x + y, 0);
const speechTotal = (last - first) * 0.02;
const pts = [{ a: first, b: first }, ...gaps, { a: last + 1, b: last + 1 }];
const G = pts.length - 1;
const dp = Array.from({ length: LINES + 1 }, () => new Array(G + 1).fill(Infinity));
const back = Array.from({ length: LINES + 1 }, () => new Array(G + 1).fill(-1));
dp[0][0] = 0;
for (let k = 1; k <= LINES; k++) {
  for (let j = 1; j <= G; j++) {
    if ((k === LINES) !== (j === G)) continue;
    for (let i = 0; i < j; i++) {
      if (dp[k - 1][i] === Infinity) continue;
      const dur = (pts[j].a - pts[i].b) * 0.02;
      if (dur <= 0.3) continue;
      const expected = (speechTotal * script[k - 1]) / C;
      const bonus = j === G ? 0 : (pts[j].b - pts[j].a) * 0.02;
      const cost = dp[k - 1][i] + 4 * Math.log(dur / expected) ** 2 - 3 * bonus;
      if (cost < dp[k][j]) {
        dp[k][j] = cost;
        back[k][j] = i;
      }
    }
  }
}
const bounds = [];
for (let k = LINES, j = G; k > 0; k--) {
  const i = back[k][j];
  bounds.unshift([pts[i].b, pts[j].a]);
  j = i;
}
console.log("line lengths (s):", bounds.map(([x, y]) => ((y - x) * 0.02).toFixed(1)).join(" "));

/* ---------- write segments ---------- */
const outDir = new URL(`public/vo/${lang}/`, root);
mkdirSync(outDir, { recursive: true });
const pad = Math.round(sr * 0.08);

const writeWav = (url, samples) => {
  const b = Buffer.alloc(44 + samples.length * 2);
  b.write("RIFF", 0); b.writeUInt32LE(36 + samples.length * 2, 4); b.write("WAVEfmt ", 8);
  b.writeUInt32LE(16, 16); b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22); b.writeUInt32LE(sr, 24);
  b.writeUInt32LE(sr * 2, 28); b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34); b.write("data", 36);
  b.writeUInt32LE(samples.length * 2, 40);
  samples.forEach((v, i) => b.writeInt16LE(Math.round(Math.max(-1, Math.min(1, v)) * 32767), 44 + i * 2));
  writeFileSync(url, b);
};

const voice = [];
const durations = [];
bounds.forEach(([a, b], i) => {
  const s0 = Math.max(0, a * win - pad), s1 = Math.min(n, b * win + pad * 2);
  const seg = mono.slice(s0, s1);
  // 10 ms fades to avoid clicks
  const f = Math.round(sr * 0.01);
  for (let k = 0; k < f; k++) { seg[k] *= k / f; seg[seg.length - 1 - k] *= k / f; }
  const file = `vo/${lang}/${String(i + 1).padStart(2, "0")}.wav`;
  writeWav(new URL(`public/${file}`, root), seg);
  const frames = Math.ceil((seg.length / sr) * FPS);
  // Voice must finish before the next crossfade starts, plus a breath.
  const tail = i === LINES - 1 ? 60 : FADE + 12;
  durations.push(Math.max(BASE[i], LEAD[i] + frames + tail));
  voice.push({ file, from: LEAD[i], frames });
  console.log(`${file}  ${(seg.length / sr).toFixed(2)}s  scene ${durations[i]}f`);
});

const total = durations.reduce((x, y) => x + y, 0) - FADE * (LINES - 1);
const timing = { durations, music: `audio/music-${lang}.wav`, voice };
writeFileSync(new URL(`src/pro/timing/${lang}.json`, root), JSON.stringify(timing, null, 2) + "\n");
console.log(`timing/${lang}.json: ${total} frames (${(total / FPS).toFixed(1)} s)`);
