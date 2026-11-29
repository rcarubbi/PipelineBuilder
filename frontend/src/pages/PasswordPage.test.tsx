import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { api } from '../pipeline/api';
import { PasswordPage } from './PasswordPage';

vi.mock('../pipeline/api', () => ({ api: { changePassword: vi.fn() } }));

beforeEach(() => vi.mocked(api.changePassword).mockReset().mockResolvedValue({ changed: true }));

async function fillForm(currentPassword = 'Current-Password-123!', newPassword = 'New-Password-456!', confirmation = newPassword) {
  render(<PasswordPage />);
  const user = userEvent.setup();
  if (currentPassword) await user.type(screen.getByLabelText('Current password'), currentPassword);
  if (newPassword) await user.type(screen.getByLabelText('New password'), newPassword);
  if (confirmation) await user.type(screen.getByLabelText('Confirm new password'), confirmation);
  return user;
}

it('rejects mismatched new passwords without calling the API', async () => {
  const user = await fillForm('Current-Password-123!', 'New-Password-456!', 'Different-Password-789!');
  await user.click(screen.getByRole('button', { name: 'Update password' }));

  expect(screen.getByRole('alert')).toHaveTextContent('New passwords do not match.');
  expect(screen.getByRole('alert').closest('form')).toBeNull();
  expect(api.changePassword).not.toHaveBeenCalled();
});

it.each([
  ['an empty current password', '', 'New-Password-456!', 'New-Password-456!', 'Current password is required.'],
  ['an empty new password', 'Current-Password-123!', '', '', 'New password is required.'],
  ['a short new password', 'Current-Password-123!', 'short', 'short', 'New password must be at least 12 characters.'],
  ['an empty confirmation', 'Current-Password-123!', 'New-Password-456!', '', 'Password confirmation is required.'],
])('shows %s in a toast and skips the API', async (_, current, next, confirmation, message) => {
  const user = await fillForm(current, next, confirmation);
  expect(document.querySelector('form')).toHaveAttribute('novalidate');
  await user.click(screen.getByRole('button', { name: 'Update password' }));

  expect(await screen.findByRole('alert')).toHaveTextContent(message);
  expect(screen.getByRole('alert').closest('.toast-container')).toBeInTheDocument();
  expect(screen.getByRole('alert').closest('form')).toBeNull();
  expect(api.changePassword).not.toHaveBeenCalled();
});

it('changes password and clears secrets on success', async () => {
  const user = await fillForm();
  await user.click(screen.getByRole('button', { name: 'Update password' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Password updated.');
  expect(api.changePassword).toHaveBeenCalledWith('Current-Password-123!', 'New-Password-456!');
  expect(screen.getByLabelText('Current password')).toHaveValue('');
  expect(screen.getByLabelText('New password')).toHaveValue('');
  expect(screen.getByLabelText('Confirm new password')).toHaveValue('');
});
