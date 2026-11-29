import { useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import { PageHeader } from '../components/PageHeader';
import { FormCard } from '../components/FormCard';
import { Input } from '../components/ui/input';
import { ToastFeedback } from '../components/Toast';
import { validatePassword, validateRequired } from '../lib/form-validation';

export function PasswordPage() {
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);

  function submit(event: FormEvent) {
    event.preventDefault();
    setError('');
    setNotice('');
    const validationError = validateRequired(currentPassword, 'Current password')
      ?? validatePassword(newPassword, 'New password')
      ?? validatePassword(confirmation, 'Password confirmation')
      ?? (newPassword === confirmation ? null : 'New passwords do not match.');
    if (validationError) { setError(validationError); return; }

    setBusy(true);
    void Promise.resolve()
      .then(() => api.changePassword(currentPassword, newPassword))
      .then(() => {
        setCurrentPassword('');
        setNewPassword('');
        setConfirmation('');
        setNotice('Password updated.');
      })
      .catch(reason => setError(reason instanceof Error ? reason.message : 'Could not change password.'))
      .finally(() => setBusy(false));
  }

  return <>
    <PageHeader page="Change password" />
    <main className="password-page">
    <FormCard onSubmit={submit}>
      <h1>Change password</h1>
      <p>Enter your current password, then choose a new one.</p>
      <ToastFeedback error={error} notice={notice} />
      <label>Current password<Input autoComplete="current-password" type="password" value={currentPassword} onChange={event => setCurrentPassword(event.target.value)} /></label>
      <label>New password<Input autoComplete="new-password" type="password" value={newPassword} onChange={event => setNewPassword(event.target.value)} /></label>
      <label>Confirm new password<Input autoComplete="new-password" type="password" value={confirmation} onChange={event => setConfirmation(event.target.value)} /></label>
      <button type="submit" disabled={busy}>{busy ? 'Updating…' : 'Update password'}</button>
    </FormCard>
    </main>
  </>;
}
