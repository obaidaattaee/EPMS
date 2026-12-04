import React from "react";
import {
  AbsoluteFill,
  Easing,
  Interactive,
  interpolate,
  useCurrentFrame,
  useVideoConfig,
} from "remotion";
import { Backdrop, Card, Eyebrow, Logo, Reveal, useEnter } from "./components";
import { c, inter, plexArabic } from "./theme";

const center: React.CSSProperties = {
  justifyContent: "center",
  alignItems: "center",
  fontFamily: inter,
  color: c.white,
};

/* ------------------------------------------------------------------ */
/* 1. Hook: the problem                                                */
/* ------------------------------------------------------------------ */
const ChaosChip: React.FC<{
  label: string;
  x: number;
  y: number;
  delay: number;
  rot: number;
}> = ({ label, x, y, delay, rot }) => {
  const frame = useCurrentFrame();
  const p = useEnter(delay, 14);
  const strike = interpolate(frame, [62, 74], [0, 1], {
    extrapolateLeft: "clamp",
    extrapolateRight: "clamp",
  });
  return (
    <div
      style={{
        position: "absolute",
        left: x,
        top: y,
        opacity: p * (1 - strike * 0.65),
        scale: String(0.8 + p * 0.2),
        rotate: `${rot}deg`,
        padding: "18px 30px",
        borderRadius: 18,
        background: "#ffffff10",
        border: `1px solid ${c.danger}66`,
        fontSize: 34,
        fontWeight: 600,
        color: c.navy200,
      }}
    >
      <span style={{ position: "relative" }}>
        {label}
        <span
          style={{
            position: "absolute",
            left: -6,
            top: "52%",
            height: 4,
            width: `calc(${strike * 100}% + 12px)`,
            background: c.danger,
            borderRadius: 2,
          }}
        />
      </span>
    </div>
  );
};

export const HookScene: React.FC = () => {
  const frame = useCurrentFrame();
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.navy700} />
      <ChaosChip label="Email threads" x={180} y={170} delay={4} rot={-6} />
      <ChaosChip label="Shared drives" x={1380} y={210} delay={10} rot={5} />
      <ChaosChip label="Spreadsheets" x={250} y={800} delay={16} rot={4} />
      <ChaosChip label="Outdated PDFs" x={1330} y={790} delay={22} rot={-4} />
      <Interactive.Div
        name="Hook headline"
        style={{
          fontFamily: "Inter",
          fontSize: 104,
          fontWeight: 800,
          textAlign: "center",
          lineHeight: 1.1,
          letterSpacing: -2,
          opacity: interpolate(frame, [28, 46], [0, 1], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
          }),
          translate: interpolate(frame, [28, 46], ["0px 40px", "0px 0px"], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
            easing: Easing.bezier(0.16, 1, 0.3, 1),
          }),
        }}
      >
        Policies everywhere.
        <br />
        <span style={{ color: c.gold }}>Control nowhere.</span>
      </Interactive.Div>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 2. Brand reveal                                                     */
/* ------------------------------------------------------------------ */
export const RevealScene: React.FC = () => {
  const frame = useCurrentFrame();
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.navy500} />
      <div
        style={{
          scale: String(
            interpolate(frame, [0, 22], [0.6, 1], {
              extrapolateLeft: "clamp",
              extrapolateRight: "clamp",
              easing: Easing.bezier(0.34, 1.56, 0.64, 1),
            }),
          ),
          opacity: interpolate(frame, [0, 10], [0, 1], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
          }),
          filter: `drop-shadow(0 0 60px ${c.navy500})`,
        }}
      >
        <Logo size={230} delay={0} />
      </div>
      <Interactive.Div
        name="Product name"
        style={{
          fontFamily: "Inter",
          fontSize: 190,
          fontWeight: 800,
          letterSpacing: 18,
          marginTop: 20,
          opacity: interpolate(frame, [26, 44], [0, 1], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
          }),
          translate: interpolate(frame, [26, 44], ["0px 30px", "0px 0px"], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
            easing: Easing.bezier(0.16, 1, 0.3, 1),
          }),
        }}
      >
        EPMS
      </Interactive.Div>
      <div
        style={{
          height: 4,
          width: interpolate(frame, [40, 64], [0, 520], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
            easing: Easing.bezier(0.65, 0, 0.35, 1),
          }),
          background: `linear-gradient(90deg, transparent, ${c.gold}, transparent)`,
          margin: "18px 0 30px",
        }}
      />
      <Reveal delay={52}>
        <div style={{ fontSize: 48, fontWeight: 500, color: c.navy200 }}>
          Enterprise Policy Management System
        </div>
      </Reveal>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 3. Policy lifecycle                                                 */
/* ------------------------------------------------------------------ */
const STEPS = ["Author", "Review", "Approve", "Publish", "Attest", "Renew"];

export const LifecycleScene: React.FC = () => {
  const frame = useCurrentFrame();
  const start = 24;
  const each = 14;
  const lineProgress = interpolate(
    frame,
    [start, start + each * (STEPS.length - 1)],
    [0, 1],
    { extrapolateLeft: "clamp", extrapolateRight: "clamp" },
  );
  const gap = 280;
  const total = gap * (STEPS.length - 1);
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.sky} />
      <div style={{ position: "absolute", top: 170, textAlign: "center" }}>
        <Eyebrow>One governed lifecycle</Eyebrow>
        <Reveal delay={6}>
          <div
            style={{
              fontSize: 92,
              fontWeight: 800,
              letterSpacing: -1.5,
              marginTop: 18,
            }}
          >
            From first draft to every signature
          </div>
        </Reveal>
      </div>
      <div style={{ position: "relative", width: total, height: 260, marginTop: 220 }}>
        <div
          style={{
            position: "absolute",
            top: 58,
            left: 0,
            width: total,
            height: 6,
            borderRadius: 3,
            background: `${c.navy200}22`,
          }}
        />
        <div
          style={{
            position: "absolute",
            top: 58,
            left: 0,
            width: total * lineProgress,
            height: 6,
            borderRadius: 3,
            background: `linear-gradient(90deg, ${c.sky}, ${c.gold})`,
            boxShadow: `0 0 24px ${c.sky}`,
          }}
        />
        {STEPS.map((s, i) => {
          const at = start + i * each;
          const on = interpolate(frame, [at - 4, at + 6], [0, 1], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
          });
          return (
            <div
              key={s}
              style={{
                position: "absolute",
                left: i * gap - 60,
                top: 0,
                width: 120,
                display: "flex",
                flexDirection: "column",
                alignItems: "center",
              }}
            >
              <div
                style={{
                  width: 120,
                  height: 120,
                  borderRadius: 60,
                  display: "flex",
                  alignItems: "center",
                  justifyContent: "center",
                  fontSize: 44,
                  fontWeight: 800,
                  background: on > 0.5 ? c.navy600 : c.navy900,
                  border: `4px solid ${on > 0.5 ? c.gold : c.navy200 + "44"}`,
                  boxShadow: on > 0.5 ? `0 0 40px ${c.navy500}` : "none",
                  scale: String(1 + on * 0.08 - Math.max(0, on - 0.8) * 0.4),
                  color: on > 0.5 ? c.white : c.navy300,
                }}
              >
                {i + 1}
              </div>
              <div
                style={{
                  marginTop: 26,
                  fontSize: 40,
                  fontWeight: 700,
                  color: on > 0.5 ? c.white : c.navy300,
                  opacity: 0.4 + on * 0.6,
                }}
              >
                {s}
              </div>
            </div>
          );
        })}
      </div>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 4. Bilingual                                                        */
/* ------------------------------------------------------------------ */
const ARABIC_WORDS = ["سياسات", "مؤسستك،", "بلغتين،", "في", "منصة", "واحدة"];

export const BilingualScene: React.FC = () => {
  const frame = useCurrentFrame();
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.teal} />
      <div style={{ position: "absolute", top: 150, textAlign: "center" }}>
        <Eyebrow>Arabic + English, natively</Eyebrow>
      </div>
      <div style={{ display: "flex", gap: 70, alignItems: "stretch", marginTop: 40 }}>
        <Reveal delay={6}>
          <Card style={{ width: 720, padding: "50px 56px", height: 340, boxSizing: "border-box" }}>
            <div style={{ fontSize: 28, color: c.gold, fontWeight: 700, letterSpacing: 3 }}>
              EN · LTR
            </div>
            <div style={{ fontSize: 56, fontWeight: 800, marginTop: 26, lineHeight: 1.18 }}>
              Your organization&apos;s policies, in one place
            </div>
          </Card>
        </Reveal>
        <Reveal delay={16}>
          <Card style={{ width: 720, padding: "50px 56px", height: 340, boxSizing: "border-box" }}>
            <div
              style={{
                fontSize: 28,
                color: c.gold,
                fontWeight: 700,
                letterSpacing: 3,
                textAlign: "right",
              }}
            >
              RTL · ع
            </div>
            <div
              dir="rtl"
              lang="ar"
              style={{
                fontFamily: plexArabic,
                fontSize: 54,
                fontWeight: 700,
                marginTop: 22,
                lineHeight: 1.45,
              }}
            >
              {ARABIC_WORDS.map((w, i) => {
                const p = interpolate(frame, [24 + i * 5, 36 + i * 5], [0, 1], {
                  extrapolateLeft: "clamp",
                  extrapolateRight: "clamp",
                  easing: Easing.bezier(0.16, 1, 0.3, 1),
                });
                return (
                  <span
                    key={i}
                    style={{
                      display: "inline-block",
                      opacity: p,
                      translate: `0px ${(1 - p) * 24}px`,
                      marginInlineEnd: 18,
                    }}
                  >
                    {w}
                  </span>
                );
              })}
            </div>
          </Card>
        </Reveal>
      </div>
      <Reveal delay={56} style={{ position: "absolute", bottom: 150 }}>
        <div style={{ fontSize: 44, color: c.navy200, fontWeight: 500 }}>
          Linked master and translated versions. Full right-to-left interface.
        </div>
      </Reveal>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 5. Compliance dashboard                                             */
/* ------------------------------------------------------------------ */
const Kpi: React.FC<{
  label: string;
  value: number;
  suffix: string;
  color: string;
  delay: number;
}> = ({ label, value, suffix, color, delay }) => {
  const frame = useCurrentFrame();
  const n = interpolate(frame, [delay, delay + 40], [0, value], {
    extrapolateLeft: "clamp",
    extrapolateRight: "clamp",
    easing: Easing.bezier(0.16, 1, 0.3, 1),
  });
  return (
    <Reveal delay={delay - 6}>
      <Card style={{ width: 470, padding: "40px 44px" }}>
        <div style={{ fontSize: 28, color: c.navy200, fontWeight: 600 }}>{label}</div>
        <div
          style={{
            fontSize: 110,
            fontWeight: 800,
            color,
            marginTop: 10,
            fontVariantNumeric: "tabular-nums",
            letterSpacing: -2,
          }}
        >
          {Math.round(n)}
          <span style={{ fontSize: 60 }}>{suffix}</span>
        </div>
      </Card>
    </Reveal>
  );
};

const BARS = [52, 61, 68, 74, 83, 91, 94];
const MONTHS = ["Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

export const DashboardScene: React.FC = () => {
  const frame = useCurrentFrame();
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.navy500} />
      <div style={{ position: "absolute", top: 110, textAlign: "center" }}>
        <Eyebrow>Live compliance</Eyebrow>
        <Reveal delay={4}>
          <div style={{ fontSize: 88, fontWeight: 800, letterSpacing: -1.5, marginTop: 16 }}>
            Know where you stand. Instantly.
          </div>
        </Reveal>
      </div>
      <div style={{ display: "flex", gap: 50, marginTop: 200, alignItems: "flex-end" }}>
        <div style={{ display: "flex", flexDirection: "column", gap: 34 }}>
          <Kpi label="Attestation completion" value={94} suffix="%" color={c.success} delay={18} />
          <Kpi label="NCA ECC controls mapped" value={100} suffix="%" color={c.sky} delay={28} />
        </div>
        <Reveal delay={22}>
          <Card style={{ width: 980, height: 520, padding: "40px 50px" }}>
            <div style={{ fontSize: 30, fontWeight: 700 }}>Attestation trend</div>
            <div
              style={{
                display: "flex",
                alignItems: "flex-end",
                gap: 38,
                height: 360,
                marginTop: 30,
              }}
            >
              {BARS.map((b, i) => {
                const grow = interpolate(frame, [30 + i * 5, 60 + i * 5], [0, 1], {
                  extrapolateLeft: "clamp",
                  extrapolateRight: "clamp",
                  easing: Easing.bezier(0.16, 1, 0.3, 1),
                });
                const last = i === BARS.length - 1;
                return (
                  <div
                    key={i}
                    style={{
                      flex: 1,
                      display: "flex",
                      flexDirection: "column",
                      alignItems: "center",
                      justifyContent: "flex-end",
                      height: "100%",
                    }}
                  >
                    <div
                      style={{
                        fontSize: 24,
                        fontWeight: 700,
                        color: last ? c.gold : c.navy200,
                        opacity: grow,
                        marginBottom: 10,
                      }}
                    >
                      {b}%
                    </div>
                    <div
                      style={{
                        width: "100%",
                        height: `${b * 2.8 * grow}px`,
                        borderRadius: "12px 12px 4px 4px",
                        background: last
                          ? `linear-gradient(180deg, ${c.gold}, #8a6d12)`
                          : `linear-gradient(180deg, ${c.sky}, ${c.navy600})`,
                      }}
                    />
                    <div style={{ fontSize: 24, color: c.navy300, marginTop: 14 }}>
                      {MONTHS[i]}
                    </div>
                  </div>
                );
              })}
            </div>
          </Card>
        </Reveal>
      </div>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 6. AI assistant                                                     */
/* ------------------------------------------------------------------ */
const ANSWER =
  "Yes. You can work remotely from abroad for up to 30 days a year, with your line manager's approval.";

export const AiScene: React.FC = () => {
  const frame = useCurrentFrame();
  const chars = Math.round(
    interpolate(frame, [40, 100], [0, ANSWER.length], {
      extrapolateLeft: "clamp",
      extrapolateRight: "clamp",
    }),
  );
  const cite = useEnter(100, 14);
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.violet} />
      <div style={{ position: "absolute", top: 120, textAlign: "center" }}>
        <Eyebrow>AI policy assistant</Eyebrow>
        <Reveal delay={4}>
          <div style={{ fontSize: 88, fontWeight: 800, letterSpacing: -1.5, marginTop: 16 }}>
            Ask. Get a cited answer.
          </div>
        </Reveal>
      </div>
      <div style={{ width: 1300, marginTop: 190, display: "flex", flexDirection: "column", gap: 34 }}>
        <Reveal delay={14} style={{ alignSelf: "flex-end" }}>
          <div
            style={{
              background: c.navy600,
              padding: "28px 40px",
              borderRadius: "32px 32px 8px 32px",
              fontSize: 44,
              fontWeight: 600,
            }}
          >
            Can I work remotely from abroad?
          </div>
        </Reveal>
        <Reveal delay={30} style={{ alignSelf: "flex-start" }}>
          <Card style={{ padding: "32px 44px", borderRadius: "32px 32px 32px 8px", width: 1100 }}>
            <div style={{ fontSize: 26, color: c.violet, fontWeight: 700, letterSpacing: 2 }}>
              ✦ EPMS ASSISTANT
            </div>
            <div style={{ fontSize: 44, lineHeight: 1.4, marginTop: 14, minHeight: 124 }}>
              {ANSWER.slice(0, chars)}
              <span style={{ opacity: chars < ANSWER.length && frame % 16 < 8 ? 1 : 0 }}>▍</span>
            </div>
            <div
              style={{
                marginTop: 22,
                display: "inline-block",
                padding: "12px 22px",
                borderRadius: 14,
                background: `${c.gold}22`,
                border: `1px solid ${c.gold}88`,
                color: c.gold,
                fontSize: 28,
                fontWeight: 600,
                opacity: cite,
                translate: `0px ${(1 - cite) * 16}px`,
              }}
            >
              Source: Remote Work Policy v3.2 · Section 4.1
            </div>
          </Card>
        </Reveal>
      </div>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 7. Deployment                                                       */
/* ------------------------------------------------------------------ */
const EDITIONS = [
  { name: "Shared SaaS", note: "KSA region available", color: c.sky },
  { name: "Dedicated SaaS", note: "Isolated database", color: c.teal },
  { name: "On-premises", note: "Air-gap ready", color: c.gold },
];

export const DeployScene: React.FC = () => {
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.navy600} />
      <div style={{ position: "absolute", top: 170, textAlign: "center" }}>
        <Eyebrow>Deploy your way</Eyebrow>
        <Reveal delay={4}>
          <div style={{ fontSize: 88, fontWeight: 800, letterSpacing: -1.5, marginTop: 16 }}>
            One platform. Three editions.
          </div>
        </Reveal>
      </div>
      <div style={{ display: "flex", gap: 50, marginTop: 160, alignItems: "stretch" }}>
        {EDITIONS.map((e, i) => (
          <Reveal key={e.name} delay={16 + i * 8} distance={60}>
            <Card style={{ width: 500, height: "100%", boxSizing: "border-box", padding: "50px 46px", borderTop: `6px solid ${e.color}` }}>
              <div style={{ fontSize: 50, fontWeight: 800, whiteSpace: "nowrap" }}>{e.name}</div>
              <div style={{ fontSize: 34, color: c.navy200, marginTop: 14 }}>{e.note}</div>
            </Card>
          </Reveal>
        ))}
      </div>
      <Reveal delay={48} style={{ position: "absolute", bottom: 160 }}>
        <div style={{ fontSize: 40, color: c.navy200 }}>
          Same codebase · Same features · Immutable audit trail
        </div>
      </Reveal>
    </AbsoluteFill>
  );
};

/* ------------------------------------------------------------------ */
/* 8. Call to action                                                   */
/* ------------------------------------------------------------------ */
export const CtaScene: React.FC = () => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  return (
    <AbsoluteFill style={center}>
      <Backdrop glow={c.navy500} />
      <Reveal delay={0} distance={20}>
        <Logo size={150} delay={0} />
      </Reveal>
      <Interactive.Div
        name="Closing tagline"
        style={{
          fontFamily: "Inter",
          fontSize: 120,
          fontWeight: 800,
          letterSpacing: -2,
          textAlign: "center",
          marginTop: 30,
          lineHeight: 1.08,
          opacity: interpolate(frame, [10, 28], [0, 1], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
          }),
          scale: interpolate(frame, [10, 1 * fps], [0.92, 1], {
            extrapolateLeft: "clamp",
            extrapolateRight: "clamp",
            easing: Easing.bezier(0.16, 1, 0.3, 1),
            output: "perceptual-scale",
          }),
        }}
      >
        Every policy.
        <br />
        <span style={{ color: c.gold }}>One platform.</span>
      </Interactive.Div>
      <Reveal delay={36}>
        <div
          style={{
            marginTop: 50,
            fontSize: 40,
            fontWeight: 600,
            color: c.navy200,
            letterSpacing: 4,
          }}
        >
          AUTHOR · APPROVE · ATTEST · COMPLY
        </div>
      </Reveal>
      <Reveal delay={52}>
        <div
          style={{
            marginTop: 56,
            padding: "22px 56px",
            borderRadius: 999,
            background: c.gold,
            color: c.navy950,
            fontSize: 40,
            fontWeight: 800,
          }}
        >
          EPMS · Now launching
        </div>
      </Reveal>
    </AbsoluteFill>
  );
};
