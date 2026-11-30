import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { api } from '../pipeline/api';
import { RecoveryPage } from './RecoveryPage';
import { ResetPasswordPage } from './ResetPasswordPage';

vi.mock('../pipeline/api', () => ({
  api: { requestPasswordReset: vi.fn(), resetPassword: vi.fn() },
}));

beforeEach(() => {
  vi.mocked(api.requestPasswordReset).mockReset();
  vi.mocked(api.resetPassword).mockReset();
});

it('validates recovery email without browser-native validation or an API call', async () => {
  render(<RecoveryPage />);
  expect(document.querySelector('form')).toHaveAttribute('novalidate');
  await userEvent.setup().click(screen.getByRole('button', { name: 'Send reset link' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Email is required.');
  expect(screen.getByRole('alert').closest('.toast-container')).toBeInTheDocument();
  expect(api.requestPasswordReset).not.toHaveBeenCalled();
});

it('toggles and persists the theme on the recovery page', async () => {
  localStorage.setItem('pipeline-builder-theme', 'light');
  render(<RecoveryPage />);

  await userEvent.setup().click(screen.getByRole('button', { name: 'Switch to dark mode' }));

  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(localStorage.getItem('pipeline-builder-theme')).toBe('dark');
});

it('reports an incomplete reset link in a toast', async () => {
  window.history.replaceState({}, '', '/?page=reset');
  render(<ResetPasswordPage />);
  expect(document.querySelector('form')).toHaveAttribute('novalidate');
  await userEvent.setup().click(screen.getByRole('button', { name: 'Reset password' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('This reset link is missing required information.');
  expect(api.resetPassword).not.toHaveBeenCalled();
});

it('validates reset password length before calling the API', async () => {
  window.history.replaceState({}, '', '/?page=reset&email=user%40example.test&token=valid-token');
  render(<ResetPasswordPage />);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('New password'), 'short');
  await user.click(screen.getByRole('button', { name: 'Reset password' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('New password must be at least 12 characters.');
  expect(screen.getByRole('alert').closest('.toast-container')).toBeInTheDocument();
  expect(api.resetPassword).not.toHaveBeenCalled();
});
