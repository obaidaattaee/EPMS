import { describe, expect, it } from 'vitest';
import { loginRedirectUrl } from '../../lib/session';
import { bffLoginUrl } from './pages/LoginPage';

describe('sign-in redirects', () => {
  it('keeps the requested page and explains a session end', () => {
    expect(loginRedirectUrl('session_expired', '/users?q=a')).toBe('/login?error=session_expired&returnUrl=%2Fusers%3Fq%3Da');
    expect(loginRedirectUrl('unauthenticated', '/')).toBe('/login');
    expect(loginRedirectUrl(undefined, '/login?x=1')).toBe('/login');
  });

  it('only forwards same-origin relative return URLs to the BFF', () => {
    expect(bffLoginUrl({ returnUrl: '/roles', idp: 'okta-test' })).toBe('/bff/login?returnUrl=%2Froles&idp=okta-test');
    expect(bffLoginUrl({ returnUrl: '//evil.example/x' })).toBe('/bff/login');
    expect(bffLoginUrl({ loginHint: 'a@b.example', lang: 'ar' })).toBe('/bff/login?loginHint=a%40b.example&lang=ar');
    expect(bffLoginUrl({ returnUrl: 'https://evil.example' })).toBe('/bff/login');
    expect(bffLoginUrl({ loginHint: 'a@b.example' })).toBe('/bff/login?loginHint=a%40b.example');
  });
});
