import { loadFont as loadInter } from "@remotion/google-fonts/Inter";
import { loadFont as loadPlex } from "@remotion/google-fonts/IBMPlexSansArabic";

export const inter = loadInter("normal", {
  weights: ["400", "500", "600", "700", "800"],
  subsets: ["latin"],
}).fontFamily;

export const plexArabic = loadPlex("normal", {
  weights: ["400", "600", "700"],
  subsets: ["arabic"],
}).fontFamily;

// EPMS brand tokens (docs/03-design-system.md)
export const c = {
  navy950: "#07112A",
  navy900: "#0B1B3F",
  navy800: "#122656",
  navy700: "#172F6E",
  navy600: "#1E3A8A",
  navy500: "#3D5CA8",
  navy300: "#8EA5D6",
  navy200: "#B9C8E8",
  gold: "#C9A227",
  sky: "#0EA5E9",
  teal: "#14B8A6",
  violet: "#A78BFA",
  success: "#4ADE80",
  warning: "#FBBF24",
  danger: "#F87171",
  white: "#FFFFFF",
};
