import { createContext, useContext } from "react";

export type Lang = "en" | "ar";

export type Feature = {
  index: string;
  kicker: string;
  title: string;
  text: string;
  src: string;
  label: string;
  pan: number;
};

export type Copy = {
  lang: Lang;
  dir: "ltr" | "rtl";
  open: [string, string, string, string];
  logoSub: string;
  heroKicker: string;
  heroTitle: string;
  heroSrc: string;
  heroLabel: string;
  features: [Feature, Feature, Feature];
  biKicker: string;
  biTitle: string;
  biSub: string;
  aiKicker: string;
  aiLines: [string, string];
  aiText: string;
  aiQ: string;
  aiA: string;
  aiName: string;
  aiCite: string;
  aiSrc: string;
  aiLabel: string;
  anKicker: string;
  anTitle: string;
  anSrc: string;
  anLabel: string;
  closeTitle: string;
  closeTag: string;
};

export const EN: Copy = {
  lang: "en",
  dir: "ltr",
  open: ["Every policy.", "Every approval.", "Every signature.", "One system of record."],
  logoSub: "Enterprise Policy Management",
  heroKicker: "Introducing EPMS",
  heroTitle: "Your whole policy program. One view.",
  heroSrc: "screens/dashboard.png",
  heroLabel: "EPMS · Dashboard",
  features: [
    {
      index: "01",
      kicker: "Author",
      title: "Write with AI beside you.",
      text: "Templates, co-authoring and suggested clauses, mapped to controls as you write.",
      src: "screens/editor.png",
      label: "EPMS · Editor",
      pan: 0.25,
    },
    {
      index: "02",
      kicker: "Approve",
      title: "Decide in seconds.",
      text: "Clear change summaries, SLA tracking and decisions sealed to the version.",
      src: "screens/approval.png",
      label: "EPMS · Approval",
      pan: 0.1,
    },
    {
      index: "03",
      kicker: "Prove",
      title: "Show coverage, not promises.",
      text: "Map every clause to framework controls and close the gaps you can see.",
      src: "screens/coverage.png",
      label: "EPMS · Coverage",
      pan: 0,
    },
  ],
  biKicker: "Bilingual by design",
  biTitle: "Arabic and English. Equally native.",
  biSub: "العربية والإنجليزية، بنفس الإتقان",
  aiKicker: "AI policy assistant",
  aiLines: ["Ask anything.", "Get the clause."],
  aiText: "Answers come only from your published policies, with a citation every time.",
  aiQ: "How fast must I report a lost laptop?",
  aiA: "Report a lost or stolen device to the IT Service Desk within 2 hours.",
  aiName: "✦ POLICY ASSISTANT",
  aiCite: "POL-IT-0012 · v3.1 · §3.6",
  aiSrc: "screens/assistant.png",
  aiLabel: "EPMS · AI Assistant",
  anKicker: "Live analytics",
  anTitle: "See risk before auditors do.",
  anSrc: "screens/analytics.png",
  anLabel: "EPMS · Analytics",
  closeTitle: "Govern with confidence.",
  closeTag: "Arabic & English · Cloud, dedicated or on-premises",
};

export const AR: Copy = {
  lang: "ar",
  dir: "rtl",
  open: ["كلُّ سياسة.", "كلُّ اعتماد.", "كلُّ توقيع.", "في نظامٍ واحدٍ موثوق."],
  logoSub: "نظام إدارة السياسات المؤسسية",
  heroKicker: "نقدّم لكم EPMS",
  heroTitle: "برنامج السياسات كاملًا، في شاشة واحدة.",
  heroSrc: "screens/dashboard-ar.png",
  heroLabel: "EPMS · لوحة المؤشرات",
  features: [
    {
      index: "٠١",
      kicker: "التأليف",
      title: "اكتب والذكاء الاصطناعي بجانبك.",
      text: "قوالب وتأليف مشترك وبنود مقترحة، تُربط بالضوابط أثناء الكتابة.",
      src: "screens/editor-ar.png",
      label: "EPMS · المحرر",
      pan: 0.25,
    },
    {
      index: "٠٢",
      kicker: "الاعتماد",
      title: "قرارك في ثوانٍ.",
      text: "ملخص واضح للتغييرات، ومتابعة لمهلة الاعتماد، وقرار مختوم بالإصدار.",
      src: "screens/approval-ar.png",
      label: "EPMS · الاعتماد",
      pan: 0.1,
    },
    {
      index: "٠٣",
      kicker: "الإثبات",
      title: "أثبت التغطية، لا الوعود.",
      text: "اربط كل بند بضوابط الأطر التنظيمية، وأغلق الفجوات الظاهرة أمامك.",
      src: "screens/coverage-ar.png",
      label: "EPMS · التغطية",
      pan: 0,
    },
  ],
  biKicker: "ثنائي اللغة من الأساس",
  biTitle: "العربية والإنجليزية، بنفس الإتقان.",
  biSub: "Arabic and English. Equally native.",
  aiKicker: "المساعد الذكي للسياسات",
  aiLines: ["اسأل عن أي شيء.", "واحصل على البند."],
  aiText: "إجابات من سياساتكم المنشورة فقط، مع ذكر المصدر في كل مرة.",
  aiQ: "خلال كم يجب أن أبلغ عن فقدان حاسوبي المحمول؟",
  aiA: "يجب الإبلاغ عن الجهاز المفقود أو المسروق لمكتب خدمة التقنية خلال ساعتين.",
  aiName: "✦ مساعد السياسات",
  aiCite: "POL-IT-0012 · v3.1 · §3.6",
  aiSrc: "screens/assistant-ar.png",
  aiLabel: "EPMS · المساعد الذكي",
  anKicker: "تحليلات لحظية",
  anTitle: "اكتشف المخاطر قبل المدققين.",
  anSrc: "screens/analytics-ar.png",
  anLabel: "EPMS · التحليلات",
  closeTitle: "حوكمةٌ بثقة.",
  closeTag: "عربي وإنجليزي · سحابي أو مخصص أو داخل منشأتك",
};

export const CopyContext = createContext<Copy>(EN);
export const useCopy = () => useContext(CopyContext);

/** Length of the current scene in frames (useVideoConfig() inside a series returns the whole video's length). */
export const SceneLength = createContext<number>(150);
export const useSceneLength = () => useContext(SceneLength);
