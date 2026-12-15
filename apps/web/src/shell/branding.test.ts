import { describe, expect, it } from 'vitest';
import { brandingCss, brandingFor, DEFAULT_BRANDING, type PublicBranding } from './branding';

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

describe('external-portal branding (G-M09-2)', () => {
  const tenant: PublicBranding = { ...base, logoUrl: '/tenant.png', externalLogoUrl: '/portal.png', externalPrimaryColor: '#7C3AED', externalPrimaryColorDark: '#C4B5FD' };

  it('gives external users the portal logo and colour, and everyone else the tenant look', () => {
    expect(brandingFor(tenant, false)).toBe(tenant);
    const ext = brandingFor(tenant, true);
    expect(ext.logoUrl).toBe('/portal.png');
    expect(brandingCss(ext)).toContain('--brand: #7C3AED');
  });

  it('falls back to the tenant logo and colour when no override is set', () => {
    const ext = brandingFor({ ...base, logoUrl: '/tenant.png' }, true);
    expect(ext.logoUrl).toBe('/tenant.png');
    expect(ext.primaryColor).toBe(DEFAULT_BRANDING.primaryColor);
  });
});
