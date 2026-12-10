import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { api } from './pipeline/api';
import { Router } from './Router';

vi.mock('./pages/SchedulesPage', () => ({ SchedulesPage: () => <p>Schedules page</p> }));
vi.mock('./App', () => ({ App: ({ pipelineId }: { pipelineId?: string }) => <p>Designer {pipelineId ?? 'new'}</p> }));
vi.mock('./pages/PipelinesPage', async () => {
  const { PageHeader } = await import('./components/PageHeader');
  return { PipelinesPage: ({ onOpenDesigner }: { onOpenDesigner: (id: string) => void }) => <><PageHeader page="Pipelines" /><div><p>Pipeline list</p><button onClick={() => onOpenDesigner('pipeline-1')}>Open designer</button></div></> };
});
vi.mock('./pages/ExecutionLogsPage', () => ({ ExecutionLogsPage: () => <p>Run logs</p> }));
vi.mock('./pages/RunDetailsPage', () => ({ RunDetailsPage: ({ runId }: { runId: string }) => <p>Run details {runId}</p> }));
vi.mock('./pipeline/api', () => ({ api: {
  load: vi.fn(), session: vi.fn().mockResolvedValue({ authenticated: true, email: 'admin@example.test', roles: ['pipeline.admin'] }),
  logout: vi.fn().mockResolvedValue({ loggedOut: true }),
  users: vi.fn().mockResolvedValue({ users: [] }),
  createUser: vi.fn(),
  providerPluginFrontends: vi.fn().mockResolvedValue([]),
  requestPasswordReset: vi.fn().mockResolvedValue({ message: 'If the account exists, a password-reset email has been sent.' }),
  resetPassword: vi.fn().mockResolvedValue({ reset: true }),
  confirmEmail: vi.fn().mockResolvedValue({ confirmed: true }),
} }));

afterEach(() => {
  history.replaceState(null, '', '/');
  localStorage.removeItem('sidebar-collapsed');
});

it('opens the dedicated home page by default', async () => {
  history.replaceState(null, '', '/');
  render(<Router />);
  expect(await screen.findByRole('heading', { name: 'Home' })).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Pipelines' })).toHaveAttribute('href', '/pipelines');
});

it('requires sign-in before showing product pages', async () => {
  vi.mocked(api.session).mockResolvedValueOnce({ authenticated: false, email: null, roles: [] });
  render(<Router />);
  expect(await screen.findByRole('heading', { name: 'Build data pipelines you can see.' })).toBeInTheDocument();
  expect(screen.queryByText('Pipeline list')).not.toBeInTheDocument();
});

it('shows a styled retry screen when the session request fails', async () => {
  vi.mocked(api.session).mockRejectedValueOnce(new Error('The server could not complete this request (502). Try again.'));
  render(<Router />);

  const alert = await screen.findByRole('alert');
  expect(within(alert).getByRole('heading', { name: 'Unable to connect' })).toBeInTheDocument();
  expect(alert).toHaveTextContent('The server could not complete this request (502). Try again.');
  expect(within(alert).getByRole('button', { name: 'Retry' })).toBeInTheDocument();
  expect(within(alert).getByRole('link', { name: 'Pipeline Builder home' })).toHaveAttribute('href', '/');
  expect(screen.getByRole('button', { name: /Switch to .* mode/ })).toBeInTheDocument();
});

it('offers email recovery when the user forgot their password', async () => {
  history.replaceState(null, '', '/recovery');
  vi.mocked(api.session).mockResolvedValueOnce({ authenticated: false, email: null, roles: [] });
  render(<Router />);

  expect(await screen.findByRole('heading', { name: 'Recover access' })).toBeInTheDocument();
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'person@example.test');
  await user.click(screen.getByRole('button', { name: 'Send reset link' }));
  expect(await screen.findByRole('status')).toHaveTextContent('If the account exists');
  expect(api.requestPasswordReset).toHaveBeenCalledWith('person@example.test');
});

it('lets a signed-out user complete the reset from the emailed link', async () => {
  history.replaceState(null, '', '/reset?email=person%40example.test&token=one-time-token');
  vi.mocked(api.session).mockResolvedValueOnce({ authenticated: false, email: null, roles: [] });
  render(<Router />);

  expect(await screen.findByRole('heading', { name: 'Choose a new password' })).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Pipeline Builder' })).not.toBeInTheDocument();
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('New password'), 'Good-Password-123!');
  await user.click(screen.getByRole('button', { name: 'Reset password' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Password updated');
  expect(api.resetPassword).toHaveBeenCalledWith('person@example.test', 'one-time-token', 'Good-Password-123!');
});

it('lets a signed-out user activate an account from the emailed link', async () => {
  history.replaceState(null, '', '/activate?email=person%40example.test&token=activation-token');
  vi.mocked(api.session).mockResolvedValueOnce({ authenticated: false, email: null, roles: [] });
  render(<Router />);

  expect(await screen.findByRole('heading', { name: 'Activate your account' })).toBeInTheDocument();
  expect(await screen.findByRole('status')).toHaveTextContent('Account activated');
  expect(api.confirmEmail).toHaveBeenCalledWith('person@example.test', 'activation-token');
});

it('returns to sign-in after logging out', async () => {
  render(<Router />);
  await screen.findByText('admin@example.test');
  await userEvent.setup().click(screen.getByRole('button', { name: 'Sign out' }));
  expect(await screen.findByRole('heading', { name: 'Build data pipelines you can see.' })).toBeInTheDocument();
  expect(api.logout).toHaveBeenCalledOnce();
});

it('does not render account administration for non-admin users', async () => {
  history.replaceState(null, '', '/users');
  vi.mocked(api.session).mockResolvedValueOnce({
    authenticated: true, email: 'operator@example.test', roles: ['pipeline.operator'],
  });
  render(<Router />);

  expect(await screen.findByRole('alert')).toHaveTextContent('Administrator privileges are required');
  expect(screen.queryByRole('heading', { name: 'Accounts' })).not.toBeInTheDocument();
});

it('provides a home link from account administration', async () => {
  history.replaceState(null, '', '/users');
  render(<Router />);

  const home = await screen.findByRole('link', { name: 'Pipeline Builder home' });
  expect(home).toHaveAttribute('href', '/');
  expect(screen.getByRole('navigation', { name: 'Main navigation' })).toHaveTextContent('Accounts');
});

it('shows the email and account actions directly in the top bar', async () => {
  render(<Router />);
  const topbar = await screen.findByRole('banner');

  expect(topbar).toHaveTextContent('admin@example.test');
  expect(topbar.querySelector('details')).not.toBeInTheDocument();
  expect(within(topbar).getByRole('link', { name: 'Change password' })).toHaveAttribute('href', '/password');
  expect(within(topbar).getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
});

it('keeps the account menu in the top bar and allows collapsing navigation', async () => {
  render(<Router />);
  const user = userEvent.setup();
  const topbar = await screen.findByRole('banner');

  expect(topbar).toContainElement(screen.getByText('admin@example.test'));
  const toggle = screen.getByRole('button', { name: 'Collapse sidebar' });
  await user.click(toggle);

  expect(screen.getByRole('button', { name: 'Expand sidebar' })).toHaveAttribute('aria-expanded', 'false');
  expect(document.querySelector('.app-rail')).toHaveClass('is-collapsed');
  expect(localStorage.getItem('sidebar-collapsed')).toBe('true');
});

it('allows any authenticated role to open password settings', async () => {
  history.replaceState(null, '', '/password');
  vi.mocked(api.session).mockResolvedValueOnce({
    authenticated: true, email: 'viewer@example.test', roles: ['pipeline.viewer'],
  });
  render(<Router />);

  expect(await screen.findByRole('heading', { name: 'Change password' })).toBeInTheDocument();
});

it('keeps the list visible while loading a saved designer', async () => {
  history.replaceState(null, '', '/pipelines');
  let resolve!: (value: Awaited<ReturnType<typeof api.load>>) => void;
  vi.mocked(api.load).mockReturnValueOnce(new Promise(done => { resolve = done; }));
  render(<Router />);
  await userEvent.setup().click(await screen.findByRole('button', { name: 'Open designer' }));
  expect(screen.getByText('Pipeline list')).toBeInTheDocument();
  expect(screen.getByText('Loading designer…').closest('.loading-overlay')).toBeInTheDocument();
  expect(location.pathname).toBe('/pipelines');
  resolve({ id: 'pipeline-1', revision: 1, document: { name: 'Example', definition: { formatVersion: 1, steps: [] }, workspace: {}, environments: {} } });
  expect(await screen.findByText('Designer pipeline-1')).toBeInTheDocument();
  expect(location.pathname).toBe('/designer');
  expect(location.search).toBe('?pipeline=pipeline-1');
});

it('keeps the list visible when loading the designer fails', async () => {
  history.replaceState(null, '', '/pipelines');
  vi.mocked(api.load).mockRejectedValueOnce(new Error('Could not load pipeline.'));
  render(<Router />);
  await userEvent.setup().click(await screen.findByRole('button', { name: 'Open designer' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Could not load pipeline.');
  expect(screen.getByText('Pipeline list')).toBeInTheDocument();
  expect(location.pathname).toBe('/pipelines');
});

it('opens a new designer explicitly', async () => {
  history.replaceState(null, '', '/designer');
  render(<Router />);
  expect(await screen.findByText('Designer new')).toBeInTheDocument();
});

it('shows a custom not-found page for unknown paths', async () => {
  history.replaceState(null, '', '/unknown-route');
  render(<Router />);

  expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Return home' })).toHaveAttribute('href', '/');
  expect(screen.queryByRole('heading', { name: 'Home' })).not.toBeInTheDocument();
});

it('keeps existing pipeline bookmarks working', async () => {
  history.replaceState(null, '', '/designer?pipeline=pipeline-1');
  render(<Router />);
  expect(await screen.findByText('Designer pipeline-1')).toBeInTheDocument();
});

it('opens run details without a querystring selector', async () => {
  history.replaceState(null, '', '/run/run-1');
  render(<Router />);
  expect(await screen.findByText('Run details run-1')).toBeInTheDocument();
});

it('opens logs instead of the designer when a pipeline filter is present', async () => {
  history.replaceState(null, '', '/logs?pipeline=pipeline-1');
  render(<Router />);
  expect(await screen.findByText('Run logs')).toBeInTheDocument();
});

it('opens pathname routes directly', async () => {
  history.replaceState(null, '', '/schedules');
  render(<Router />);

  expect(await screen.findByText('Schedules page')).toBeInTheDocument();
});
