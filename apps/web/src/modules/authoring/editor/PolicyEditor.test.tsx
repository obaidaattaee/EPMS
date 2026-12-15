import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { PolicyEditor } from './PolicyEditor';

const content = {
  type: 'doc', content: [{ type: 'section', attrs: { stableKey: 's1' }, content: [
    { type: 'heading', attrs: { level: 1 }, content: [{ type: 'text', text: 'Purpose' }] },
    { type: 'clause', attrs: { stableKey: 'k1' }, content: [{ type: 'text', text: 'One' }] },
  ] }],
};
const noop = () => {};

describe('editor toolbar slot (G-M04-9)', () => {
  it('shows controls other modules register at the end of the toolbar while editing', () => {
    render(<PolicyEditor content={content} collab={null} editable lang="en" typeName="Policy" user={{ id: 'u', name: 'U', color: '#000', initials: 'U' }}
      onReady={noop} onUpdate={noop} onAiDecision={noop} onComment={noop} onBlocked={noop} onSaveShortcut={noop}
      toolbarExtra={<button type="button" data-testid="ask-ai">Ask</button>} />);
    const bar = screen.getByTestId('editor-toolbar');
    expect(bar.querySelector('[data-testid="ask-ai"]')).not.toBeNull();
  });

  it('has no toolbar extras when the document is read-only', () => {
    render(<PolicyEditor content={content} collab={null} editable={false} lang="en" typeName="Policy" user={{ id: 'u', name: 'U', color: '#000', initials: 'U' }}
      onReady={noop} onUpdate={noop} onAiDecision={noop} onComment={noop} onBlocked={noop} onSaveShortcut={noop}
      toolbarExtra={<button type="button" data-testid="ask-ai">Ask</button>} />);
    expect(screen.queryByTestId('ask-ai')).toBeNull();
  });
});
