import { useEffect, useState } from 'react';
import { api } from '../pipeline/api';
import { IconButton } from '../components/Icon';
import { PageHeader } from '../components/PageHeader';
import { Loading } from '../components/Loading';
import { Alert } from '../components/ui/alert';
import { Badge } from '../components/ui/badge';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '../components/ui/table';
import { Card } from '../components/ui/card';
import { Toast, Toaster } from '../components/Toast';
import { Pagination } from '../components/Pagination';
import { formatDateTime } from '../lib/date';
import type { Run, RunHistory } from '../pipeline/types';

const pageSize = 25;

function RunResult({ run }: { run: Run }) {
  const succeeded = run.status === 'Succeeded';
  const failed = run.status === 'Failed' || run.status === 'Interrupted';
  const cancelled = run.status === 'Cancelled';
  const label = succeeded ? 'OK' : run.status === 'Failed' ? 'Failure' : run.status;
  const progress = run.status === 'Queued' ? 1 : run.status === 'Running' ? 2 : 3;
  return <Alert variant={failed ? 'destructive' : 'default'} className={`run-result ${succeeded ? 'run-ok' : failed ? 'run-failure' : 'run-pending'}`}>
    <div className={`run-route route-progress-${progress}${failed ? ' has-failed' : ''}${cancelled ? ' is-cancelled' : ''}`} aria-hidden="true">
      <i className="run-stop" /><i className="run-segment" /><i className="run-stop" /><i className="run-segment" /><i className="run-stop" />
    </div>
    <Badge className={failed ? 'run-failure-badge' : undefined} variant={succeeded ? 'secondary' : failed ? 'destructive' : 'outline'}>{label}</Badge>
    {succeeded ? <p>Read {run.rowsRead} records · written {run.rowsWritten} · filtered {run.rowsRead - run.rowsWritten - (run.rowsRejected ?? 0)} · rejected {run.rowsRejected ?? 0}.</p>
      : failed ? <p>{run.error || 'No failure reason was recorded.'}</p>
     : <p>{run.status === 'Queued' ? 'Waiting for execution.' : run.status === 'Running' ? 'Execution in progress.'
       : run.status === 'Stopped' ? 'Execution stopped gracefully.' : 'Execution was cancelled.'}</p>}
    {failed && run.blockId && <p>Block: <code>{run.blockId}</code></p>}
  </Alert>;
}

export function ExecutionLogsPage() {
  const pipelineId = new URLSearchParams(location.search).get('pipeline') ?? undefined;
  const [page, setPage] = useState(1);
  const [refresh, setRefresh] = useState(0);
  const [history, setHistory] = useState<RunHistory | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  useEffect(() => {
    let disposed = false;
    setLoading(true); setError('');
    api.history(page, pipelineId, pageSize).then(result => { if (!disposed) setHistory(result); })
      .catch(ex => { if (!disposed) setError(ex instanceof Error ? ex.message : 'Could not load execution history.'); })
      .finally(() => { if (!disposed) setLoading(false); });
    return () => { disposed = true; };
  }, [page, pageSize, refresh, pipelineId]);

  return <>
      <PageHeader page="Execution logs" />
      <main>
      <div className="screen-heading">
        <h2>Run history</h2>
        <p>{pipelineId ? <>Showing runs for <strong>{history?.pipelineName ?? 'pipeline'}</strong> (ID: <code>{pipelineId}</code>).</>
          : 'Review queued, running, completed, and failed pipeline runs.'}</p>
      </div>
      <Card className="page-toolbar" aria-label="History actions">
        <IconButton icon="refresh" label="Refresh history" loading={loading} disabled={loading} onClick={() => setRefresh(n => n + 1)} />
        <p className="muted">Results are saved on the server. Refresh to see updates to queued or running executions.</p>
      </Card>
      {loading && <Loading label="Loading execution history…" />}
      {error && <Toaster><Toast key={`error:${error}`} variant="destructive">{error}</Toast></Toaster>}
      {history && <>
        {history.runs.length === 0 ? <p role="status" className="empty-state">No executions on this page.</p> : <div className="history-table runs-table">
          <Table aria-label="Execution logs">
            <TableHeader><TableRow><TableHead scope="col">Run</TableHead><TableHead scope="col">Time</TableHead><TableHead scope="col">Result</TableHead></TableRow></TableHeader>
            <TableBody>{history.runs.map(run => <TableRow key={run.id}>
              <TableCell>{!pipelineId && <p><strong>{run.pipelineName ?? 'Pipeline'}</strong> <span className="muted">(<code>{run.pipelineId}</code>)</span></p>}
                <p><a className="run-detail-link" href={`/run/${encodeURIComponent(run.id)}`}>Open run details <span aria-hidden="true">→</span></a></p>
                <p>Revision {run.revision} · {run.environment}</p><p>Trigger: {run.trigger ?? 'Manual'}</p>
                <p>Triggered by: {run.triggeredBy ?? (run.trigger?.startsWith('Scheduled:') ? 'Scheduler' : 'Not recorded')}</p>
                <p className="muted">Run: <code>{run.id}</code></p></TableCell>
              <TableCell><p>Created: <time dateTime={run.createdAt}>{formatDateTime(run.createdAt)}</time></p>
                {run.startedAt && <p>Started: <time dateTime={run.startedAt}>{formatDateTime(run.startedAt)}</time></p>}
                {run.finishedAt && <p>Finished: <time dateTime={run.finishedAt}>{formatDateTime(run.finishedAt)}</time></p>}
              </TableCell>
              <TableCell><RunResult run={run} /></TableCell>
            </TableRow>)}</TableBody>
          </Table>
        </div>}
      </>}
      {history && <div className="history-pagination">
        <Pagination page={page} pageSize={pageSize} totalCount={history.totalCount}
          disabled={loading || !!error} onPageChange={setPage} />
      </div>}
    </main>
  </>;
}
