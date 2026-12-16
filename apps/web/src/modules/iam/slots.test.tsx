import { describe, expect, it, vi } from 'vitest';
import { renderHook } from '@testing-library/react';
import { perm } from '@epms/permissions';

let allowed = true;
vi.mock('../../lib/session', () => ({ useSession: () => ({ can: () => allowed }) }));

describe('Users › user drawer sections (G-M08-6)', () => {
  it('lists registered sections in order and hides them without the permission', async () => {
    const { registerUserSection, useUserSections } = await import('./slots');
    const Noop = () => null;
    registerUserSection({ id: 'b', order: 20, permission: perm('config.org'), component: Noop });
    registerUserSection({ id: 'a', order: 10, component: Noop });
    expect(renderHook(() => useUserSections()).result.current.map((s) => s.id)).toEqual(['a', 'b']);
    allowed = false;
    expect(renderHook(() => useUserSections()).result.current.map((s) => s.id)).toEqual(['a']);
  });
});
