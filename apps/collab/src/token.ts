import { createHmac, timingSafeEqual } from 'node:crypto';

/** The payload the API signs in ContentService.CollabTokenAsync. */
export interface CollabClaims {
  doc: string;
  tenant: string;
  variant: string;
  user: string;
  nameEn?: string | null;
  nameAr?: string | null;
  initials?: string | null;
  color?: string;
  exp: number;
}

const b64url = (b: Buffer) => b.toString('base64url');

/** Same format as CollabTokens on the API side: base64url(payload) "." base64url(HMAC-SHA256(payload part)). */
export function signToken(claims: CollabClaims, base64Secret: string): string {
  const body = b64url(Buffer.from(JSON.stringify(claims), 'utf8'));
  return `${body}.${b64url(createHmac('sha256', Buffer.from(base64Secret, 'base64')).update(body, 'ascii').digest())}`;
}

/** The claims when the signature is valid, the token is unexpired and it names this document; null otherwise. */
export function verifyToken(token: string, base64Secret: string, documentName: string, nowSeconds = Math.floor(Date.now() / 1000)): CollabClaims | null {
  const parts = token.split('.');
  if (parts.length !== 2 || !parts[0] || !parts[1]) return null;
  const expected = createHmac('sha256', Buffer.from(base64Secret, 'base64')).update(parts[0], 'ascii').digest();
  const given = Buffer.from(parts[1], 'base64url');
  if (given.length !== expected.length || !timingSafeEqual(given, expected)) return null;
  let claims: CollabClaims;
  try {
    claims = JSON.parse(Buffer.from(parts[0], 'base64url').toString('utf8')) as CollabClaims;
  } catch {
    return null;
  }
  if (typeof claims.exp !== 'number' || claims.exp < nowSeconds) return null;
  if (claims.doc !== documentName || `${claims.tenant}:${claims.variant}` !== documentName) return null;
  return claims;
}
