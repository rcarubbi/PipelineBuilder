import { useEffect, useState } from 'react';
import { Alert } from '../components/ui/alert';
import { Button } from '../components/ui/button';
import { PageHeader } from '../components/PageHeader';
import { Loading } from '../components/Loading';
import { api } from '../pipeline/api';

export function RunnerSettingsPage() {
  const [settings, setSettings] = useState<{ regularCapacity: number; longRunningCapacity: number } | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  useEffect(() => { void api.workerSettings().then(setSettings).catch(error => setMessage(error instanceof Error ? error.message : 'Could not load runner settings.')); }, []);

  async function save() {
    if (!settings) return;
    setBusy(true);
    setMessage('');
    try { setSettings(await api.updateWorkerSettings(settings)); setMessage('Runner settings saved.'); }
    catch (error) { setMessage(error instanceof Error ? error.message : 'Could not save runner settings.'); }
    finally { setBusy(false); }
  }

  return <>
    <PageHeader page="Runner settings" />
    <main><div className="screen-heading"><h2>Runner settings</h2><p>Capacities update live; active runs are never interrupted.</p></div>
      {message && <Alert role="status">{message}</Alert>}
      {!settings ? <Loading label="Loading runner settings…" /> : <section className="settings-form">
        <label>Regular run capacity<input aria-label="Regular run capacity" type="number" min={1} max={64}
          value={settings.regularCapacity} onChange={event => setSettings({ ...settings, regularCapacity: Number(event.target.value) })} /></label>
        <label>Long-running capacity<input aria-label="Long-running capacity" type="number" min={1} max={64}
          value={settings.longRunningCapacity} onChange={event => setSettings({ ...settings, longRunningCapacity: Number(event.target.value) })} /></label>
        <Button disabled={busy || settings.regularCapacity < 1 || settings.regularCapacity > 64 ||
          settings.longRunningCapacity < 1 || settings.longRunningCapacity > 64} onClick={() => void save()}>
          {busy ? 'Saving…' : 'Save settings'}
        </Button>
      </section>}
    </main>
  </>;
}
