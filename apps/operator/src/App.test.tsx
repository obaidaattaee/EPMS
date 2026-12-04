import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { App } from './App';

test('operator shell shows the platform menu and switches pages', async () => {
  render(<App />);
  expect(screen.getByRole('navigation')).toHaveTextContent('Tenants');
  await userEvent.click(screen.getByRole('button', { name: 'Platform health' }));
  expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Platform health');
});
