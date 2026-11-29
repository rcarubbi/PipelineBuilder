import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { api } from '../pipeline/api';
import { UsersPage } from './UsersPage';

vi.mock('../pipeline/api', () => ({ api: { users: vi.fn(), createUser: vi.fn(), deleteUser: vi.fn() } }));

beforeEach(() => {
  vi.mocked(api.users).mockReset().mockResolvedValue({ users: [] });
  vi.mocked(api.createUser).mockReset().mockResolvedValue({
    id: 'user-1', email: 'operator@example.test', roles: ['pipeline.operator'], lockoutEnd: null,
    emailConfirmed: false, activationEmailQueued: true,
  });
  vi.mocked(api.deleteUser).mockReset().mockResolvedValue({ deleted: true });
});

it('lists existing accounts', async () => {
  vi.mocked(api.users).mockResolvedValue({ users: [
    { id: 'user-1', email: 'operator@example.test', roles: ['pipeline.operator'], lockoutEnd: null, emailConfirmed: false },
  ] });
  render(<UsersPage />);

  expect(await screen.findByText('operator@example.test')).toBeInTheDocument();
  expect(screen.getByText('Pending activation')).toBeInTheDocument();
  expect(screen.getAllByText('Operator')).toHaveLength(2);
});

it('requires confirmation before deleting an account, then refreshes the list', async () => {
  vi.mocked(api.users).mockResolvedValue({ users: [
    { id: 'user-1', email: 'operator@example.test', roles: ['pipeline.operator'], lockoutEnd: null, emailConfirmed: true },
  ] });
  render(<UsersPage />);
  const user = userEvent.setup();
  await user.click(await screen.findByRole('button', { name: 'Delete account operator@example.test' }));
  expect(screen.getByRole('dialog')).toHaveTextContent('This action cannot be undone.');
  expect(api.deleteUser).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: /^Delete account$/ }));
  expect(api.deleteUser).toHaveBeenCalledWith('user-1');
  expect(await screen.findByRole('status')).toHaveTextContent('Deleted account operator@example.test.');
  expect(api.users).toHaveBeenCalledTimes(2);
});

it('creates an account with the selected role and refreshes the list', async () => {
  render(<UsersPage />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'operator@example.test');
  await user.type(screen.getByLabelText('Temporary password'), 'Correct-Horse-123!');
  await user.selectOptions(screen.getByLabelText('Role'), 'pipeline.operator');
  await user.click(screen.getByRole('button', { name: 'Create account' }));

  expect(api.createUser).toHaveBeenCalledWith('operator@example.test', 'Correct-Horse-123!', 'pipeline.operator');
  expect(await screen.findByRole('status')).toHaveTextContent('Created account for operator@example.test. Activation email queued for delivery.');
  expect(api.users).toHaveBeenCalledTimes(2);
});

it('shows account creation failures in the shared toast style', async () => {
  vi.mocked(api.createUser).mockImplementation(() => { throw 'duplicate'; });
  render(<UsersPage />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'operator@example.test');
  await user.type(screen.getByLabelText('Temporary password'), 'Correct-Horse-123!');
  await user.click(screen.getByRole('button', { name: 'Create account' }));

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('Could not create account.');
  expect(alert).toHaveClass('bg-destructive', 'text-destructive-foreground');
  expect(alert).not.toHaveClass('bg-destructive/10');
  expect(alert.closest('.toast-container')).toBeInTheDocument();
});

it('validates account details in the frontend and reports them in a toast', async () => {
  render(<UsersPage />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'not-an-email');
  await user.click(screen.getByRole('button', { name: 'Create account' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Enter a valid email address.');
  expect(screen.getByRole('alert').closest('.toast-container')).toBeInTheDocument();
  expect(api.createUser).not.toHaveBeenCalled();
});
