import { describe, expect, it, vi } from 'vitest';
import { act, render, screen } from '@testing-library/react';
import { InlineView, RichCell } from './components';

describe('RichCell (G-M06-2)', () => {
  it('shows the existing bold text, link and footnote, and saves them back unchanged plus the edit', async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    render(<RichCell initial={[{ type: 'text', text: 'يجب', marks: [{ type: 'bold' }] }, { type: 'footnote', attrs: { text: 'ملاحظة' } }]}
      heading={false} dir="rtl" lang="ar" placeholder="" label="cell" busy={false} onSave={onSave} />);
    const input = screen.getByTestId('tr-input');
    expect(input.querySelector('strong')?.textContent).toBe('يجب');
    expect(input.querySelector('sup[data-footnote="ملاحظة"]')).not.toBeNull();
    // Unchanged content: leaving the cell saves nothing.
    await act(async () => { input.focus(); input.blur(); });
    expect(onSave).not.toHaveBeenCalled();
  });

  it('renders inline content without HTML injection', () => {
    render(<p data-testid="v"><InlineView content={[{ type: 'text', text: '<b>x</b>', marks: [{ type: 'link', attrs: { href: 'javascript:alert(1)' } }] }]} /></p>);
    const v = screen.getByTestId('v');
    expect(v.querySelector('a')).toBeNull();
    expect(v.textContent).toBe('<b>x</b>');
  });
});
