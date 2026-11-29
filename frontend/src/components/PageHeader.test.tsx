import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SessionProvider } from '../auth/SessionContext';
import { PageHeader } from './PageHeader';

beforeEach(() => localStorage.clear());

it('persists the selected theme and reflects it on the document root', async () => {
  localStorage.setItem('pipeline-builder-theme', 'light');
  render(
    <SessionProvider value={{ session: { authenticated: true, email: 'admin@example.test', roles: ['pipeline.admin'] }, signOut: vi.fn() }}>
      <PageHeader page="Accounts" />
    </SessionProvider>,
  );
  const toggle = screen.getByRole('button', { name: /switch to (light|dark) mode/i });
  await userEvent.setup().click(toggle);

  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(localStorage.getItem('pipeline-builder-theme')).toBe('dark');
});

it('shows audit-log navigation only to administrators', () => {
  render(
    <SessionProvider value={{ session: { authenticated: true, email: 'viewer@example.test', roles: ['pipeline.viewer'] }, signOut: vi.fn() }}>
      <PageHeader page="Pipelines" />
    </SessionProvider>,
  );

  expect(screen.queryByRole('link', { name: /Audit log/ })).not.toBeInTheDocument();
});
