import { useEffect, useRef, useState, type ChangeEvent } from 'react';
import { Icon, IconButton, IconLink } from '../components/Icon';
import { PageHeader } from '../components/PageHeader';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Loading } from '../components/Loading';
import { api } from '../pipeline/api';
import { Pagination } from '../components/Pagination';
import { Select } from '../components/ui/select';
import { Badge } from '../components/ui/badge';
import { Toast, Toaster } from '../components/Toast';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '../components/ui/table';
import { Card } from '../components/ui/card';
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '../components/ui/dialog';
import { formatDateTime } from '../lib/date';
import type { PipelineList, PipelineSummary, PipelineTrigger, Schedule } from '../pipeline/types';
import { pipelineTemplates, type PipelineTemplate } from '../pipeline/templates';

const pipelinePageSize = 25;

export function PipelinesPage({ onOpenDesigner }: { onOpenDesigner?: (pipelineId?: string, template?: PipelineTemplate | null) => void } = {}) {
  const [page, setPage] = useState(1);
  const [refresh, setRefresh] = useState(0);
  const [list, setList] = useState<PipelineList | null>(null);
  const [schedules, setSchedules] = useState<Schedule[]>([]);
  const [triggerDocuments, setTriggerDocuments] = useState<Record<string, { triggers: PipelineTrigger[]; loaded: boolean }>>({});
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  const [deleting, setDeleting] = useState<PipelineSummary | null>(null);
  const [newPipelineOpen, setNewPipelineOpen] = useState(false);
  const [runNotice, setRunNotice] = useState<{ id: string; pipelineId: string } | null>(null);
  const [environments, setEnvironments] = useState<Record<string, string>>({});
  const importInput = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let disposed = false;
    setLoading(true); setError('');
    api.pipelines(page).then(result => {
      if (disposed) return;
      setList(result);
      setTriggerDocuments(Object.fromEntries(result.pipelines.map(pipeline => [pipeline.id, { triggers: [], loaded: false }])));
      void Promise.all(result.pipelines.map(async pipeline => {
        try {
          const saved = await api.load(pipeline.id);
          return [pipeline.id, { triggers: saved.document.triggers ?? [], loaded: true }] as const;
        } catch { return [pipeline.id, { triggers: [], loaded: true }] as const; }
      })).then(entries => { if (!disposed) setTriggerDocuments(Object.fromEntries(entries)); });
    })
      .catch(ex => { if (!disposed) setError(ex instanceof Error ? ex.message : 'Could not load pipelines.'); })
      .finally(() => { if (!disposed) setLoading(false); });
    // Schedules are supplementary: the pipeline list stays usable if they cannot be loaded.
    api.schedules().then(result => { if (!disposed) setSchedules(result.schedules); })
      .catch(ex => { if (!disposed) setError(ex instanceof Error ? `Schedules unavailable: ${ex.message}` : 'Schedules unavailable.'); });
    return () => { disposed = true; };
  }, [page, refresh]);

  useEffect(() => {
    const lastPage = Math.max(1, Math.ceil((list?.totalCount ?? 0) / pipelinePageSize));
    if (page > lastPage) setPage(lastPage);
  }, [list, page]);

  const triggerDetails = (trigger: PipelineTrigger) => {
    switch (trigger.type) {
      case 'schedule': {
        const schedule = schedules.find(item => item.alias === trigger.schedule);
        return <><strong>{trigger.schedule}</strong><span> · {trigger.environments.join(', ')}</span>
          {schedule && <small className="pipeline-trigger-meta">{schedule.isEnabled && schedule.nextRuns[0]
            ? <>Next: <time dateTime={schedule.nextRuns[0]}>{formatDateTime(schedule.nextRuns[0])}</time></>
            : !schedule.isEnabled ? 'Paused' : 'Enabled'}</small>}</>;
      }
      case 'file':
        return <><strong>{trigger.change === 'added' ? 'File added' : 'File updated'}</strong><span> · <code>{trigger.path}</code></span><small className="pipeline-trigger-meta">{trigger.environments.join(', ')}</small></>;
      case 'pipeline':
        return <><strong>Pipeline completes</strong><span> · {list?.pipelines.find(item => item.id === trigger.sourcePipelineId)?.name ?? trigger.sourcePipelineId}</span>
          <small className="pipeline-trigger-meta">{trigger.sourceEnvironment} → {trigger.result} · {trigger.environments.join(', ')}</small></>;
    }
  };
  const triggerLabel = (trigger: PipelineTrigger) =>
    trigger.type === 'schedule' ? 'Schedule' : trigger.type === 'file' ? 'File'
      : trigger.type === 'reactiveStart' ? 'Reactive Start' : trigger.type === 'reactiveStop' ? 'Reactive Stop' : 'Pipeline';
  const triggerDescription = (trigger: PipelineTrigger) => {
    switch (trigger.type) {
      case 'schedule': {
        const schedule = schedules.find(item => item.alias === trigger.schedule);
        return `Schedule ${trigger.schedule}; environments: ${trigger.environments.join(', ')}${schedule?.nextRuns[0] ? `; next: ${formatDateTime(schedule.nextRuns[0])}` : ''}`;
      }
      case 'file':
        return `File ${trigger.change}: ${trigger.path}; environments: ${trigger.environments.join(', ')}`;
      case 'pipeline':
        return `Pipeline ${list?.pipelines.find(item => item.id === trigger.sourcePipelineId)?.name ?? trigger.sourcePipelineId} completes in ${trigger.sourceEnvironment} with ${trigger.result}; target environments: ${trigger.environments.join(', ')}`;
      case 'reactiveStart':
        return `Reactive Start on ${trigger.provider.providerType === 'rabbitmq' ? `${trigger.provider.host}/${trigger.provider.queue}` : trigger.provider.providerType === 'kafka' ? trigger.provider.topic : trigger.provider.id}; environments: ${trigger.environments.join(', ')}`;
      case 'reactiveStop':
        return `Reactive Stop on ${trigger.provider.providerType === 'rabbitmq' ? `${trigger.provider.exchange}/${trigger.provider.routingKey}` : trigger.provider.providerType === 'kafka' ? trigger.provider.topic : trigger.provider.id}; environments: ${trigger.environments.join(', ')}`;
    }
  };
  const triggerGroups = (triggers: PipelineTrigger[]) =>
    (['schedule', 'file', 'pipeline', 'reactiveStart', 'reactiveStop'] as const)
      .map(type => ({ type, triggers: triggers.filter(trigger => trigger.type === type) }))
      .filter(group => group.triggers.length > 0);

  async function run(pipeline: PipelineSummary) {
    setBusy(true); setError(''); setMessage(''); setRunNotice(null);
    try {
      const result = await api.run(pipeline.id, pipeline.revision, environments[pipeline.id] ?? pipeline.environments[0]);
      setRunNotice({ id: result.id, pipelineId: pipeline.id });
    } catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not start pipeline.'); }
    finally { setBusy(false); }
  }

  async function remove(pipeline: PipelineSummary) {
    setBusy(true); setError(''); setMessage('');
    try {
      await api.deletePipeline(pipeline.id, pipeline.revision);
      setMessage(`Deleted ${pipeline.name}.`);
      if (list?.pipelines.length === 1 && page > 1) setPage(n => n - 1);
      else setRefresh(n => n + 1);
    } catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not delete pipeline.'); }
    finally { setBusy(false); }
  }

  async function importFile(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file) return;
    setBusy(true); setError(''); setMessage('');
    try {
      if (file.size > 1024 * 1024) throw new Error('JSON files must be 1 MiB or smaller.');
      const { parseImport } = await import('../pipeline/exchange');
      const imported = await api.importPipeline(await parseImport(await file.text(), file.name));
      if (onOpenDesigner) onOpenDesigner(imported.id);
      else window.location.assign(`/designer?pipeline=${encodeURIComponent(imported.id)}`);
    } catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not import pipeline.'); }
    finally { setBusy(false); }
  }

  async function exportPipeline(id: string) {
    setBusy(true); setError(''); setMessage('');
    try {
      const saved = await api.load(id);
      const { downloadPipeline } = await import('../pipeline/exchange');
      setMessage(`Exported ${downloadPipeline(saved)}.`);
    } catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not export pipeline.'); }
    finally { setBusy(false); }
  }

  function createFrom(template: PipelineTemplate | null) {
    setNewPipelineOpen(false);
    if (onOpenDesigner) onOpenDesigner(undefined, template);
    else window.location.assign('/designer');
  }

  return <>
    <PageHeader page="Pipelines" />
    <main>
      <div className="screen-heading"><h2>Pipelines</h2><p>Build, validate, and run your data workflows.</p></div>
      <Card className="page-toolbar" aria-label="Pipeline list actions">
        <a className="new-pipeline-link" aria-label="Create new pipeline" href="/designer" onClick={event => {
          if (event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) { event.preventDefault(); setNewPipelineOpen(true); }
        }}><Icon name="add" />New pipeline</a>
        <button className="text-action" aria-label="Import pipeline from JSON" disabled={busy} onClick={() => importInput.current?.click()}><Icon name="import" />Import JSON</button>
        <input ref={importInput} type="file" accept=".json,application/json" hidden onChange={event => void importFile(event)} />
        <IconButton icon="refresh" label="Refresh pipelines" loading={loading} disabled={loading || busy} onClick={() => setRefresh(n => n + 1)} />
        {list && <span className="toolbar-note">{list.totalCount} {list.totalCount === 1 ? 'pipeline' : 'pipelines'}</span>}
      </Card>
      {(message || runNotice || error) && <Toaster>
        {message && <Toast key={`message:${message}`}>{message}</Toast>}
        {runNotice && <Toast key={`run:${runNotice.id}`}>Run {runNotice.id} queued. <a className="toast-link" href={`/run/${encodeURIComponent(runNotice.id)}`}>Track this execution</a> or <a className="toast-link" href={`/logs?pipeline=${encodeURIComponent(runNotice.pipelineId)}`}>view history</a>.</Toast>}
        {error && <Toast key={`error:${error}`} variant="destructive">{error}</Toast>}
      </Toaster>}
      {loading && <Loading label="Loading pipelines…" />}
      {list && <>
        {list.pipelines.length === 0 ? <p className="empty-state">No pipelines yet. Use New pipeline to create one or import a JSON file.</p> : <div className="history-table pipeline-table">
          <Table aria-label="Saved pipelines">
            <TableHeader><TableRow><TableHead scope="col">Pipeline</TableHead><TableHead scope="col">Revision</TableHead><TableHead scope="col">Environment</TableHead><TableHead scope="col">Triggers</TableHead><TableHead scope="col">Actions</TableHead></TableRow></TableHeader>
            <TableBody>{list.pipelines.map(pipeline => <TableRow key={pipeline.id}>
              <TableCell><div className="pipeline-name"><div className="pipeline-route" aria-hidden="true">
                <span className="route-stop" /><span className="route-segment" /><span className="route-stop route-transfer" /><span className="route-segment" /><span className="route-stop route-end" />
              </div><div><strong>{pipeline.name}</strong><p className="muted">Input <span aria-hidden="true">·</span> Transform <span aria-hidden="true">·</span> Output</p></div></div></TableCell>
              <TableCell>{pipeline.revision}</TableCell>
              <TableCell><Select aria-label={`Environment for ${pipeline.name}`} disabled={busy} value={environments[pipeline.id] ?? pipeline.environments[0] ?? ''}
                onChange={event => setEnvironments(previous => ({ ...previous, [pipeline.id]: event.target.value }))}>
                {pipeline.environments.map(environment => <option key={environment}>{environment}</option>)}
              </Select></TableCell>
              <TableCell><div className="pipeline-triggers">
                {triggerDocuments[pipeline.id]?.loaded ? (
                  triggerDocuments[pipeline.id].triggers.length === 0
                    ? <span className="muted">Manual only</span>
                    : triggerGroups(triggerDocuments[pipeline.id].triggers).map(group =>
                      <div className="pipeline-trigger-group" key={group.type}>
                        <Badge variant="outline" className={`trigger-badge trigger-badge-${group.type}`}>{triggerLabel(group.triggers[0])}</Badge>
                        <div className={`pipeline-trigger-details${group.triggers.length > 3 ? ' has-overflow' : ''}`}
                          title={group.triggers.length > 3 ? `Showing 3 of ${group.triggers.length} ${triggerLabel(group.triggers[0]).toLowerCase()} triggers. All:\n${group.triggers.map(triggerDescription).join('\n')}` : undefined}>
                          <div className="pipeline-trigger-details-content" aria-label={`${group.triggers.length} ${triggerLabel(group.triggers[0]).toLowerCase()} triggers`}>
                            {group.triggers.slice(0, 3).map(trigger =>
                              <div className="pipeline-trigger-detail" key={trigger.id}>
                                <div className="pipeline-trigger-detail-content">{triggerDetails(trigger)}</div>
                              </div>)}
                          </div>
                        </div>
                      </div>)
                ) : <span className="muted">Loading triggers…</span>}
              </div></TableCell>
              <TableCell><div className="actions">
                 <button className="row-run-action" aria-label={`Run ${pipeline.name}`} title={`Run ${pipeline.name}`}
                   disabled={busy || pipeline.environments.length === 0} onClick={() => void run(pipeline)}><Icon name="play" />Run</button>
                 <IconButton icon="export" label={`Export ${pipeline.name} as JSON`} disabled={busy} onClick={() => void exportPipeline(pipeline.id)} />
                  <IconLink icon="logs" label={`View logs for ${pipeline.name}`} href={`/logs?pipeline=${encodeURIComponent(pipeline.id)}`} />
                  <IconLink icon="folder" label={`View files for ${pipeline.name}`} href={`/files?pipeline=${encodeURIComponent(pipeline.id)}`} />
                  <IconLink icon="edit" label={`Open ${pipeline.name} in designer`} href={`/designer?pipeline=${encodeURIComponent(pipeline.id)}`} onClick={event => {
                  if (onOpenDesigner && event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) { event.preventDefault(); onOpenDesigner(pipeline.id); }
                }} />
                <IconButton icon="trash" label={`Delete ${pipeline.name}`} className="danger" disabled={busy} onClick={() => setDeleting(pipeline)} />
              </div></TableCell>
            </TableRow>)}</TableBody>
          </Table>
        </div>}
      </>}
      {list && <Pagination page={page} pageSize={pipelinePageSize} totalCount={list.totalCount}
        disabled={loading || busy || !!error} onPageChange={setPage} />}
      <ConfirmDialog open={!!deleting} title={`Delete ${deleting?.name}?`} description="Managed secrets will be deleted. Execution history and generated files stay, but retries may fail when they need those secrets." confirmLabel="Delete pipeline" onCancel={() => setDeleting(null)} onConfirm={() => { if (!deleting) return; const pipeline = deleting; setDeleting(null); void remove(pipeline); }} />
      <Dialog open={newPipelineOpen} onOpenChange={setNewPipelineOpen}>
        <DialogContent className="new-pipeline-dialog">
          <DialogHeader>
            <DialogTitle>Start a pipeline</DialogTitle>
            <DialogDescription>Begin with an empty canvas or choose an editable example. Templates open as drafts; nothing is saved until you choose Save.</DialogDescription>
          </DialogHeader>
          <div className="template-choices">
            <button type="button" className="template-choice template-choice-blank" onClick={() => createFrom(null)}>
              <span className="template-choice-icon" aria-hidden="true"><Icon name="add" /></span>
              <span><strong>Blank canvas</strong><small>Build a pipeline from scratch.</small></span>
            </button>
            {(['Files', 'Databases', 'APIs', 'Messaging'] as const).map(category =>
              pipelineTemplates.some(template => template.category === category) && <section className="template-category" key={category}>
                <h3>{category}</h3>
                {pipelineTemplates.filter(template => template.category === category).map(template =>
                  <button type="button" className="template-choice" key={template.id} onClick={() => createFrom(template)}>
                    <span className="template-choice-icon" aria-hidden="true"><Icon name={category === 'Databases' ? 'database'
                      : category === 'Files' ? 'table' : category === 'Messaging' ? 'blocks' : 'globe'} /></span>
                    <span><strong>{template.name}</strong><small>{template.description}</small><em>{template.source}</em></span>
                  </button>)}
              </section>)}
          </div>
        </DialogContent>
      </Dialog>
    </main>
  </>;
}
