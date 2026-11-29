import { useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import { FormCard } from '../components/FormCard';
import { Input } from '../components/ui/input';
import { ToastFeedback } from '../components/Toast';
import { validateEmail, validateRequired } from '../lib/form-validation';

export function LoginPage({ onLogin }: { onLogin: (session: { authenticated: true; email: string; roles: string[] }) => void }) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  function submit(event: FormEvent) {
    event.preventDefault();
    setError('');
    const validationError = validateEmail(email) ?? validateRequired(password, 'Password');
    if (validationError) { setError(validationError); return; }
    setBusy(true);
    void Promise.resolve()
      .then(() => api.login(email.trim(), password))
      .then(onLogin)
      .catch(reason => setError(reason instanceof Error ? reason.message : 'Sign-in failed.'))
      .finally(() => setBusy(false));
  }

  return <main className="auth-page">
    <FormCard onSubmit={submit}>
      <h1>Pipeline Builder</h1>
      <p>Sign in to continue.</p>
      <ToastFeedback error={error} />
      <label>Email<Input autoComplete="username" type="email" value={email} onChange={event => setEmail(event.target.value)} /></label>
      <label>Password<Input autoComplete="current-password" type="password" value={password} onChange={event => setPassword(event.target.value)} /></label>
      <button type="submit" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
      <a href="?page=recovery">Forgot password?</a>
    </FormCard>
  </main>;
}
