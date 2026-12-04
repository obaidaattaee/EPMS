// Original soundtrack for EpmsLaunchPro, synthesised from scratch (no samples, no licence needed).
// Writes public/audio/music.wav, whoosh.wav and impact.wav.
// usage: node scripts/compose-audio.mjs [en|ar]
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";

const SR = 44100;
const OUT = new URL("../public/audio/", import.meta.url);
mkdirSync(OUT, { recursive: true });

// Scene timing (seconds). With a language argument it follows src/pro/timing/<lang>.json
// (stretched to the voiceover); without one it uses the default scene lengths.
const LANG = process.argv[2];
const durations = LANG
  ? JSON.parse(readFileSync(new URL(`../src/pro/timing/${LANG}.json`, import.meta.url))).durations
  : [120, 90, 180, 150, 150, 150, 150, 165, 120, 165];
const starts = durations.map((_, i) => durations.slice(0, i).reduce((x, y) => x + y, 0) - 14 * i);
const T = {
  logo: starts[1] / 30,
  hero: starts[2] / 30,
  author: starts[3] / 30,
  analytics: starts[8] / 30,
  close: starts[9] / 30,
  end: (durations.reduce((x, y) => x + y, 0) - 14 * 9) / 30,
};
const MUSIC_FILE = LANG ? `music-${LANG}.wav` : "music.wav";

const mtof = (m) => 440 * 2 ** ((m - 69) / 12);
let seed = 12345;
const rnd = () => ((seed = (seed * 1664525 + 1013904223) >>> 0) / 4294967296) * 2 - 1;

const buf = (sec) => {
  const n = Math.ceil(sec * SR);
  return [new Float32Array(n), new Float32Array(n)];
};
const smooth = (x) => x * x * (3 - 2 * x);

/* ---------- reverb (Freeverb-style) ---------- */
const reverb = ([inL, inR], { room = 0.84, damp = 0.25 } = {}) => {
  const run = (input, spread) => {
    const out = new Float32Array(input.length);
    const combs = [1116, 1188, 1277, 1356, 1422, 1491].map((d) => ({
      b: new Float32Array(d + spread),
      i: 0,
      f: 0,
    }));
    const aps = [556, 441, 341].map((d) => ({ b: new Float32Array(d + spread), i: 0 }));
    for (let n = 0; n < input.length; n++) {
      const x = input[n] * 0.015;
      let s = 0;
      for (const c of combs) {
        const y = c.b[c.i];
        c.f = y * (1 - damp) + c.f * damp;
        c.b[c.i] = x + c.f * room;
        c.i = (c.i + 1) % c.b.length;
        s += y;
      }
      for (const a of aps) {
        const y = a.b[a.i];
        a.b[a.i] = s + y * 0.5;
        a.i = (a.i + 1) % a.b.length;
        s = y - s;
      }
      out[n] = s;
    }
    return out;
  };
  return [run(inL, 0), run(inR, 23)];
};

/* ---------- write 16-bit stereo WAV ---------- */
const writeWav = (name, [L, R], peak = 0.89) => {
  let max = 0;
  for (let i = 0; i < L.length; i++) max = Math.max(max, Math.abs(L[i]), Math.abs(R[i]));
  const g = max > 0 ? peak / max : 1;
  const n = L.length;
  const b = Buffer.alloc(44 + n * 4);
  b.write("RIFF", 0);
  b.writeUInt32LE(36 + n * 4, 4);
  b.write("WAVEfmt ", 8);
  b.writeUInt32LE(16, 16);
  b.writeUInt16LE(1, 20);
  b.writeUInt16LE(2, 22);
  b.writeUInt32LE(SR, 24);
  b.writeUInt32LE(SR * 4, 28);
  b.writeUInt16LE(4, 32);
  b.writeUInt16LE(16, 34);
  b.write("data", 36);
  b.writeUInt32LE(n * 4, 40);
  for (let i = 0; i < n; i++) {
    b.writeInt16LE(Math.round(Math.max(-1, Math.min(1, L[i] * g)) * 32767), 44 + i * 4);
    b.writeInt16LE(Math.round(Math.max(-1, Math.min(1, R[i] * g)) * 32767), 46 + i * 4);
  }
  writeFileSync(new URL(name, OUT), b);
  console.log("wrote", name, (n / SR).toFixed(2) + "s");
};

/* ============================================================
   MUSIC
   ============================================================ */
const DUR = T.end;
const N = Math.ceil(DUR * SR);
const pad = buf(DUR);
const pluck = buf(DUR);
const drums = buf(DUR);
const bass = buf(DUR);
const fx = buf(DUR);
const kickEnv = new Float32Array(N); // for side-chain ducking

const BPM = 106;
const BEAT = 60 / BPM;
const BAR = BEAT * 4;

// A minor: Am – F – C – G, ending on F – C (bright resolve) in the close.
const CHORDS = {
  Am: { root: 45, notes: [57, 60, 64, 69] },
  F: { root: 41, notes: [53, 57, 60, 65] },
  C: { root: 48, notes: [55, 60, 64, 67] },
  G: { root: 43, notes: [55, 59, 62, 67] },
  Fmaj7: { root: 41, notes: [57, 60, 64, 65] },
};
const PROG = ["Am", "F", "C", "G"];
const chordAt = (t) => {
  if (t >= T.close + BAR) return CHORDS.C;
  if (t >= T.close) return CHORDS.Fmaj7;
  return CHORDS[PROG[Math.floor(t / BAR) % 4]];
};

// Pad: detuned additive saw-ish voices per bar.
const addPadNote = (t0, t1, midi, amp, pan) => {
  const atk = 0.9, rel = 1.4;
  const s0 = Math.floor(t0 * SR), s1 = Math.min(N, Math.floor((t1 + rel) * SR));
  for (const det of [-0.08, 0, 0.08]) {
    const f = mtof(midi + det);
    const p = pan + det * 3;
    const gl = Math.cos(((p + 1) * Math.PI) / 4), gr = Math.sin(((p + 1) * Math.PI) / 4);
    for (let s = s0; s < s1; s++) {
      const t = s / SR - t0;
      const env = Math.min(1, t / atk) * (t > t1 - t0 ? Math.max(0, 1 - (t - (t1 - t0)) / rel) : 1);
      if (env <= 0) continue;
      let v = 0;
      for (let h = 1; h <= 6; h++) v += Math.sin(2 * Math.PI * f * h * t + h) / h ** 1.4;
      v *= env * amp;
      pad[0][s] += v * gl;
      pad[1][s] += v * gr;
    }
  }
};
let bar = 0;
for (let t = 0; t < DUR - 0.5; t += BAR, bar++) {
  if (t >= T.close - 0.01 && t < T.close + BAR) continue;
  const ch = chordAt(t + 0.01);
  ch.notes.forEach((m, i) => addPadNote(t, Math.min(t + BAR, T.close), m, 0.05, i % 2 ? 0.4 : -0.4));
}
// Close chords (Fmaj7 → C, long tail)
CHORDS.Fmaj7.notes.forEach((m, i) => addPadNote(T.close, T.close + BAR, m, 0.055, i % 2 ? 0.4 : -0.4));
CHORDS.C.notes.concat([72]).forEach((m, i) => addPadNote(T.close + BAR, DUR - 1.6, m, 0.055, i % 2 ? 0.45 : -0.45));

// Pad filter: dark at the start, opens with the build, softens at the close.
const padCutoff = (t) => {
  if (t < T.logo) return 500 + 600 * (t / T.logo);
  if (t < T.hero) return 1300;
  if (t < T.close) return 1300 + 1700 * Math.min(1, (t - T.hero) / 16);
  return 2200;
};
for (let c = 0; c < 2; c++) {
  let y = 0, y2 = 0;
  for (let s = 0; s < N; s++) {
    const a = 1 - Math.exp((-2 * Math.PI * padCutoff(s / SR)) / SR);
    y += a * (pad[c][s] - y);
    y2 += a * (y - y2);
    pad[c][s] = y2;
  }
}

// Pluck arpeggio (8th notes) through the body of the video.
const ARP = [0, 1, 2, 1, 3, 2, 1, 2];
const addPluck = (t0, midi, amp, pan) => {
  const f = mtof(midi);
  const s0 = Math.floor(t0 * SR), s1 = Math.min(N, s0 + Math.floor(0.9 * SR));
  const gl = Math.cos(((pan + 1) * Math.PI) / 4), gr = Math.sin(((pan + 1) * Math.PI) / 4);
  for (let s = s0; s < s1; s++) {
    const t = (s - s0) / SR;
    const env = Math.min(1, t / 0.004) * Math.exp(-t / 0.16);
    const v = (Math.sin(2 * Math.PI * f * t) + 0.35 * Math.sin(4 * Math.PI * f * t) * Math.exp(-t / 0.05) + 0.12 * Math.sin(6 * Math.PI * f * t)) * env * amp;
    pluck[0][s] += v * gl;
    pluck[1][s] += v * gr;
  }
};
{
  let i = 0;
  for (let t = T.hero; t < T.close - 0.05; t += BEAT / 2, i++) {
    const ch = chordAt(t + 0.01);
    const build = Math.min(1, (t - T.hero) / 10);
    addPluck(t, ch.notes[ARP[i % 8]] + 12, 0.09 + 0.07 * build, i % 2 ? 0.35 : -0.35);
  }
}

// Bass: root on every beat, soft.
for (let t = T.hero; t < T.close - 0.05; t += BEAT) {
  const f = mtof(chordAt(t + 0.01).root);
  const s0 = Math.floor(t * SR), s1 = Math.min(N, s0 + Math.floor(BEAT * SR));
  for (let s = s0; s < s1; s++) {
    const tt = (s - s0) / SR;
    const env = Math.min(1, tt / 0.01) * Math.exp(-tt / 0.35);
    const v = (Math.sin(2 * Math.PI * f * tt) + 0.25 * Math.sin(4 * Math.PI * f * tt)) * env * 0.22;
    bass[0][s] += v;
    bass[1][s] += v;
  }
}

// Kick on quarters, hats on off-beats (from the first feature onwards).
const addKick = (t0, amp) => {
  const s0 = Math.floor(t0 * SR), s1 = Math.min(N, s0 + Math.floor(0.5 * SR));
  let ph = 0;
  for (let s = s0; s < s1; s++) {
    const t = (s - s0) / SR;
    ph += (2 * Math.PI * (44 + 90 * Math.exp(-t / 0.035))) / SR;
    const env = Math.exp(-t / 0.22);
    const v = Math.sin(ph) * env * amp;
    drums[0][s] += v;
    drums[1][s] += v;
    kickEnv[s] = Math.max(kickEnv[s], Math.exp(-t / 0.18));
  }
};
const addHat = (t0, amp, pan) => {
  const s0 = Math.floor(t0 * SR), s1 = Math.min(N, s0 + Math.floor(0.12 * SR));
  let lp = 0;
  for (let s = s0; s < s1; s++) {
    const t = (s - s0) / SR;
    const n = rnd();
    lp += 0.5 * (n - lp);
    const v = (n - lp) * Math.exp(-t / 0.03) * amp;
    drums[0][s] += v * (1 - pan);
    drums[1][s] += v * (1 + pan);
  }
};
for (let t = T.hero; t < T.close - 0.05; t += BEAT) {
  const build = Math.min(1, (t - T.hero) / 6);
  addKick(t, 0.32 + 0.25 * build);
  if (t >= T.author) addHat(t + BEAT / 2, 0.05, 0.25);
}

// Risers into the logo and the analytics reveal.
const addRiser = (tEnd, len, amp) => {
  const s0 = Math.floor((tEnd - len) * SR), s1 = Math.floor(tEnd * SR);
  let y = [0, 0];
  for (let s = s0; s < s1; s++) {
    const p = (s - s0) / (s1 - s0);
    const a = 1 - Math.exp((-2 * Math.PI * (300 + 6000 * p * p)) / SR);
    for (let c = 0; c < 2; c++) {
      y[c] += a * (rnd() - y[c]);
      fx[c][s] += y[c] * amp * p ** 2.2;
    }
  }
};
addRiser(T.logo, 2.2, 0.35);
addRiser(T.analytics, 1.8, 0.28);
addRiser(T.close, 1.2, 0.18);

// Bell motif in the opening and the close.
const addBell = (t0, midi, amp, pan) => {
  const f = mtof(midi);
  const s0 = Math.floor(t0 * SR), s1 = Math.min(N, s0 + Math.floor(3 * SR));
  const gl = Math.cos(((pan + 1) * Math.PI) / 4), gr = Math.sin(((pan + 1) * Math.PI) / 4);
  for (let s = s0; s < s1; s++) {
    const t = (s - s0) / SR;
    const v = (Math.sin(2 * Math.PI * f * t) * Math.exp(-t / 1.2) + 0.3 * Math.sin(2 * Math.PI * f * 2.76 * t) * Math.exp(-t / 0.4) + 0.12 * Math.sin(2 * Math.PI * f * 5.4 * t) * Math.exp(-t / 0.15)) * Math.min(1, t / 0.003) * amp;
    fx[0][s] += v * gl;
    fx[1][s] += v * gr;
  }
};
[[0.25, 76], [1.1, 72], [1.95, 69], [2.8, 71]].forEach(([t, m], i) => addBell(t, m, 0.07, i % 2 ? 0.3 : -0.3));
[[T.close + 0.4, 76], [T.close + 1.2, 79], [T.close + BAR, 84], [T.close + BAR + 0.85, 79]].forEach(([t, m], i) =>
  addBell(t, m, 0.06, i % 2 ? 0.3 : -0.3),
);

/* ---------- mix ---------- */
const send = buf(DUR);
for (let c = 0; c < 2; c++)
  for (let s = 0; s < N; s++) send[c][s] = pad[c][s] * 0.5 + pluck[c][s] * 0.8 + fx[c][s] * 0.6;
const wet = reverb(send);
const mix = buf(DUR);
for (let c = 0; c < 2; c++) {
  for (let s = 0; s < N; s++) {
    const t = s / SR;
    const duck = 1 - 0.35 * kickEnv[s];
    let v = pad[c][s] * duck + pluck[c][s] * 0.9 + bass[c][s] * duck + drums[c][s] + fx[c][s] + wet[c][s] * 0.55;
    const fadeIn = Math.min(1, t / 0.4);
    const fadeOut = Math.min(1, Math.max(0, (DUR - t) / 3.2));
    v *= fadeIn * smooth(fadeOut);
    mix[c][s] = Math.tanh(v * 1.3) / 1.3;
  }
}
writeWav(MUSIC_FILE, mix);

/* ============================================================
   SFX
   ============================================================ */
// Fixed seed so the effects are identical whatever the music length.
seed = 777;
// Whoosh: filtered noise, peak at 0.45 s, panning left → right.
{
  const len = 1.0, b = buf(len), n = b[0].length;
  let y = [0, 0], y2 = [0, 0];
  for (let s = 0; s < n; s++) {
    const t = s / SR;
    const p = t / len;
    const env = Math.exp(-(((t - 0.45) / 0.16) ** 2));
    const cut = 400 + 4200 * Math.exp(-(((t - 0.45) / 0.2) ** 2));
    const a = 1 - Math.exp((-2 * Math.PI * cut) / SR);
    const pan = -0.7 + 1.4 * p;
    for (let c = 0; c < 2; c++) {
      y[c] += a * (rnd() - y[c]);
      y2[c] += a * (y[c] - y2[c]);
      b[c][s] = y2[c] * env * (c === 0 ? 1 - pan : 1 + pan);
    }
  }
  const w = reverb(b, { room: 0.7 });
  for (let c = 0; c < 2; c++) for (let s = 0; s < n; s++) b[c][s] += w[c][s] * 0.4;
  writeWav("whoosh.wav", b, 0.8);
}
// Impact: sub drop + noise burst + tail.
{
  const len = 3.0, b = buf(len), n = b[0].length;
  let ph = 0, y = 0;
  for (let s = 0; s < n; s++) {
    const t = s / SR;
    ph += (2 * Math.PI * (34 + 70 * Math.exp(-t / 0.08))) / SR;
    const sub = Math.sin(ph) * Math.exp(-t / 0.9);
    y += 0.08 * (rnd() - y);
    const noise = y * Math.exp(-t / 0.25) * 2.5;
    const v = sub * 0.9 + noise;
    b[0][s] = v;
    b[1][s] = v;
  }
  const w = reverb(b, { room: 0.88, damp: 0.4 });
  for (let c = 0; c < 2; c++) for (let s = 0; s < n; s++) b[c][s] = Math.tanh((b[c][s] + w[c][s] * 0.7) * 1.2);
  writeWav("impact.wav", b, 0.9);
}
