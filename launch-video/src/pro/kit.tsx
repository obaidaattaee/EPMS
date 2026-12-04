import React from "react";
import {
  AbsoluteFill,
  Easing,
  Img,
  interpolate,
  staticFile,
  useCurrentFrame,
} from "remotion";
import { loadFont as loadInterTight } from "@remotion/google-fonts/InterTight";
import { loadFont as loadInter } from "@remotion/google-fonts/Inter";
import { loadFont as loadPlex } from "@remotion/google-fonts/IBMPlexSansArabic";
import { useCopy, useSceneLength } from "./copy";

export const display = loadInterTight("normal", {
  weights: ["500", "600", "700", "800"],
  subsets: ["latin"],
}).fontFamily;
export const body = loadInter("normal", {
  weights: ["400", "500", "600"],
  subsets: ["latin"],
}).fontFamily;
export const arabic = loadPlex("normal", {
  weights: ["400", "500", "600", "700"],
  subsets: ["arabic"],
}).fontFamily;

export const P = {
  ink: "#04091A",
  ink2: "#0A1430",
  navy: "#1E3A8A",
  navyGlow: "#2F4FA8",
  gold: "#D4AF37",
  goldSoft: "#E7CF7A",
  text: "#F4F6FB",
  muted: "#8E9BBA",
  line: "rgba(255,255,255,0.10)",
};

export const ease = Easing.bezier(0.16, 1, 0.3, 1);
export const easeInOut = Easing.bezier(0.65, 0, 0.35, 1);

const cl = { extrapolateLeft: "clamp", extrapolateRight: "clamp" } as const;

export const useProgress = (from: number, dur: number, easing = ease) => {
  const frame = useCurrentFrame();
  return interpolate(frame, [from, from + dur], [0, 1], { ...cl, easing });
};

/** Deep stage: near-black navy, soft top light, vignette. */
export const Stage: React.FC<{
  children?: React.ReactNode;
  light?: string;
  lightX?: number;
}> = ({ children, light = P.navyGlow, lightX = 50 }) => {
  const frame = useCurrentFrame();
  const durationInFrames = useSceneLength();
  const drift = interpolate(frame, [0, durationInFrames], [-4, 4]);
  return (
    <AbsoluteFill style={{ background: P.ink, overflow: "hidden" }}>
      <AbsoluteFill
        style={{
          background: `radial-gradient(1400px 800px at ${lightX + drift}% -10%, ${light}66 0%, transparent 60%)`,
        }}
      />
      <AbsoluteFill
        style={{
          background: `radial-gradient(900px 500px at ${50 - drift}% 115%, ${P.gold}14 0%, transparent 70%)`,
        }}
      />
      {children}
      <AbsoluteFill
        style={{
          pointerEvents: "none",
          background:
            "radial-gradient(ellipse at center, transparent 55%, rgba(0,0,0,0.55) 100%)",
        }}
      />
    </AbsoluteFill>
  );
};

/** Slow continuous push-in over the whole scene. */
export const Camera: React.FC<{
  children: React.ReactNode;
  from?: number;
  to?: number;
}> = ({ children, from = 1, to = 1.05 }) => {
  const frame = useCurrentFrame();
  const durationInFrames = useSceneLength();
  return (
    <AbsoluteFill
      style={{
        scale: String(
          interpolate(frame, [0, durationInFrames], [from, to], {
            easing: Easing.bezier(0.33, 0, 0.67, 1),
          }),
        ),
      }}
    >
      {children}
    </AbsoluteFill>
  );
};

/** A line of text that slides up out of a mask. */
export const MaskLine: React.FC<{
  delay: number;
  children: React.ReactNode;
  style?: React.CSSProperties;
  dur?: number;
}> = ({ delay, children, style, dur = 22 }) => {
  const p = useProgress(delay, dur);
  return (
    <div style={{ overflow: "hidden", paddingBottom: "0.08em", ...style }}>
      <div style={{ translate: `0px ${(1 - p) * 110}%`, opacity: 0.2 + p * 0.8 }}>
        {children}
      </div>
    </div>
  );
};

export const FadeUp: React.FC<{
  delay: number;
  children: React.ReactNode;
  style?: React.CSSProperties;
  y?: number;
}> = ({ delay, children, style, y = 24 }) => {
  const p = useProgress(delay, 24);
  return (
    <div style={{ opacity: p, translate: `0px ${(1 - p) * y}px`, ...style }}>
      {children}
    </div>
  );
};

/** Thin gold hairline that draws from the centre. */
export const Hairline: React.FC<{ delay: number; width: number }> = ({
  delay,
  width,
}) => {
  const p = useProgress(delay, 28, easeInOut);
  return (
    <div
      style={{
        width: width * p,
        height: 2,
        background: `linear-gradient(90deg, transparent, ${P.gold}, transparent)`,
      }}
    />
  );
};

export const Kicker: React.FC<{ children: React.ReactNode; delay: number }> = ({
  children,
  delay,
}) => {
  const rtl = useCopy().dir === "rtl";
  return (
    <FadeUp delay={delay} y={12}>
      <div
        style={{
          fontFamily: rtl ? `${arabic}, ${body}` : body,
          fontSize: rtl ? 30 : 22,
          fontWeight: rtl ? 700 : 600,
          letterSpacing: rtl ? 0 : 7,
          textTransform: "uppercase",
          color: P.gold,
        }}
      >
        {children}
      </div>
    </FadeUp>
  );
};

/** Headline style for the current language. */
export const useH1 = (): React.CSSProperties => {
  const rtl = useCopy().dir === "rtl";
  return rtl
    ? { fontFamily: `${arabic}, ${display}`, fontWeight: 700, color: P.text, letterSpacing: 0, lineHeight: 1.3 }
    : { fontFamily: display, fontWeight: 700, color: P.text, letterSpacing: "-0.035em", lineHeight: 1.02 };
};

/** Body-copy font for the current language. */
export const useBody = () => (useCopy().dir === "rtl" ? `${arabic}, ${body}` : body);

/** EPMS shield mark with a drawn check. */
export const Mark: React.FC<{ size: number; delay?: number }> = ({
  size,
  delay = 0,
}) => {
  const draw = useProgress(delay + 10, 24, easeInOut);
  return (
    <svg width={size} height={size * 1.12} viewBox="0 0 200 224">
      <defs>
        <linearGradient id="pmark" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={P.goldSoft} />
          <stop offset="100%" stopColor={P.gold} />
        </linearGradient>
      </defs>
      <path
        d="M100 8 L184 40 V110 C184 162 148 198 100 216 C52 198 16 162 16 110 V40 Z"
        fill="url(#pmark)"
      />
      <path
        d="M62 112 L90 140 L142 86"
        fill="none"
        stroke={P.ink}
        strokeWidth={15}
        strokeLinecap="round"
        strokeLinejoin="round"
        pathLength={1}
        strokeDasharray={1}
        strokeDashoffset={1 - draw}
      />
    </svg>
  );
};

/** Product window: real screenshot in a minimal browser chrome, with a light sweep. */
export const Window: React.FC<{
  src: string;
  width: number;
  /** 0..1 vertical pan through the screenshot */
  pan?: number;
  sweepAt?: number;
  label?: string;
  dark?: boolean;
}> = ({ src, width, pan = 0, sweepAt = 20, label = "EPMS", dark = false }) => {
  const frame = useCurrentFrame();
  const viewH = width * 0.625; // 16:10 viewport
  const imgH = width * (1500 / 2400);
  const sweep = interpolate(frame, [sweepAt, sweepAt + 40], [-40, 140], cl);
  return (
    <div
      style={{
        width,
        borderRadius: 18,
        overflow: "hidden",
        background: dark ? "#0B1328" : "#F3F5FA",
        boxShadow: `0 0 0 1px rgba(255,255,255,0.08), 0 60px 120px -30px rgba(0,0,0,0.85), 0 0 120px -20px ${P.navyGlow}88`,
        position: "relative",
      }}
    >
      <div
        dir="ltr"
        style={{
          height: 44,
          display: "flex",
          alignItems: "center",
          gap: 9,
          padding: "0 18px",
          background: dark ? "#0E1830" : "#E9EDF5",
          borderBottom: dark ? "1px solid #1E2C4D" : "1px solid #D9DFEA",
        }}
      >
        {["#FF5F57", "#FEBC2E", "#28C840"].map((c) => (
          <div key={c} style={{ width: 13, height: 13, borderRadius: 7, background: c }} />
        ))}
        <div
          style={{
            margin: "0 auto",
            padding: "5px 60px",
            borderRadius: 8,
            fontFamily: `${body}, ${arabic}`,
            fontSize: 15,
            color: dark ? "#8EA5D6" : "#64748B",
            background: dark ? "#0B1328" : "#F7F9FC",
          }}
        >
          {label}
        </div>
      </div>
      <div style={{ height: viewH, overflow: "hidden", position: "relative" }}>
        <Img
          src={staticFile(src)}
          style={{
            width,
            height: imgH,
            display: "block",
            translate: `0px ${-pan * Math.max(0, imgH - viewH)}px`,
          }}
        />
        <div
          style={{
            position: "absolute",
            top: 0,
            bottom: 0,
            left: `${sweep}%`,
            width: "30%",
            background:
              "linear-gradient(100deg, transparent 0%, rgba(255,255,255,0.22) 50%, transparent 100%)",
            mixBlendMode: "screen",
          }}
        />
      </div>
    </div>
  );
};

/** Wraps children in a 3D-tilted plane. */
export const Tilt: React.FC<{
  children: React.ReactNode;
  rx: number;
  ry: number;
  rz?: number;
  z?: number;
  perspective?: number;
}> = ({ children, rx, ry, rz = 0, z = 0, perspective = 2600 }) => (
  <div style={{ perspective }}>
    <div
      style={{
        transform: `translateZ(${z}px) rotateX(${rx}deg) rotateY(${ry}deg) rotateZ(${rz}deg)`,
        transformStyle: "preserve-3d",
      }}
    >
      {children}
    </div>
  </div>
);
