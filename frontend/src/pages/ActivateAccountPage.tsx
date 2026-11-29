import { useEffect, useState } from 'react';
import { api } from '../pipeline/api';
import { FormCard } from '../components/FormCard';
import { ToastFeedback } from '../components/Toast';

export function ActivateAccountPage() {
  const query = new URLSearchParams(location.search);
  const email = query.get('email') ?? '';
  const token = query.get('token') ?? '';
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  useEffect(() => {
    if (!email || !token) {
      setError('This activation link is missing required information. Ask your administrator to send another.');
      return;
    }
    let active = true;
    api.confirmEmail(email, token)
      .then(() => { if (active) setMessage('Account activated. You can sign in now.'); })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'This activation link is invalid or expired.'); });
    return () => { active = false; };
  }, [email, token]);

  return <main className="auth-page"><FormCard>
    <h1>Activate your account</h1>
    {message ? <p role="status">{message}</p> : error ? <ToastFeedback error={error} /> : <p>Confirming your email…</p>}
    <a href="/">Back to sign in</a>
  </FormCard></main>;
}
