import { useEffect, useState, type FormEvent } from 'react';
import { api } from '../pipeline/api';
import type { PipelineSecret } from '../pipeline/types';
import { ConfirmDialog } from './ConfirmDialog';
import { Button } from './ui/button';
import { Input } from './ui/input';

export function PipelineSecretsPanel({ pipelineId, environment, revision }: {
  pipelineId: string; environment: string; revision: number;
}) {
  return <ScopedSecretsPanel key={JSON.stringify([pipelineId, environment])}
    pipelineId={pipelineId} environment={environment} revision={revision} />;
}

function ScopedSecretsPanel({ pipelineId, environment, revision }: {
  pipelineId: string; environment: string; revision: number;
}) {
  const [secrets, setSecrets] = useState<PipelineSecret[]>([]);
  const [secretName, setSecretName] = useState('');
  const [secretValue, setSecretValue] = useState('');
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [refreshVersion, setRefreshVersion] = useState(0);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [deleting, setDeleting] = useState<string | null>(null);

  useEffect(() => {
    if (revision === 0) {
      setSecrets([]);
      return;
    }
    let active = true;
    setSecrets([]);
    setLoading(true);
    setError('');
    api.pipelineSecrets(pipelineId, environment)
      .then(result => { if (active) setSecrets(result.secrets); })
      .catch(ex => { if (active) setError(ex instanceof Error ? ex.message : 'Could not load pipeline secrets.'); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [pipelineId, environment, revision, refreshVersion]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true); setError(''); setMessage('');
    try {
      await api.setPipelineSecret(pipelineId, environment, secretName, secretValue);
      setSecretValue('');
      setMessage(`Saved ${secretName} for ${environment}.`);
      setRefreshVersion(version => version + 1);
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : 'Could not save pipeline secret.');
    } finally { setBusy(false); }
  }

  async function remove(name: string) {
    setBusy(true); setError(''); setMessage('');
    try {
      await api.deletePipelineSecret(pipelineId, environment, name);
      setMessage(`Deleted ${name} from ${environment}.`);
      setRefreshVersion(version => version + 1);
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : 'Could not delete pipeline secret.');
    } finally { setBusy(false); }
  }

  return <section className="secrets-panel" aria-labelledby="pipeline-secrets-heading">
    <div className="secrets-heading">
      <div>
        <h2 id="pipeline-secrets-heading">Secrets for {environment}</h2>
        <p>Values are encrypted and cannot be viewed after saving. Use references such as <code>{'${secret.DB_PASSWORD}'}</code> in provider credential fields.</p>
      </div>
    </div>
    {revision === 0 ? <p className="secret-empty">Save this pipeline before managing its secrets.</p> : <>
      {error && <p className="secret-error" role="alert">{error}</p>}
      {message && <p className="secret-message" role="status">{message}</p>}
      <form className="secret-form" onSubmit={event => void save(event)}>
        <label htmlFor="pipeline-secret-name">Secret name
          <Input id="pipeline-secret-name" value={secretName} onChange={event => setSecretName(event.target.value)}
            required maxLength={128} pattern="[A-Za-z0-9_]+" autoComplete="off" placeholder="DB_PASSWORD"
            aria-describedby="pipeline-secret-name-hint" />
        </label>
        <small id="pipeline-secret-name-hint" className="muted">Letters, numbers, and underscores only.</small>
        <label htmlFor="pipeline-secret-value">Secret value
          <Input id="pipeline-secret-value" type="password" value={secretValue}
            onChange={event => setSecretValue(event.target.value)} required maxLength={4096} autoComplete="new-password" />
        </label>
        <Button type="submit" className="action-button primary" disabled={busy || loading}>
          {secrets.some(secret => secret.name === secretName && secret.configured) ? 'Replace value' : 'Save secret'}
        </Button>
      </form>
      {loading ? <p role="status">Loading secret names…</p> : error ? null : secrets.length === 0
        ? <p className="secret-empty">No secrets are configured or referenced in this environment. Add a name above, then reference it in a provider credential field.</p>
        : <ul className="secret-list" aria-label={`Pipeline secrets for ${environment}`}>
          {secrets.map(secret => <li key={secret.name}>
            <div className="secret-detail">
              <code>{secret.name}</code>
              <span className={`secret-status${secret.configured ? ' is-configured' : ' is-missing'}`}>{secret.configured ? 'Configured' : 'Not set'}</span>
              {secret.referencedBy.length > 0 && <small>Used by {secret.referencedBy.join(', ')}{secret.configured ? '. Remove references before deleting.' : '.'}</small>}
            </div>
            <div className="secret-actions">
              {secret.configured && <Button type="button" variant="outline" disabled={busy} onClick={() => {
                setSecretName(secret.name); setSecretValue(''); document.getElementById('pipeline-secret-value')?.focus();
              }}>Replace</Button>}
              {secret.configured && <Button type="button" variant="outline" disabled={busy || secret.referencedBy.length > 0}
                title={secret.referencedBy.length > 0 ? 'Remove references before deleting this secret.' : undefined}
                onClick={() => setDeleting(secret.name)}>Delete</Button>}
            </div>
          </li>)}
        </ul>}
    </>}
    <ConfirmDialog open={deleting !== null} title="Delete pipeline secret?"
      description={`Delete ${deleting ?? 'this secret'} from ${environment}? This cannot be undone.`}
      confirmLabel="Delete secret" onCancel={() => setDeleting(null)} onConfirm={() => {
        if (!deleting) return;
        const name = deleting;
        setDeleting(null);
        void remove(name);
      }} />
  </section>;
}
