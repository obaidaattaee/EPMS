import { describe, expect, it } from 'vitest';
import { brandingCss, DEFAULT_BRANDING, type PublicBranding } from './branding';

const base: PublicBranding = { logoUrl: null, primaryColor: DEFAULT_BRANDING.primaryColor, primaryColorDark: '#00ED64',
  fontLatin: DEFAULT_BRANDING.fontLatin, fontArabic: DEFAULT_BRANDING.fontArabic };

describe('tenant branding (ADM-06)', () => {
  it('leaves the design-kit defaults alone', () => {
    expect(brandingCss(base)).toBe('');
  });

  it('themes the brand tokens in light and dark from the contrast-checked pair', () => {
    const css = brandingCss({ ...base, primaryColor: '#1d4ed8', primaryColorDark: '#93c5fd' });
    expect(css).toContain(':root { --brand: #1D4ED8; --brand-ink: #1D4ED8;');
    expect(css).toContain('.dark { --brand: #93C5FD; --brand-ink: #93C5FD;');
    expect(css).not.toContain('--primary'); // the green CTA is never tenant-themed
  });

  it('applies allow-listed fonts for both scripts', () => {
    const css = brandingCss({ ...base, fontLatin: 'Inter', fontArabic: 'Tajawal' });
    expect(css).toContain("--font-sans: 'Inter', 'Tajawal',");
    expect(css).toContain("--font-arabic: 'Tajawal'");
    expect(css).not.toContain('.dark');
  });

  it('never writes unexpected text into the style sheet', () => {
    const css = brandingCss({ ...base, primaryColor: 'red; } body { display:none', primaryColorDark: '#000000',
      fontLatin: "x'; } * { color: red", fontArabic: 'Almarai' });
    expect(css).toBe('');
  });
});
