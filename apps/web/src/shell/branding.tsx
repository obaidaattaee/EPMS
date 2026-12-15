import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { useApiQuery } from '@epms/api-client';

/** `GET /adm/branding/public` (ADM-06): readable before sign-in, resolved from the tenant host. */
export interface PublicBranding {
  logoUrl: string | null;
  primaryColor: string;
  primaryColorDark: string;
  fontLatin: string;
  fontArabic: string;
  /** External-portal override (G-M09-2): shown to external users instead of the tenant logo / colour when set. */
  externalLogoUrl?: string | null;
  externalPrimaryColor?: string | null;
  externalPrimaryColorDark?: string | null;
}

/** The branding a viewer sees: external users get the portal logo and colour where the tenant set them (G-M09-2). */
export function brandingFor(b: PublicBranding, external: boolean): PublicBranding {
  if (!external) return b;
  const color = b.externalPrimaryColor && b.externalPrimaryColorDark ? { primaryColor: b.externalPrimaryColor, primaryColorDark: b.externalPrimaryColorDark } : {};
  return { ...b, ...color, logoUrl: b.externalLogoUrl ?? b.logoUrl };
}

/** The design-kit defaults (DESIGN.md); a tenant on these gets no overrides at all. */
export const DEFAULT_BRANDING = { primaryColor: '#00684A', fontLatin: 'Figtree', fontArabic: 'Almarai' } as const;

const HEX = /^#[0-9a-f]{6}$/i;
const FONT = /^[A-Za-z][A-Za-z ]{0,40}$/;
const STYLE_ID = 'epms-tenant-branding';
export const BRANDING_QUERY_KEY = ['branding-public'] as const;

/**
 * CSS custom properties for the tenant's colour and fonts. The colour drives the brand tokens (accents, links, active
 * states); the bright green CTA (`--primary`) is not tenant-themed (DESIGN.md: one green primary per view). The server
 * contrast-checks both colours; values are validated again here because they end up in a style sheet.
 */
export function brandingCss(b: PublicBranding): string {
  const rules: string[] = [];
  const root: string[] = [];
  const dark: string[] = [];
  const light = b.primaryColor?.toUpperCase();
  if (HEX.test(light ?? '') && light !== DEFAULT_BRANDING.primaryColor && HEX.test(b.primaryColorDark ?? '')) {
    root.push(`--brand: ${light}`, `--brand-ink: ${light}`, `--brand-hover: color-mix(in srgb, ${light} 85%, #000)`,
      `--brand-soft: color-mix(in srgb, ${light} 12%, #fff)`);
    const d = b.primaryColorDark.toUpperCase();
    dark.push(`--brand: ${d}`, `--brand-ink: ${d}`, `--brand-hover: color-mix(in srgb, ${d} 80%, #fff)`,
      `--brand-soft: color-mix(in srgb, ${d} 12%, transparent)`);
  }
  const latin = FONT.test(b.fontLatin ?? '') ? b.fontLatin : DEFAULT_BRANDING.fontLatin;
  const arabic = FONT.test(b.fontArabic ?? '') ? b.fontArabic : DEFAULT_BRANDING.fontArabic;
  if (latin !== DEFAULT_BRANDING.fontLatin || arabic !== DEFAULT_BRANDING.fontArabic) {
    root.push(`--font-sans: '${latin}', '${arabic}', 'Figtree', 'Almarai', -apple-system, 'Segoe UI', Roboto, sans-serif`,
      `--font-arabic: '${arabic}'`);
  }
  if (root.length) rules.push(`:root { ${root.join('; ')}; }`);
  if (dark.length) rules.push(`.dark { ${dark.join('; ')}; }`);
  return rules.join('\n');
}

function apply(css: string) {
  let el = document.getElementById(STYLE_ID) as HTMLStyleElement | null;
  if (!css) { el?.remove(); return; }
  if (!el) {
    el = document.createElement('style');
    el.id = STYLE_ID;
    document.head.appendChild(el); // after the app style sheet, so it wins at equal specificity
  }
  if (el.textContent !== css) el.textContent = css;
}

/**
 * Loads the tenant branding and applies it to the whole document. Call once per surface (shell, sign-in page). `external` switches
 * to the external-portal look (G-M09-2) for signed-in external users.
 */
export function useTenantBranding(external = false): PublicBranding | undefined {
  // The logo link is signed for 5 minutes; refetching after 4 keeps a fresh one for new <img> loads.
  const q = useApiQuery<PublicBranding>([...BRANDING_QUERY_KEY], '/adm/branding/public', { staleTime: 240_000, retry: false });
  const b = useMemo(() => (q.data ? brandingFor(q.data, external) : undefined), [q.data, external]);
  useEffect(() => { if (b) apply(brandingCss(b)); }, [b]);
  return b;
}

/** The tenant logo, or the given fallback when there is none or it fails to load. */
export function TenantLogo({ branding, className, fallback, alt }: { branding?: PublicBranding; className?: string; fallback: ReactNode; alt: string }) {
  const [broken, setBroken] = useState<string | null>(null);
  const url = branding?.logoUrl ?? null;
  if (!url || broken === url) return <>{fallback}</>;
  return <img src={url} alt={alt} className={className} onError={() => setBroken(url)} data-testid="tenant-logo" />;
}
