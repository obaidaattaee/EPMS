import React from "react";
import {
  AbsoluteFill,
  Easing,
  interpolate,
  useCurrentFrame,
  useVideoConfig,
} from "remotion";
import { c, inter } from "./theme";

const clamp = {
  extrapolateLeft: "clamp",
  extrapolateRight: "clamp",
} as const;

/** 0 → 1 entrance progress, starting at `delay` frames. */
export const useEnter = (delay: number, duration = 18) => {
  const frame = useCurrentFrame();
  return interpolate(frame, [delay, delay + duration], [0, 1], {
    ...clamp,
    easing: Easing.bezier(0.16, 1, 0.3, 1),
  });
};

/** Fades and lifts its children in. */
export const Reveal: React.FC<{
  delay?: number;
  distance?: number;
  style?: React.CSSProperties;
  children: React.ReactNode;
}> = ({ delay = 0, distance = 40, style, children }) => {
  const p = useEnter(delay);
  return (
    <div
      style={{
        opacity: p,
        translate: `0px ${(1 - p) * distance}px`,
        ...style,
      }}
    >
      {children}
    </div>
  );
};

/** Navy backdrop with a slow-moving glow and a faint grid. */
export const Backdrop: React.FC<{ glow?: string }> = ({ glow = c.navy500 }) => {
  const frame = useCurrentFrame();
  const { durationInFrames } = useVideoConfig();
  const drift = interpolate(frame, [0, durationInFrames], [0, 1]);
  return (
    <AbsoluteFill
      style={{
        background: `radial-gradient(1100px 700px at ${30 + drift * 25}% ${
          35 + drift * 10
        }%, ${glow}55 0%, transparent 60%), radial-gradient(900px 600px at 85% 90%, ${c.gold}22 0%, transparent 60%), linear-gradient(160deg, ${c.navy900} 0%, ${c.navy950} 100%)`,
      }}
    >
      <AbsoluteFill
        style={{
          backgroundImage: `linear-gradient(${c.navy200}10 1px, transparent 1px), linear-gradient(90deg, ${c.navy200}10 1px, transparent 1px)`,
          backgroundSize: "80px 80px",
          maskImage:
            "radial-gradient(ellipse at center, black 30%, transparent 75%)",
        }}
      />
    </AbsoluteFill>
  );
};

/** Small uppercase label above a headline. */
export const Eyebrow: React.FC<{ children: React.ReactNode; delay?: number }> = ({
  children,
  delay = 0,
}) => (
  <Reveal delay={delay} distance={20}>
    <div
      style={{
        fontFamily: inter,
        fontSize: 26,
        fontWeight: 700,
        letterSpacing: 6,
        textTransform: "uppercase",
        color: c.gold,
      }}
    >
      {children}
    </div>
  </Reveal>
);

/** EPMS shield mark: navy shield, gold rim, animated check. */
export const Logo: React.FC<{ size?: number; delay?: number }> = ({
  size = 220,
  delay = 0,
}) => {
  const frame = useCurrentFrame();
  const draw = interpolate(frame, [delay + 12, delay + 34], [1, 0], {
    ...clamp,
    easing: Easing.bezier(0.65, 0, 0.35, 1),
  });
  return (
    <svg width={size} height={size * 1.12} viewBox="0 0 200 224">
      <defs>
        <linearGradient id="shield" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={c.navy500} />
          <stop offset="100%" stopColor={c.navy700} />
        </linearGradient>
      </defs>
      <path
        d="M100 8 L184 40 V110 C184 162 148 198 100 216 C52 198 16 162 16 110 V40 Z"
        fill="url(#shield)"
        stroke={c.gold}
        strokeWidth={6}
      />
      <path
        d="M62 112 L90 140 L142 86"
        fill="none"
        stroke={c.white}
        strokeWidth={14}
        strokeLinecap="round"
        strokeLinejoin="round"
        pathLength={1}
        strokeDasharray={1}
        strokeDashoffset={draw}
      />
    </svg>
  );
};

/** Glassy card used across scenes. */
export const Card: React.FC<{
  style?: React.CSSProperties;
  children: React.ReactNode;
}> = ({ style, children }) => (
  <div
    style={{
      background: "linear-gradient(180deg, #ffffff14 0%, #ffffff08 100%)",
      border: `1px solid ${c.navy200}33`,
      borderRadius: 28,
      boxShadow: "0 40px 80px -30px rgba(0,0,0,.6)",
      ...style,
    }}
  >
    {children}
  </div>
);
