import { describe, expect, it, vi } from 'vitest';
import { loginRedirectUrl, requestSignOut } from '../../lib/session';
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

  it('only reports signed out when the server ended the session (FS-M01-5)', async () => {
    const wait = vi.fn(async () => {});
    expect(await requestSignOut(async () => ({ logoutUrl: 'https://idp/logout' }), 3, wait)).toBe('https://idp/logout');
    expect(await requestSignOut(async () => undefined, 3, wait)).toBe('/login?signedOut=1');
    let calls = 0;
    const flaky = async () => { calls++; if (calls < 3) throw new Error('502'); return { logoutUrl: '/login?signedOut=1' }; };
    expect(await requestSignOut(flaky, 3, wait)).toBe('/login?signedOut=1');
    const down = vi.fn(async () => { throw new Error('API restarting'); });
    expect(await requestSignOut(down, 3, wait)).toBeNull();
    expect(down).toHaveBeenCalledTimes(3);
  });
});
