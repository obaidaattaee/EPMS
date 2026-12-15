import { describe, expect, it } from 'vitest';
import { TENANT_SLUG, baseHostname, tenantLoginUrl } from './LandingPage';

describe('organization landing page', () => {
  it('sends the visitor to the organization subdomain, keeping scheme and port', () => {
    expect(tenantLoginUrl('nour', 'localhost', { protocol: 'http:', port: '5173' })).toBe('http://nour.localhost:5173/login');
    expect(tenantLoginUrl('acme', 'epms.example.com', { protocol: 'https:', port: '' })).toBe('https://acme.epms.example.com/login');
  });

  it('finds the product domain behind a mistyped organization', () => {
    expect(baseHostname('localhost', false)).toBe('localhost');
    expect(baseHostname('nuor.localhost', true)).toBe('localhost');
    expect(baseHostname('nuor.epms.example.com', true)).toBe('epms.example.com');
  });

  it('accepts subdomain-shaped names only', () => {
    for (const ok of ['nour', 'test-b', 'a1']) expect(TENANT_SLUG.test(ok)).toBe(true);
    for (const bad of ['', '-nour', 'nour-', 'no ur', 'nour.evil.com', 'نور', 'x'.repeat(64)]) expect(TENANT_SLUG.test(bad)).toBe(false);
  });
});
