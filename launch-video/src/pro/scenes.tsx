import React from "react";
import { AbsoluteFill, interpolate, useCurrentFrame, useVideoConfig } from "remotion";
import { useCopy, useSceneLength, type Feature } from "./copy";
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
  useBody,
  useH1,
} from "./kit";

const cl = { extrapolateLeft: "clamp", extrapolateRight: "clamp" } as const;

/** Reveal text progressively: by character for Latin, by word for Arabic (keeps letters joined). */
const typed = (text: string, p: number, rtl: boolean) => {
  if (!rtl) return text.slice(0, Math.round(p * text.length));
  const words = text.split(" ");
  return words.slice(0, Math.round(p * words.length)).join(" ");
};

/* 1 ─ Opening statement ─────────────────────────────────────────── */
export const ProOpen: React.FC = () => {
  const frame = useCurrentFrame();
  const durationInFrames = useSceneLength();
  const c = useCopy();
  const H1 = useH1();
  // Final line lands at ~58% of the scene so it stretches with the voiceover.
  const last = Math.round(durationInFrames * 0.58);
  const dim = interpolate(frame, [last - 8, last + 8], [1, 0.28], cl);
  const size = c.dir === "rtl" ? 120 : 132;
  return (
    <Stage light={P.navy}>
      <Camera to={1.06}>
        <AbsoluteFill dir={c.dir} style={{ justifyContent: "center", paddingInlineStart: 220 }}>
          <div style={{ opacity: dim }}>
            <MaskLine delay={6} style={{ ...H1, fontSize: size }}>
              {c.open[0]}
            </MaskLine>
            <MaskLine delay={Math.round(last * 0.27)} style={{ ...H1, fontSize: size }}>
              {c.open[1]}
            </MaskLine>
            <MaskLine delay={Math.round(last * 0.5)} style={{ ...H1, fontSize: size }}>
              {c.open[2]}
            </MaskLine>
          </div>
          <MaskLine delay={last} style={{ ...H1, fontSize: size, color: P.gold }}>
            {c.open[3]}
          </MaskLine>
        </AbsoluteFill>
      </Camera>
    </Stage>
  );
};

/* 2 ─ Logo lockup ───────────────────────────────────────────────── */
export const ProLogo: React.FC = () => {
  const frame = useCurrentFrame();
  const c = useCopy();
  const rtl = c.dir === "rtl";
  const markIn = interpolate(frame, [0, 26], [0, 1], { ...cl, easing: ease });
  const spacing = interpolate(frame, [10, 60], [60, 22], { ...cl, easing: ease });
  return (
    <Stage light={P.navyGlow}>
      <Camera to={1.04}>
        <AbsoluteFill style={{ justifyContent: "center", alignItems: "center" }}>
          <div dir="ltr" style={{ display: "flex", alignItems: "center", gap: 48 }}>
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
              dir={c.dir}
              style={{
                fontFamily: rtl ? `${arabic}, ${body}` : body,
                fontSize: rtl ? 44 : 36,
                fontWeight: 500,
                color: P.muted,
                letterSpacing: rtl ? 0 : 10,
                textTransform: "uppercase",
              }}
            >
              {c.logoSub}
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
  const durationInFrames = useSceneLength();
  const c = useCopy();
  const H1 = useH1();
  const t = interpolate(frame, [0, 3 * fps], [0, 1], { ...cl, easing: easeInOut });
  const pan = interpolate(frame, [3 * fps, durationInFrames], [0, 0.35], { ...cl, easing: easeInOut });
  return (
    <Stage light={P.navyGlow}>
      <AbsoluteFill dir={c.dir} style={{ alignItems: "center", paddingTop: 90 }}>
        <Kicker delay={4}>{c.heroKicker}</Kicker>
        <MaskLine delay={10} style={{ ...H1, fontSize: 84, marginTop: 18, textAlign: "center" }}>
          {c.heroTitle}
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
            <Window src={c.heroSrc} width={1500} pan={pan} sweepAt={48} label={c.heroLabel} />
          </Tilt>
        </div>
      </AbsoluteFill>
    </Stage>
  );
};

/* 4 ─ Feature: screen on one side, story on the other ──────────── */
export const ProFeature: React.FC<{ which: 0 | 1 | 2 }> = ({ which }) => {
  const frame = useCurrentFrame();
  const durationInFrames = useSceneLength();
  const c = useCopy();
  const H1 = useH1();
  const bodyFont = useBody();
  const rtl = c.dir === "rtl";
  const f: Feature = c.features[which];
  // Text leads on alternate sides; in RTL the row mirrors automatically.
  const textFirst = which !== 1;
  const t = interpolate(frame, [0, 36], [0, 1], { ...cl, easing: ease });
  const drift = interpolate(frame, [0, durationInFrames], [0, 1]);
  // +1 when the screen sits on the physical right.
  const dir = textFirst !== rtl ? 1 : -1;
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
          {f.index}
          <span style={{ width: 60, height: 2, background: P.gold, opacity: 0.6 }} />
          <span
            style={{
              fontFamily: rtl ? `${arabic}, ${body}` : body,
              fontSize: rtl ? 30 : 22,
              fontWeight: rtl ? 700 : 600,
              letterSpacing: rtl ? 0 : 6,
              textTransform: "uppercase",
            }}
          >
            {f.kicker}
          </span>
        </div>
      </FadeUp>
      <MaskLine delay={12} style={{ ...H1, fontSize: rtl ? 76 : 92, marginTop: 30 }}>
        {f.title}
      </MaskLine>
      <FadeUp delay={26} style={{ marginTop: 34 }}>
        <div style={{ fontFamily: bodyFont, fontSize: rtl ? 38 : 36, lineHeight: rtl ? 1.6 : 1.45, color: P.muted }}>
          {f.text}
        </div>
      </FadeUp>
    </div>
  );
  const screen = (
    <div style={{ opacity: t, translate: `${(1 - t) * 160 * dir}px 0px` }}>
      <Tilt rx={6} ry={dir * -(16 - drift * 6)} perspective={2200}>
        <Window
          src={f.src}
          width={1080}
          pan={interpolate(frame, [20, durationInFrames], [0, f.pan], { ...cl, easing: easeInOut })}
          sweepAt={30}
          label={f.label}
        />
      </Tilt>
    </div>
  );
  return (
    <Stage light={P.navy} lightX={dir === 1 ? 70 : 30}>
      <AbsoluteFill
        dir={c.dir}
        style={{
          flexDirection: "row",
          alignItems: "center",
          justifyContent: "center",
          gap: 80,
          padding: "0 110px",
        }}
      >
        {textFirst ? (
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
  const c = useCopy();
  const H1 = useH1();
  const rtl = c.dir === "rtl";
  const t = interpolate(frame, [6, 46], [0, 1], { ...cl, easing: ease });
  return (
    <Stage light={P.navyGlow}>
      <AbsoluteFill dir={c.dir} style={{ alignItems: "center", paddingTop: 96 }}>
        <Kicker delay={2}>{c.biKicker}</Kicker>
        <MaskLine delay={8} style={{ ...H1, fontSize: 84, marginTop: 18 }}>
          {c.biTitle}
        </MaskLine>
        <FadeUp delay={22} style={{ marginTop: 16 }}>
          <div
            dir={rtl ? "ltr" : "rtl"}
            lang={rtl ? "en" : "ar"}
            style={{
              fontFamily: rtl ? display : arabic,
              fontSize: rtl ? 40 : 44,
              fontWeight: 500,
              color: P.goldSoft,
              letterSpacing: rtl ? "-0.01em" : 0,
            }}
          >
            {c.biSub}
          </div>
        </FadeUp>
      </AbsoluteFill>
      <AbsoluteFill style={{ justifyContent: "flex-end", alignItems: "center", paddingBottom: 40 }}>
        <div style={{ position: "relative", width: 1800, height: 640 }}>
          <div style={{ position: "absolute", left: interpolate(t, [0, 1], [380, 40]), bottom: 0, opacity: t }}>
            <Tilt rx={10} ry={interpolate(t, [0, 1], [0, 14])} perspective={2400}>
              <Window src="screens/dashboard.png" width={960} sweepAt={50} label="English · LTR" />
            </Tilt>
          </div>
          <div style={{ position: "absolute", right: interpolate(t, [0, 1], [380, 40]), bottom: 0, opacity: t }}>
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
export const ProAssistant: React.FC = () => {
  const frame = useCurrentFrame();
  const durationInFrames = useSceneLength();
  const c = useCopy();
  const H1 = useH1();
  const bodyFont = useBody();
  const rtl = c.dir === "rtl";
  const qEnd = Math.round(durationInFrames * 0.3);
  const aStart = qEnd + 14;
  const aEnd = Math.round(durationInFrames * 0.7);
  const qP = interpolate(frame, [20, qEnd], [0, 1], cl);
  const aP = interpolate(frame, [aStart, aEnd], [0, 1], cl);
  const bubbleIn = interpolate(frame, [aStart - 8, aStart + 4], [0, 1], { ...cl, easing: ease });
  const citeIn = interpolate(frame, [aEnd + 2, aEnd + 14], [0, 1], { ...cl, easing: ease });
  return (
    <Stage light="#5B3FD1" lightX={rtl ? 35 : 65}>
      <AbsoluteFill dir={c.dir} style={{ flexDirection: "row", alignItems: "center", padding: "0 150px", gap: 80 }}>
        <div style={{ width: 640 }}>
          <Kicker delay={2}>{c.aiKicker}</Kicker>
          <MaskLine delay={8} style={{ ...H1, fontSize: rtl ? 84 : 92, marginTop: 26 }}>
            {c.aiLines[0]}
          </MaskLine>
          <MaskLine delay={16} style={{ ...H1, fontSize: rtl ? 84 : 92 }}>
            {c.aiLines[1]}
          </MaskLine>
          <FadeUp delay={28} style={{ marginTop: 34 }}>
            <div style={{ fontFamily: bodyFont, fontSize: 34, lineHeight: rtl ? 1.6 : 1.45, color: P.muted }}>
              {c.aiText}
            </div>
          </FadeUp>
        </div>
        <div style={{ position: "relative", flex: 1, height: 760 }}>
          <div style={{ position: "absolute", inset: 0, opacity: 0.9 }}>
            <Tilt rx={4} ry={rtl ? 10 : -10}>
              <Window src={c.aiSrc} width={1040} sweepAt={12} label={c.aiLabel} />
            </Tilt>
          </div>
          <div
            style={{
              position: "absolute",
              insetInlineEnd: -20,
              top: 120,
              width: 780,
              display: "flex",
              flexDirection: "column",
              gap: 22,
            }}
          >
            <div
              style={{
                alignSelf: "flex-end",
                padding: "22px 30px",
                borderRadius: rtl ? "26px 26px 26px 6px" : "26px 26px 6px 26px",
                background: P.navy,
                color: "white",
                fontFamily: bodyFont,
                fontSize: 32,
                fontWeight: 500,
                boxShadow: "0 30px 60px -20px rgba(0,0,0,.7)",
                opacity: qP > 0 ? 1 : 0,
              }}
            >
              {typed(c.aiQ, qP, rtl)}
            </div>
            <div
              style={{
                padding: "26px 32px",
                borderRadius: rtl ? "26px 26px 6px 26px" : "26px 26px 26px 6px",
                background: "rgba(10,20,48,0.92)",
                border: "1px solid rgba(167,139,250,0.35)",
                boxShadow: "0 40px 80px -20px rgba(0,0,0,.8)",
                opacity: bubbleIn,
                translate: `0px ${(1 - bubbleIn) * 20}px`,
              }}
            >
              <div
                style={{
                  fontFamily: bodyFont,
                  fontSize: rtl ? 24 : 20,
                  fontWeight: 600,
                  letterSpacing: rtl ? 0 : 3,
                  color: "#A78BFA",
                }}
              >
                {c.aiName}
              </div>
              <div
                style={{
                  fontFamily: bodyFont,
                  fontSize: 32,
                  lineHeight: rtl ? 1.6 : 1.45,
                  color: P.text,
                  marginTop: 12,
                  minHeight: rtl ? 104 : 92,
                }}
              >
                {typed(c.aiA, aP, rtl)}
              </div>
              <div
                dir="ltr"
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
                {c.aiCite}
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
  const durationInFrames = useSceneLength();
  const c = useCopy();
  const H1 = useH1();
  const t = interpolate(frame, [0, 40], [0, 1], { ...cl, easing: ease });
  return (
    <Stage light={P.navy}>
      <AbsoluteFill style={{ justifyContent: "center", alignItems: "center" }}>
        <div style={{ opacity: t, scale: String(interpolate(frame, [0, durationInFrames], [1.0, 1.12])) }}>
          <Tilt rx={interpolate(t, [0, 1], [24, 14])} ry={0} rz={interpolate(t, [0, 1], [-6, -3])}>
            <Window src={c.anSrc} width={1700} dark sweepAt={20} label={c.anLabel} />
          </Tilt>
        </div>
      </AbsoluteFill>
      <AbsoluteFill style={{ background: `linear-gradient(0deg, ${P.ink} 6%, ${P.ink}D9 34%, transparent 70%)` }} />
      <AbsoluteFill dir={c.dir} style={{ justifyContent: "flex-end", alignItems: "center", paddingBottom: 120 }}>
        <Kicker delay={8}>{c.anKicker}</Kicker>
        <MaskLine delay={14} style={{ ...H1, fontSize: 96, marginTop: 18 }}>
          {c.anTitle}
        </MaskLine>
      </AbsoluteFill>
    </Stage>
  );
};

/* 8 ─ Close ─────────────────────────────────────────────────────── */
export const ProClose: React.FC = () => {
  const c = useCopy();
  const H1 = useH1();
  const bodyFont = useBody();
  const rtl = c.dir === "rtl";
  return (
    <Stage light={P.navyGlow}>
      <Camera to={1.03}>
        <AbsoluteFill dir={c.dir} style={{ justifyContent: "center", alignItems: "center" }}>
          <FadeUp delay={0} y={10}>
            <Mark size={110} delay={0} />
          </FadeUp>
          <MaskLine delay={14} style={{ ...H1, fontSize: rtl ? 150 : 140, marginTop: 40, textAlign: "center" }}>
            {c.closeTitle}
          </MaskLine>
          <div style={{ marginTop: 40 }}>
            <Hairline delay={30} width={900} />
          </div>
          <FadeUp delay={40} style={{ marginTop: 36 }}>
            <div style={{ fontFamily: display, fontSize: 54, fontWeight: 700, color: P.text, letterSpacing: 14 }}>
              EPMS
            </div>
          </FadeUp>
          <FadeUp delay={52} style={{ marginTop: 18 }}>
            <div style={{ fontFamily: bodyFont, fontSize: rtl ? 32 : 28, color: P.muted, letterSpacing: rtl ? 0 : 3 }}>
              {c.closeTag}
            </div>
          </FadeUp>
        </AbsoluteFill>
      </Camera>
    </Stage>
  );
};
