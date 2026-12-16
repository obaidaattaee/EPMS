import { describe, expect, it } from 'vitest';
import { render } from '@testing-library/react';
import { ClauseRenderer, isolateLtrRuns } from './ClauseRenderer';

describe('bidi isolation in Arabic clauses (G-M04-7)', () => {
  it('wraps codes and numbers of Arabic text in <bdi>', () => {
    const { container } = render(<p>{isolateLtrRuns('تطبق السياسة POL-IT-0012 وفق ISO 27001 البند 3.4 على أجهزة MDM.')}</p>);
    expect([...container.querySelectorAll('bdi')].map((b) => b.textContent)).toEqual(['POL-IT-0012', 'ISO 27001', '3.4', 'MDM']);
    expect(container.textContent).toBe('تطبق السياسة POL-IT-0012 وفق ISO 27001 البند 3.4 على أجهزة MDM.');
  });

  it('leaves left-to-right text untouched', () => {
    expect(isolateLtrRuns('Apply POL-IT-0012 to all laptops.')).toBe('Apply POL-IT-0012 to all laptops.');
  });

  it('is used by the clause renderer', () => {
    const { container } = render(<ClauseRenderer rows={[{ key: 'k', number: '1.1', heading: false, text: 'يحفظ في 2026 الملف', lang: 'ar' }]} />);
    expect(container.querySelector('bdi')?.textContent).toBe('2026');
  });
});
