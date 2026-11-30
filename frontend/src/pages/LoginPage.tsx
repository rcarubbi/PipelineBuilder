import { useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import { FormCard } from '../components/FormCard';
import { Input } from '../components/ui/input';
import { ToastFeedback } from '../components/Toast';
import { ThemeToggle } from '../components/ThemeToggle';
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

  return <main className="auth-page login-page">
    <ThemeToggle className="public-theme-toggle" />
    <div className="login-layout">
      <section className="login-story" aria-labelledby="login-headline">
        <a className="login-brand" href="/" aria-label="Pipeline Builder home"><span className="login-brand-mark" aria-hidden="true">P</span> Pipeline Builder</a>
        <div className="login-copy">
          <span className="login-eyebrow"><span aria-hidden="true" /> VISUAL DATA WORKFLOWS</span>
          <h1 id="login-headline">Build data pipelines <em>you can see.</em></h1>
          <p>Connect your sources, shape data with visual blocks, and know what happened on every run.</p>
        </div>
        <div className="pipeline-preview" aria-label="Example pipeline: PostgreSQL, Group and Aggregate, then CSV">
          <div className="pipeline-preview-heading"><span>EXAMPLE WORKFLOW</span><span className="pipeline-status"><i /> READY TO RUN</span></div>
          <div className="login-pipeline-route">
            <div className="pipeline-node source-node"><span className="pipeline-node-icon" aria-hidden="true">▤</span><span><small>SOURCE</small><strong>PostgreSQL</strong></span></div>
            <span className="pipeline-connector" aria-hidden="true"><i /></span>
            <div className="pipeline-node transform-node"><span className="pipeline-node-icon" aria-hidden="true">ƒ</span><span><small>TRANSFORM</small><strong>Group &amp; Aggregate</strong></span></div>
            <span className="pipeline-connector" aria-hidden="true"><i /></span>
            <div className="pipeline-node output-node"><span className="pipeline-node-icon" aria-hidden="true">⇩</span><span><small>OUTPUT</small><strong>CSV file</strong></span></div>
          </div>
          <div className="pipeline-preview-footer"><span>3 connected steps</span><span>Linear by design <b aria-hidden="true">↗</b></span></div>
        </div>
        <p className="login-proof"><span aria-hidden="true">✓</span> Design, validate, run, and track—in one place.</p>
      </section>
      <section className="login-access" aria-labelledby="login-title">
        <div className="login-access-heading">
          <span className="login-access-icon" aria-hidden="true">↗</span>
          <div><h2 id="login-title">Welcome back</h2><p>Sign in to your workspace</p></div>
        </div>
        <FormCard onSubmit={submit} className="login-form">
          <ToastFeedback error={error} />
          <label>Email<Input autoComplete="username" type="email" value={email} onChange={event => setEmail(event.target.value)} /></label>
          <label>Password<Input autoComplete="current-password" type="password" value={password} onChange={event => setPassword(event.target.value)} /></label>
          <button type="submit" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'} {!busy && <span aria-hidden="true">→</span>}</button>
          <a href="?page=recovery">Forgot password?</a>
        </FormCard>
        <p className="login-secure"><span aria-hidden="true">⌑</span> Secure access to your pipeline workspace</p>
      </section>
    </div>
    <footer className="login-footer"><span>Pipeline Builder</span><span>Connected, legible work.</span></footer>
  </main>;
}
