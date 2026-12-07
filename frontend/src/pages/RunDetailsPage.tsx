import { useEffect, useState } from 'react';
import { api } from '../pipeline/api';
import type { Run } from '../pipeline/types';
import { PageHeader } from '../components/PageHeader';
import { Loading } from '../components/Loading';
import { Alert } from '../components/ui/alert';
import { Button } from '../components/ui/button';
import { formatDateTime } from '../lib/date';
import type { Step } from '../pipeline/types';

const activeStatuses = new Set(['Queued', 'Running']);

export function RunDetailsPage({ runId }: { runId: string }) {
  const [run, setRun] = useState<Run | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [failedStep, setFailedStep] = useState('');
  const [pipelineName, setPipelineName] = useState('');
  const [outputs, setOutputs] = useState<{ fileName: string; size: number }[]>([]);
  const [retryId, setRetryId] = useState('');

  useEffect(() => {
    let disposed = false;
    let timer: number | undefined;
    const refresh = async () => {
      try {
        const result = await api.getRun(runId);
        if (disposed) return;
        setRun(result);
        setError('');
        setFailedStep('');
        setPipelineName(result.pipelineName ?? '');
        if (result.status !== 'Queued') {
          // Committed parts stay listed after a later failure or Stop; unfinished files are never registered.
          try { setOutputs((await api.outputFiles()).filter(file => file.runId === result.id).map(file => ({ fileName: file.fileName, size: file.size }))); }
          catch { setOutputs([]); }
        }
        if ((result.status === 'Failed' || result.status === 'Interrupted') && result.blockId) {
          try {
            const pipeline = await api.load(result.pipelineId);
            if (!disposed && pipeline.revision === result.revision) {
              const step = pipeline.document.definition.steps.find(item => item.id === result.blockId);
              if (step) setFailedStep(stepLabel(step));
            }
          } catch { /* Deleted pipelines and older revisions still retain their stable block ID. */ }
        }
        if (activeStatuses.has(result.status)) timer = window.setTimeout(refresh, 1000);
      } catch (ex) {
        if (!disposed) setError(ex instanceof Error ? ex.message : 'Could not load this execution.');
      }
    };
    void refresh();
    return () => { disposed = true; if (timer !== undefined) window.clearTimeout(timer); };
  }, [runId]);

  async function cancel() {
    setBusy(true);
    setError('');
    try {
      await api.cancel(runId);
      setRun(await api.getRun(runId));
    } catch (ex) {
      try { setRun(await api.getRun(runId)); } catch { /* Preserve the original cancellation conflict. */ }
      setError(ex instanceof Error ? ex.message : 'Could not cancel this queued run.');
    } finally {
      setBusy(false);
    }
  }

  async function stop() {
    setBusy(true);
    setError('');
    try {
      await api.stop(runId);
      setRun(await api.getRun(runId));
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : 'Could not stop this execution.');
    } finally {
      setBusy(false);
    }
  }

  async function retry() {
    setBusy(true);
    setError('');
    try {
      const nextRun = await api.retryRun(runId);
      setRetryId(nextRun.id);
    } catch (ex) {
      setError(ex instanceof Error ? ex.message : 'Could not retry this execution.');
    } finally {
      setBusy(false);
    }
  }

  return <>
    <PageHeader page="Execution" />
    <main>
      <div className="screen-heading"><h2>Execution</h2><p>Follow this attempt and inspect its final result.</p></div>
      {error && <Alert role="alert" variant="destructive">{error}</Alert>}
      {!run && !error && <Loading label="Loading execution…" />}
      {run && <>
        <section className={`run-detail-overview status-${run.status.toLowerCase()}`} aria-label="Run summary">
        <div className="run-detail-heading"><div><p className="eyebrow">Run attempt</p><h3>{pipelineName || 'Pipeline execution'}</h3><p><code>{run.id}</code></p></div>
          <span className="run-status" role="status">{run.status}</span></div>
        <dl className="run-details">
          <div><dt>Pipeline</dt><dd>{pipelineName || 'Pipeline'} <small><code>{run.pipelineId}</code></small></dd></div>
          <div><dt>Revision / environment</dt><dd>{run.revision} / {run.environment}</dd></div>
          <div><dt>Trigger</dt><dd>{run.trigger}{run.triggeredBy ? ` · ${run.triggeredBy}` : ''}</dd></div>
          <div><dt>Created</dt><dd><time dateTime={run.createdAt}>{formatDateTime(run.createdAt)}</time></dd></div>
          {run.startedAt && <div><dt>Started</dt><dd><time dateTime={run.startedAt}>{formatDateTime(run.startedAt)}</time></dd></div>}
          {run.finishedAt && <div><dt>Finished</dt><dd><time dateTime={run.finishedAt}>{formatDateTime(run.finishedAt)}</time></dd></div>}
          {run.status === 'Succeeded' && <div><dt>Records</dt><dd>Read {run.rowsRead} · written {run.rowsWritten} · filtered {run.rowsRead - run.rowsWritten - (run.rowsRejected ?? 0)} · rejected {run.rowsRejected ?? 0}</dd></div>}
        </dl>
        </section>
        {(run.status === 'Failed' || run.status === 'Interrupted') &&
          <Alert role="alert" variant="destructive">{run.error || 'No failure reason was recorded.'}{run.blockId &&
            <> <span>Failing step: {failedStep || <code>{run.blockId}</code>}</span></>}</Alert>}
        {run.status === 'Running' && run.error && <Alert role="status">Execution interruption requested: {run.error}</Alert>}
        {run.stepLogs && run.stepLogs.length > 0 && <section className="run-step-logs" aria-label="Step execution log">
          <h3>Step execution</h3>
          <ol>{run.stepLogs.map(step => <li key={step.stepId} className={`step-log status-${step.status.toLowerCase()}`}>
            <strong>{executionStepLabel(step.stepType)}</strong> <code>{step.stepId}</code> <span role="status">{step.status}</span>
            <p><time dateTime={step.startedAt}>{formatDateTime(step.startedAt)}</time>
              {step.finishedAt && <> · <time dateTime={step.finishedAt}>{formatDateTime(step.finishedAt)}</time></>}</p>
            {step.error && <p>{step.error}</p>}
          </li>)}</ol>
        </section>}
        {run.parentRunId && <p>Retry of <a href={`/run/${encodeURIComponent(run.parentRunId)}`}><code>{run.parentRunId}</code></a></p>}
        {(run.status === 'Failed' || run.status === 'Interrupted') &&
          <Button disabled={busy} onClick={() => void retry()}>{busy ? 'Queueing retry…' : 'Retry from beginning'}</Button>}
        {retryId && <p role="status">Retry queued: <a href={`/run/${encodeURIComponent(retryId)}`}><code>{retryId}</code></a></p>}
        {run.status === 'Queued' && <Button variant="destructive" disabled={busy} onClick={() => void cancel()}>{busy ? 'Cancelling…' : 'Cancel queued run'}</Button>}
        {run.status === 'Running' && <Button variant="destructive" disabled={busy || run.stopState === 'Requested' || !!run.error}
          onClick={() => void stop()}>{busy ? 'Stopping…' : run.stopState === 'Requested' ? 'Stop requested' : run.error ? 'Interruption requested' : 'Stop execution'}</Button>}
        {outputs.length > 0 && <section className="run-output-files" aria-label="Output files">
          <h3>Output files</h3>
          {outputs.map(file => <p key={file.fileName}><a href={`/api/v1/files/outputs/${run.id}/${encodeURIComponent(file.fileName)}`} download>{file.fileName}</a> · {formatBytes(file.size)}</p>)}
        </section>}
        <p><a href={`/logs?pipeline=${encodeURIComponent(run.pipelineId)}`}>Execution history</a></p>
      </>}
    </main>
  </>;
}

function formatBytes(bytes: number) {
  return bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function stepLabel(step: Step) {
  const labels: Record<Step['type'], string> = {
    read: 'Read', write: 'Write',
    csv: 'CSV input', parquetInput: 'Parquet input', excelInput: 'Excel input', apiInput: 'API input',
    postgresInput: 'PostgreSQL input', map: 'Map / convert', filter: 'Filter', validateRows: 'Validate rows',
    groupAggregate: 'Group & aggregate', lookup: 'Lookup', join: 'Join rows',
    parquet: 'Parquet output', csvOutput: 'CSV output', excelOutput: 'Excel output',
  };
  if (step.type === 'read' || step.type === 'write') {
    const provider = step.provider.providerType;
    const name = provider === 'postgres' ? 'PostgreSQL' : provider === 'api' ? 'API'
      : provider === 'rabbitmq' ? 'RabbitMQ' : provider[0].toUpperCase() + provider.slice(1);
    return `${name} ${step.type === 'read' ? 'input' : 'output'}`;
  }
  return labels[step.type];
}

function executionStepLabel(stepType: string) {
  const labels: Record<string, string> = {
    'Read (CSV)': 'Read CSV', 'Read (Excel)': 'Read Excel', 'Read (Parquet)': 'Read Parquet',
    'Read (API)': 'Read from API', 'Read (PostgreSQL)': 'Read from PostgreSQL', 'Read (RabbitMQ)': 'Read from RabbitMQ',
    'Write (RabbitMQ)': 'Write to RabbitMQ',
    'Write (CSV)': 'Write CSV', 'Write (Excel)': 'Write Excel', 'Write (Parquet)': 'Write Parquet',
    CsvStep: 'CSV input', ParquetInputStep: 'Parquet input', ExcelInputStep: 'Excel input', ApiInputStep: 'API input',
    PostgresInputStep: 'PostgreSQL input', MapStep: 'Map / convert', FilterStep: 'Filter', ValidateRowsStep: 'Validate rows',
    GroupAggregateStep: 'Group & aggregate', LookupStep: 'Lookup', ParquetStep: 'Parquet output',
    CsvOutputStep: 'CSV output', ExcelOutputStep: 'Excel output',
  };
  return labels[stepType] ?? stepType;
}
