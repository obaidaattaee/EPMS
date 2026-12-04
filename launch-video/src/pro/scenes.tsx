import React from "react";
import { AbsoluteFill, interpolate, useCurrentFrame, useVideoConfig } from "remotion";
import {
  Camera,
  FadeUp,
  Hairline,
  Kicker,
  Mark,
  MaskLine,
  P,
  Stage,
  Tilt,
  Window,
  arabic,
  body,
  display,
  ease,
  easeInOut,
} from "./kit";

const cl = { extrapolateLeft: "clamp", extrapolateRight: "clamp" } as const;

const H1: React.CSSProperties = {
  fontFamily: display,
  fontWeight: 700,
  color: P.text,
  letterSpacing: "-0.035em",
  lineHeight: 1.02,
};

/* 1 ─ Opening statement ─────────────────────────────────────────── */
export const ProOpen: React.FC = () => {
  const frame = useCurrentFrame();
  const dim = interpolate(frame, [62, 78], [1, 0.28], cl);
  return (
    <Stage light={P.navy}>
      <Camera to={1.06}>
        <AbsoluteFill style={{ justifyContent: "center", paddingLeft: 220 }}>
          <div style={{ opacity: dim }}>
            <MaskLine delay={6} style={{ ...H1, fontSize: 132 }}>
              Every policy.
            </MaskLine>
            <MaskLine delay={18} style={{ ...H1, fontSize: 132 }}>
              Every approval.
            </MaskLine>
            <MaskLine delay={30} style={{ ...H1, fontSize: 132 }}>
              Every signature.
            </MaskLine>
          </div>
          <MaskLine delay={70} style={{ ...H1, fontSize: 132, color: P.gold }}>
            One system of record.
          </MaskLine>
        </AbsoluteFill>
      </Camera>
    </Stage>
  );
};

/* 2 ─ Logo lockup ───────────────────────────────────────────────── */
export const ProLogo: React.FC = () => {
  const frame = useCurrentFrame();
  const markIn = interpolate(frame, [0, 26], [0, 1], { ...cl, easing: ease });
  const spacing = interpolate(frame, [10, 60], [60, 22], { ...cl, easing: ease });
  return (
    <Stage light={P.navyGlow}>
      <Camera to={1.04}>
        <AbsoluteFill style={{ justifyContent: "center", alignItems: "center" }}>
          <div style={{ display: "flex", alignItems: "center", gap: 48 }}>
            <div
              style={{
                opacity: markIn,
                scale: String(0.85 + markIn * 0.15),
                filter: `drop-shadow(0 0 50px ${P.gold}55)`,
              }}
            >
              <Mark size={170} delay={0} />
            </div>
            <div
              style={{
                fontFamily: display,
                fontWeight: 800,
                fontSize: 210,
                color: P.text,
                letterSpacing: spacing,
                opacity: interpolate(frame, [10, 30], [0, 1], cl),
              }}
            >
              EPMS
            </div>
          </div>
          <div style={{ marginTop: 34 }}>
            <Hairline delay={30} width={760} />
          </div>
          <FadeUp delay={42} style={{ marginTop: 30 }}>
            <div
              style={{
                fontFamily: body,
                fontSize: 36,
                fontWeight: 500,
                color: P.muted,
                letterSpacing: 10,
                textTransform: "uppercase",
              }}
            >
              Enterprise Policy Management
            </div>
          </FadeUp>
        </AbsoluteFill>
      </Camera>
    </Stage>
  );
};

/* 3 ─ Hero product reveal ───────────────────────────────────────── */
export const ProHero: React.FC = () => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const t = interpolate(frame, [0, 3 * fps], [0, 1], { ...cl, easing: easeInOut });
  const pan = interpolate(frame, [3 * fps, 6 * fps], [0, 0.35], { ...cl, easing: easeInOut });
  return (
    <Stage light={P.navyGlow}>
      <AbsoluteFill style={{ alignItems: "center", paddingTop: 90 }}>
        <Kicker delay={4}>Introducing EPMS</Kicker>
        <MaskLine delay={10} style={{ ...H1, fontSize: 84, marginTop: 18, textAlign: "center" }}>
          Your whole policy program. One view.
        </MaskLine>
      </AbsoluteFill>
      <AbsoluteFill style={{ justifyContent: "flex-end", alignItems: "center" }}>
        <div
          style={{
            translate: `0px ${interpolate(t, [0, 1], [380, 130])}px`,
            opacity: interpolate(frame, [0, 14], [0, 1], cl),
          }}
        >
          <Tilt
            rx={interpolate(t, [0, 1], [38, 8])}
            ry={interpolate(t, [0, 1], [-18, 0])}
            rz={interpolate(t, [0, 1], [4, 0])}
            z={interpolate(t, [0, 1], [-500, 0])}
          >
            <Window src="screens/dashboard.png" width={1500} pan={pan} sweepAt={48} label="EPMS · Dashboard" />
          </Tilt>
        </div>
      </AbsoluteFill>
    </Stage>
  );
};

/* 4 ─ Feature: screen on one side, story on the other ──────────── */
export const ProFeature: React.FC<{
  index: string;
  kicker: string;
  title: string;
  text: string;
  src: string;
  label: string;
  side: "left" | "right";
  pan?: number;
}> = ({ index, kicker, title, text, src, label, side, pan = 0.2 }) => {
  const frame = useCurrentFrame();
  const { durationInFrames } = useVideoConfig();
  const t = interpolate(frame, [0, 36], [0, 1], { ...cl, easing: ease });
  const drift = interpolate(frame, [0, durationInFrames], [0, 1]);
  const dir = side === "right" ? 1 : -1;
  const textBlock = (
    <div style={{ width: 740 }}>
      <FadeUp delay={6} y={10}>
        <div
          style={{
            fontFamily: display,
            fontSize: 30,
            fontWeight: 600,
            color: P.gold,
            display: "flex",
            alignItems: "center",
            gap: 18,
          }}
        >
          {index}
          <span style={{ width: 60, height: 2, background: P.gold, opacity: 0.6 }} />
          <span style={{ fontFamily: body, fontSize: 22, letterSpacing: 6, textTransform: "uppercase" }}>
            {kicker}
          </span>
        </div>
      </FadeUp>
      <MaskLine delay={12} style={{ ...H1, fontSize: 92, marginTop: 30 }}>
        {title}
      </MaskLine>
      <FadeUp delay={26} style={{ marginTop: 34 }}>
        <div style={{ fontFamily: body, fontSize: 36, lineHeight: 1.45, color: P.muted }}>{text}</div>
      </FadeUp>
    </div>
  );
  const screen = (
    <div
      style={{
        opacity: t,
        translate: `${(1 - t) * 160 * dir}px 0px`,
      }}
    >
      <Tilt rx={6} ry={dir * -(16 - drift * 6)} perspective={2200}>
        <Window
          src={src}
          width={1080}
          pan={interpolate(frame, [20, durationInFrames], [0, pan], { ...cl, easing: easeInOut })}
          sweepAt={30}
          label={label}
        />
      </Tilt>
    </div>
  );
  return (
    <Stage light={P.navy} lightX={side === "right" ? 70 : 30}>
      <AbsoluteFill
        style={{
          flexDirection: "row",
          alignItems: "center",
          justifyContent: "center",
          gap: 80,
          padding: "0 110px",
        }}
      >
        {side === "right" ? (
          <>
            {textBlock}
            {screen}
          </>
        ) : (
          <>
            {screen}
            {textBlock}
          </>
        )}
      </AbsoluteFill>
    </Stage>
  );
};

/* 5 ─ Bilingual: EN and AR side by side ─────────────────────────── */
export const ProBilingual: React.FC = () => {
  const frame = useCurrentFrame();
  const t = interpolate(frame, [6, 46], [0, 1], { ...cl, easing: ease });
  return (
    <Stage light={P.navyGlow}>
      <AbsoluteFill style={{ alignItems: "center", paddingTop: 96 }}>
        <Kicker delay={2}>Bilingual by design</Kicker>
        <MaskLine delay={8} style={{ ...H1, fontSize: 84, marginTop: 18 }}>
          Arabic and English. Equally native.
        </MaskLine>
        <FadeUp delay={22} style={{ marginTop: 16 }}>
          <div dir="rtl" lang="ar" style={{ fontFamily: arabic, fontSize: 44, fontWeight: 500, color: P.goldSoft }}>
            العربية والإنجليزية، بنفس الإتقان
          </div>
        </FadeUp>
      </AbsoluteFill>
      <AbsoluteFill style={{ justifyContent: "flex-end", alignItems: "center", paddingBottom: 40 }}>
        <div style={{ position: "relative", width: 1800, height: 640 }}>
          <div
            style={{
              position: "absolute",
              left: interpolate(t, [0, 1], [380, 40]),
              bottom: 0,
              opacity: t,
            }}
          >
            <Tilt rx={10} ry={interpolate(t, [0, 1], [0, 14])} perspective={2400}>
              <Window src="screens/dashboard.png" width={960} sweepAt={50} label="English · LTR" />
            </Tilt>
          </div>
          <div
            style={{
              position: "absolute",
              right: interpolate(t, [0, 1], [380, 40]),
              bottom: 0,
              opacity: t,
            }}
          >
            <Tilt rx={10} ry={interpolate(t, [0, 1], [0, -14])} perspective={2400}>
              <Window src="screens/dashboard-ar.png" width={960} sweepAt={58} label="العربية · RTL" />
            </Tilt>
          </div>
        </div>
      </AbsoluteFill>
    </Stage>
  );
};

/* 6 ─ AI assistant ─────────────────────────────────────────────── */
const Q = "How fast must I report a lost laptop?";
const A = "Report a lost or stolen device to the IT Service Desk within 2 hours.";

export const ProAssistant: React.FC = () => {
  const frame = useCurrentFrame();
  const qChars = Math.round(interpolate(frame, [20, 48], [0, Q.length], cl));
  const aChars = Math.round(interpolate(frame, [62, 112], [0, A.length], cl));
  const bubbleIn = interpolate(frame, [54, 66], [0, 1], { ...cl, easing: ease });
  const citeIn = interpolate(frame, [114, 126], [0, 1], { ...cl, easing: ease });
  return (
    <Stage light="#5B3FD1" lightX={65}>
      <AbsoluteFill style={{ flexDirection: "row", alignItems: "center", padding: "0 150px", gap: 80 }}>
        <div style={{ width: 620 }}>
          <Kicker delay={2}>AI policy assistant</Kicker>
          <MaskLine delay={8} style={{ ...H1, fontSize: 92, marginTop: 26 }}>
            Ask anything.
          </MaskLine>
          <MaskLine delay={16} style={{ ...H1, fontSize: 92 }}>
            Get the clause.
          </MaskLine>
          <FadeUp delay={28} style={{ marginTop: 34 }}>
            <div style={{ fontFamily: body, fontSize: 34, lineHeight: 1.45, color: P.muted }}>
              Answers come only from your published policies, with a citation every time.
            </div>
          </FadeUp>
        </div>
        <div style={{ position: "relative", flex: 1, height: 760 }}>
          <div style={{ position: "absolute", inset: 0, opacity: 0.9 }}>
            <Tilt rx={4} ry={-10}>
              <Window src="screens/assistant.png" width={1040} sweepAt={12} label="EPMS · AI Assistant" />
            </Tilt>
          </div>
          <div
            style={{
              position: "absolute",
              right: -20,
              top: 120,
              width: 760,
              display: "flex",
              flexDirection: "column",
              gap: 22,
            }}
          >
            <div
              style={{
                alignSelf: "flex-end",
                padding: "22px 30px",
                borderRadius: "26px 26px 6px 26px",
                background: P.navy,
                color: "white",
                fontFamily: body,
                fontSize: 32,
                fontWeight: 500,
                boxShadow: "0 30px 60px -20px rgba(0,0,0,.7)",
                opacity: qChars > 0 ? 1 : 0,
              }}
            >
              {Q.slice(0, qChars)}
            </div>
            <div
              style={{
                padding: "26px 32px",
                borderRadius: "26px 26px 26px 6px",
                background: "rgba(10,20,48,0.92)",
                border: "1px solid rgba(167,139,250,0.35)",
                boxShadow: "0 40px 80px -20px rgba(0,0,0,.8)",
                opacity: bubbleIn,
                translate: `0px ${(1 - bubbleIn) * 20}px`,
              }}
            >
              <div style={{ fontFamily: body, fontSize: 20, fontWeight: 600, letterSpacing: 3, color: "#A78BFA" }}>
                ✦ POLICY ASSISTANT
              </div>
              <div style={{ fontFamily: body, fontSize: 32, lineHeight: 1.45, color: P.text, marginTop: 12, minHeight: 92 }}>
                {A.slice(0, aChars)}
              </div>
              <div
                style={{
                  marginTop: 16,
                  display: "inline-block",
                  padding: "10px 18px",
                  borderRadius: 12,
                  border: `1px solid ${P.gold}88`,
                  background: `${P.gold}1A`,
                  color: P.goldSoft,
                  fontFamily: body,
                  fontSize: 24,
                  fontWeight: 600,
                  opacity: citeIn,
                }}
              >
                POL-IT-0012 · v3.1 · §3.6
              </div>
            </div>
          </div>
        </div>
      </AbsoluteFill>
    </Stage>
  );
};

/* 7 ─ Analytics (dark mode) ─────────────────────────────────────── */
export const ProAnalytics: React.FC = () => {
  const frame = useCurrentFrame();
  const { durationInFrames } = useVideoConfig();
  const t = interpolate(frame, [0, 40], [0, 1], { ...cl, easing: ease });
  return (
    <Stage light={P.navy}>
      <AbsoluteFill style={{ justifyContent: "center", alignItems: "center" }}>
        <div
          style={{
            opacity: t,
            scale: String(interpolate(frame, [0, durationInFrames], [1.0, 1.12])),
          }}
        >
          <Tilt rx={interpolate(t, [0, 1], [24, 14])} ry={0} rz={interpolate(t, [0, 1], [-6, -3])}>
            <Window src="screens/analytics.png" width={1700} dark sweepAt={20} label="EPMS · Analytics" />
          </Tilt>
        </div>
      </AbsoluteFill>
      <AbsoluteFill
        style={{
          background: `linear-gradient(0deg, ${P.ink} 6%, ${P.ink}D9 34%, transparent 70%)`,
        }}
      />
      <AbsoluteFill style={{ justifyContent: "flex-end", alignItems: "center", paddingBottom: 120 }}>
        <Kicker delay={8}>Live analytics</Kicker>
        <MaskLine delay={14} style={{ ...H1, fontSize: 96, marginTop: 18 }}>
          See risk before auditors do.
        </MaskLine>
      </AbsoluteFill>
    </Stage>
  );
};

/* 8 ─ Close ─────────────────────────────────────────────────────── */
export const ProClose: React.FC = () => {
  return (
    <Stage light={P.navyGlow}>
      <Camera to={1.03}>
        <AbsoluteFill style={{ justifyContent: "center", alignItems: "center" }}>
          <FadeUp delay={0} y={10}>
            <Mark size={110} delay={0} />
          </FadeUp>
          <MaskLine delay={14} style={{ ...H1, fontSize: 140, marginTop: 40, textAlign: "center" }}>
            Govern with confidence.
          </MaskLine>
          <div style={{ marginTop: 40 }}>
            <Hairline delay={30} width={900} />
          </div>
          <FadeUp delay={40} style={{ marginTop: 36 }}>
            <div
              style={{
                fontFamily: display,
                fontSize: 54,
                fontWeight: 700,
                color: P.text,
                letterSpacing: 14,
              }}
            >
              EPMS
            </div>
          </FadeUp>
          <FadeUp delay={52} style={{ marginTop: 18 }}>
            <div style={{ fontFamily: body, fontSize: 28, color: P.muted, letterSpacing: 3 }}>
              Arabic &amp; English · Cloud, dedicated or on-premises
            </div>
          </FadeUp>
        </AbsoluteFill>
      </Camera>
    </Stage>
  );
};
