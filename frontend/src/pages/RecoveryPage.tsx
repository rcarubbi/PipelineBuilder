import { useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import { FormCard } from '../components/FormCard';
import { Input } from '../components/ui/input';
import { ToastFeedback } from '../components/Toast';
import { ThemeToggle } from '../components/ThemeToggle';
import { validateEmail } from '../lib/form-validation';

export function RecoveryPage() {
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  function submit(event: FormEvent) {
    event.preventDefault(); setError('');
    const validationError = validateEmail(email);
    if (validationError) { setError(validationError); return; }
    setBusy(true);
    void api.requestPasswordReset(email.trim()).then(() => setSent(true))
      .catch(reason => setError(reason instanceof Error ? reason.message : 'Could not request password reset.'))
      .finally(() => setBusy(false));
  }
  return <main className="auth-page">
    <ThemeToggle className="public-theme-toggle" />
    <FormCard onSubmit={submit}>
    <h1>Recover access</h1>
    <p>Enter your account email. If it exists, we’ll send a one-time reset link.</p>
    {sent ? <p role="status">If the account exists, a password-reset email has been sent.</p> : <>
      <ToastFeedback error={error} />
      <label>Email<Input autoComplete="username" type="email" value={email} onChange={event => setEmail(event.target.value)} /></label>
      <button disabled={busy}>{busy ? 'Sending…' : 'Send reset link'}</button>
    </>}
    <a href="/">Back to sign in</a>
    </FormCard>
  </main>;
}
