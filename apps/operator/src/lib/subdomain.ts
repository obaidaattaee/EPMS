/** Client-side mirror of the server rule (M19 §5): lowercase [a-z0-9-]{3,30}, no leading/trailing hyphen, not reserved. The API decides. */
export const RESERVED_SUBDOMAINS = ['www', 'api', 'admin', 'operator', 'app', 'auth', 'mail', 'static', 'status'] as const;
export type SubdomainCheck = 'ok' | 'invalid' | 'reserved';

export function checkSubdomain(raw: string): SubdomainCheck {
  const s = raw.trim();
  if (!/^[a-z0-9-]{3,30}$/.test(s) || s.startsWith('-') || s.endsWith('-')) return 'invalid';
  return (RESERVED_SUBDOMAINS as readonly string[]).includes(s) ? 'reserved' : 'ok';
}

export const isEmail = (v: string) => /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(v.trim());
