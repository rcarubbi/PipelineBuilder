import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { LoginPage } from './LoginPage';
import { api } from '../pipeline/api';

vi.mock('../pipeline/api', () => ({ api: { login: vi.fn() } }));

beforeEach(() => vi.mocked(api.login).mockReset());

it('submits credentials and returns the authenticated session', async () => {
  const onLogin = vi.fn();
  vi.mocked(api.login).mockResolvedValue({ authenticated: true, email: 'user@example.test', roles: ['pipeline.operator'] });
  render(<LoginPage onLogin={onLogin} />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'user@example.test');
  await user.type(screen.getByLabelText('Password'), 'correct horse battery staple');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));

  expect(api.login).toHaveBeenCalledWith('user@example.test', 'correct horse battery staple');
  expect(onLogin).toHaveBeenCalledWith({ authenticated: true, email: 'user@example.test', roles: ['pipeline.operator'] });
});

it('accepts localhost email addresses for sign-in', async () => {
  const onLogin = vi.fn();
  vi.mocked(api.login).mockResolvedValue({ authenticated: true, email: 'admin@localhost', roles: ['admin'] });
  render(<LoginPage onLogin={onLogin} />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'admin@localhost');
  await user.type(screen.getByLabelText('Password'), 'correct horse battery staple');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));

  expect(api.login).toHaveBeenCalledWith('admin@localhost', 'correct horse battery staple');
  expect(onLogin).toHaveBeenCalledWith({ authenticated: true, email: 'admin@localhost', roles: ['admin'] });
});

it('toggles and persists the theme on the public login page', async () => {
  localStorage.setItem('pipeline-builder-theme', 'light');
  render(<LoginPage onLogin={vi.fn()} />);

  await userEvent.setup().click(screen.getByRole('button', { name: 'Switch to dark mode' }));

  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(localStorage.getItem('pipeline-builder-theme')).toBe('dark');
});

it('shows the authentication error and stays signed out', async () => {
  const onLogin = vi.fn();
  vi.mocked(api.login).mockRejectedValueOnce(new Error('Request failed (401).'));
  render(<LoginPage onLogin={onLogin} />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Email'), 'wrong@example.test');
  await user.type(screen.getByLabelText('Password'), 'wrong-password');
  await user.click(screen.getByRole('button', { name: 'Sign in' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Request failed (401).');
  expect(onLogin).not.toHaveBeenCalled();
});

it.each([
  ['', 'correct horse battery staple', 'Email is required.'],
  ['not-an-email', 'correct horse battery staple', 'Enter a valid email address.'],
  ['user@example.test', '', 'Password is required.'],
])('shows invalid credentials as a toast before requesting sign-in', async (email, password, message) => {
  const onLogin = vi.fn();
  render(<LoginPage onLogin={onLogin} />);
  expect(document.querySelector('form')).toHaveAttribute('novalidate');
  const user = userEvent.setup();
  if (email) await user.type(screen.getByLabelText('Email'), email);
  if (password) await user.type(screen.getByLabelText('Password'), password);
  await user.click(screen.getByRole('button', { name: 'Sign in' }));

  expect(await screen.findByRole('alert')).toHaveTextContent(message);
  expect(api.login).not.toHaveBeenCalled();
  expect(onLogin).not.toHaveBeenCalled();
});
