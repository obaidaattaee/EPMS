/** First-strong-character direction (AUT-01), the twin of TextDirection.Detect in Epms.Modules.Authoring. */
const RTL = /[\u0590-\u08FF\uFB1D-\uFDFF\uFE70-\uFEFF]/u;
const LETTER = /\p{L}/u;

export function detectDir(text: string | null | undefined): 'ltr' | 'rtl' {
  for (const ch of text ?? '') {
    if (RTL.test(ch)) return 'rtl';
    if (LETTER.test(ch)) return 'ltr';
  }
  return 'ltr';
}
