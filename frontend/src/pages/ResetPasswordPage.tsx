import { useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import { FormCard } from '../components/FormCard';
import { Input } from '../components/ui/input';
import { ToastFeedback } from '../components/Toast';
import { ThemeToggle } from '../components/ThemeToggle';
import { validatePassword } from '../lib/form-validation';

export function ResetPasswordPage() {
  const query = new URLSearchParams(location.search);
  const email = query.get('email') ?? '';
  const token = query.get('token') ?? '';
  const [password, setPassword] = useState('');
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  function submit(event: FormEvent) {
    event.preventDefault(); setError('');
    if (!email || !token) { setError('This reset link is missing required information. Request a new link.'); return; }
    const validationError = validatePassword(password, 'New password');
    if (validationError) { setError(validationError); return; }
    setBusy(true);
    void api.resetPassword(email, token, password).then(() => setMessage('Password updated. You can sign in now.'))
      .catch(reason => setError(reason instanceof Error ? reason.message : 'Reset link is invalid or expired.'))
      .finally(() => setBusy(false));
  }
  return <main className="auth-page">
    <ThemeToggle className="public-theme-toggle" />
    <FormCard onSubmit={submit}>
      <h1>Choose a new password</h1>
      {message ? <p role="status">{message}</p> : <>
        <ToastFeedback error={error} />
        <label>New password<Input type="password" autoComplete="new-password" value={password} onChange={event => setPassword(event.target.value)} /></label>
        <button disabled={busy}>{busy ? 'Updating…' : 'Reset password'}</button>
      </>}
      <a href="/">Back to sign in</a>
    </FormCard>
  </main>;
}
