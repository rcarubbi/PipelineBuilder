import { Fragment, useEffect, useRef, useState, type ChangeEvent } from 'react';
import { Icon, IconButton, IconLink } from '../components/Icon';
import { PageHeader } from '../components/PageHeader';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Loading } from '../components/Loading';
import { api } from '../pipeline/api';
import { Pagination } from '../components/Pagination';
import { describe } from '../schedule/cron';
import { Select } from '../components/ui/select';
import { Badge } from '../components/ui/badge';
import { Toast, Toaster } from '../components/Toast';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '../components/ui/table';
import { Card } from '../components/ui/card';
import { Switch } from '../components/ui/switch';
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '../components/ui/dialog';
import { formatDateTime } from '../lib/date';
import type { PipelineList, PipelineSummary, Schedule } from '../pipeline/types';
import { pipelineTemplates, type PipelineTemplate } from '../pipeline/templates';

const sameEnvironments = (a: string[], b: string[]) => a.length === b.length && a.every(x => b.includes(x));
const pipelinePageSize = 25;

export function PipelinesPage({ onOpenDesigner }: { onOpenDesigner?: (pipelineId?: string, template?: PipelineTemplate | null) => void } = {}) {
  const [page, setPage] = useState(1);
  const [refresh, setRefresh] = useState(0);
  const [list, setList] = useState<PipelineList | null>(null);
  const [schedules, setSchedules] = useState<Schedule[]>([]);
  const [scheduling, setScheduling] = useState<{ pipelineId: string; alias: string; environments: string[] } | null>(null);
  const [expandedScheduleId, setExpandedScheduleId] = useState<string | null>(null);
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
    api.pipelines(page).then(result => { if (!disposed) setList(result); })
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

  const schedulesFor = (pipelineId: string) => schedules.map(schedule => ({
    schedule, environments: schedule.pipelines.filter(p => p.pipelineId === pipelineId).map(p => p.environment),
  })).filter(entry => entry.environments.length > 0);

  const attachedEnvironments = (alias: string, pipelineId: string) =>
    schedules.find(s => s.alias === alias)?.pipelines.filter(p => p.pipelineId === pipelineId).map(p => p.environment) ?? [];

  function selectSchedule(pipeline: PipelineSummary, alias: string) {
    const attached = attachedEnvironments(alias, pipeline.id);
    setScheduling({ pipelineId: pipeline.id, alias, environments: attached });
  }

  function startScheduling(pipeline: PipelineSummary) {
    if (expandedScheduleId === pipeline.id) { setExpandedScheduleId(null); return; }
    if (scheduling?.pipelineId !== pipeline.id) setScheduling({ pipelineId: pipeline.id, alias: '', environments: [] });
    setExpandedScheduleId(pipeline.id);
  }

  /** Applies the checked environments for the chosen schedule: adds new ones and removes unchecked ones. */
  async function saveScheduling(pipeline: PipelineSummary) {
    if (!scheduling) return;
    const attached = attachedEnvironments(scheduling.alias, pipeline.id);
    const added = scheduling.environments.filter(e => !attached.includes(e));
    const removed = attached.filter(e => !scheduling.environments.includes(e));
    setBusy(true); setError(''); setMessage('');
    try {
      for (const environment of added) await api.attachSchedule(scheduling.alias, pipeline.id, environment);
      for (const environment of removed) await api.detachSchedule(scheduling.alias, pipeline.id, environment);
      setMessage(scheduling.environments.length
        ? `${pipeline.name} runs on schedule ${scheduling.alias} in: ${scheduling.environments.join(', ')}.`
        : `${pipeline.name} removed from schedule ${scheduling.alias}.`);
      setScheduling(null); setExpandedScheduleId(null);
    } catch (ex) { setError(ex instanceof Error ? ex.message : 'Could not update the schedule.'); }
    finally { setBusy(false); setRefresh(n => n + 1); }
  }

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
      const imported = await api.importPipeline(parseImport(await file.text(), file.name));
      if (onOpenDesigner) onOpenDesigner(imported.id);
      else window.location.assign(`?page=designer&pipeline=${encodeURIComponent(imported.id)}`);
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
    else window.location.assign('?page=designer');
  }

  return <>
    <PageHeader page="Pipelines" />
    <main>
      <div className="screen-heading"><h2>Pipelines</h2><p>Build, validate, and run your data workflows.</p></div>
      <Card className="page-toolbar" aria-label="Pipeline list actions">
        <a className="new-pipeline-link" aria-label="Create new pipeline" href="?page=designer" onClick={event => {
          if (event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) { event.preventDefault(); setNewPipelineOpen(true); }
        }}><Icon name="add" />New pipeline</a>
        <button className="text-action" aria-label="Import pipeline from JSON" disabled={busy} onClick={() => importInput.current?.click()}><Icon name="import" />Import JSON</button>
        <input ref={importInput} type="file" accept=".json,application/json" hidden onChange={event => void importFile(event)} />
        <IconButton icon="refresh" label="Refresh pipelines" loading={loading} disabled={loading || busy} onClick={() => setRefresh(n => n + 1)} />
        {list && <span className="toolbar-note">{list.totalCount} {list.totalCount === 1 ? 'pipeline' : 'pipelines'}</span>}
      </Card>
      {(message || runNotice || error) && <Toaster>
        {message && <Toast key={`message:${message}`}>{message}</Toast>}
        {runNotice && <Toast key={`run:${runNotice.id}`}>Run {runNotice.id} queued. <a className="toast-link" href={`?page=run&run=${encodeURIComponent(runNotice.id)}`}>Track this execution</a> or <a className="toast-link" href={`?page=logs&pipeline=${encodeURIComponent(runNotice.pipelineId)}`}>view history</a>.</Toast>}
        {error && <Toast key={`error:${error}`} variant="destructive">{error}</Toast>}
      </Toaster>}
      {loading && <Loading label="Loading pipelines…" />}
      {list && <>
        {list.pipelines.length === 0 ? <p className="empty-state">No pipelines yet. Use New pipeline to create one or import a JSON file.</p> : <div className="history-table pipeline-table">
          <Table aria-label="Saved pipelines">
            <TableHeader><TableRow><TableHead scope="col">Pipeline</TableHead><TableHead scope="col">Revision</TableHead><TableHead scope="col">Environment</TableHead><TableHead scope="col">Schedules</TableHead><TableHead scope="col">Actions</TableHead></TableRow></TableHeader>
            <TableBody>{list.pipelines.map(pipeline => <Fragment key={pipeline.id}><TableRow>
              <TableCell><div className="pipeline-name"><div className="pipeline-route" aria-hidden="true">
                <span className="route-stop" /><span className="route-segment" /><span className="route-stop route-transfer" /><span className="route-segment" /><span className="route-stop route-end" />
              </div><div><strong>{pipeline.name}</strong><p className="muted">Input <span aria-hidden="true">·</span> Transform <span aria-hidden="true">·</span> Output</p></div></div></TableCell>
              <TableCell>{pipeline.revision}</TableCell>
              <TableCell><Select aria-label={`Environment for ${pipeline.name}`} disabled={busy} value={environments[pipeline.id] ?? pipeline.environments[0] ?? ''}
                onChange={event => setEnvironments(previous => ({ ...previous, [pipeline.id]: event.target.value }))}>
                {pipeline.environments.map(environment => <option key={environment}>{environment}</option>)}
              </Select></TableCell>
              <TableCell>{schedulesFor(pipeline.id).length === 0 ? <span className="muted">Manual only</span> : <ul className="compact">
                {schedulesFor(pipeline.id).map(({ schedule, environments: scheduled }) => <li key={schedule.id}>
                   <Badge variant="outline">{schedule.alias}</Badge> <span className="muted">({scheduled.join(', ')})</span>
                   <br /><span className="muted">{schedule.nextRuns[0] ? <>Next: <time dateTime={schedule.nextRuns[0]}>{formatDateTime(schedule.nextRuns[0])}</time></> : 'Paused'}</span>
                </li>)}</ul>}</TableCell>
              <TableCell><div className="actions">
                 <button className="row-run-action" aria-label={`Run ${pipeline.name}`} title={`Run ${pipeline.name}`}
                   disabled={busy || pipeline.environments.length === 0} onClick={() => void run(pipeline)}><Icon name="play" />Run</button>
                 <IconButton icon="clock" label={`Schedule ${pipeline.name}`} aria-expanded={expandedScheduleId === pipeline.id} disabled={busy}
                   onClick={() => startScheduling(pipeline)} />
                <IconButton icon="export" label={`Export ${pipeline.name} as JSON`} disabled={busy} onClick={() => void exportPipeline(pipeline.id)} />
                 <IconLink icon="logs" label={`View logs for ${pipeline.name}`} href={`?page=logs&pipeline=${pipeline.id}`} />
                 <IconLink icon="folder" label={`View files for ${pipeline.name}`} href={`?page=files&pipeline=${encodeURIComponent(pipeline.id)}`} />
                 <IconLink icon="edit" label={`Open ${pipeline.name} in designer`} href={`?page=designer&pipeline=${pipeline.id}`} onClick={event => {
                  if (onOpenDesigner && event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) { event.preventDefault(); onOpenDesigner(pipeline.id); }
                }} />
                <IconButton icon="trash" label={`Delete ${pipeline.name}`} className="danger" disabled={busy} onClick={() => setDeleting(pipeline)} />
              </div></TableCell>
            </TableRow>
            <TableRow className={`schedule-row${expandedScheduleId === pipeline.id ? ' is-open' : ''}`} aria-hidden={expandedScheduleId !== pipeline.id}>
              <TableCell colSpan={5}><div className="schedule-disclosure" inert={expandedScheduleId !== pipeline.id}>
                <div className="schedule-disclosure-content">
              {scheduling?.pipelineId === pipeline.id && (schedules.length === 0 ? <p>No schedules exist yet. <a href="?page=schedules">Create a schedule</a> first.</p> :
                <div className="actions schedule-controls" role="group" aria-label={`Add ${pipeline.name} to a schedule`}>
                  <label>Schedule<Select value={scheduling.alias} onChange={e => selectSchedule(pipeline, e.target.value)}>
                    <option value="">Select a schedule</option>
                    {schedules.map(schedule => <option key={schedule.id} value={schedule.alias}>{schedule.alias} — {describe(schedule.cronExpression)}</option>)}
                  </Select></label>
                  <fieldset className="environment-choices"><legend>Run in environments</legend>
                    {pipeline.environments.map(environment => <div key={environment} className="environment-switch">
                      <span role="presentation" onClick={() => scheduling.alias && setScheduling({
                        ...scheduling, environments: scheduling.environments.includes(environment) ? scheduling.environments.filter(x => x !== environment) : [...scheduling.environments, environment],
                      })}>{environment}</span>
                      <Switch aria-label={environment} disabled={!scheduling.alias || busy} checked={scheduling.environments.includes(environment)} onCheckedChange={checked => setScheduling({
                        ...scheduling, environments: checked ? [...scheduling.environments, environment] : scheduling.environments.filter(x => x !== environment),
                      })} />
                    </div>)}
                  </fieldset>
                  <IconButton icon="save" label={`Save ${pipeline.name} schedule environments`} className="primary"
                    disabled={busy || !scheduling.alias || sameEnvironments(scheduling.environments, attachedEnvironments(scheduling.alias, pipeline.id))}
                    onClick={() => void saveScheduling(pipeline)} />
                  <IconButton icon="cancel" label="Cancel scheduling" disabled={busy} onClick={() => { setExpandedScheduleId(null); setScheduling(null); }} />
                </div>)}
                </div>
              </div></TableCell>
            </TableRow>
            </Fragment>)}</TableBody>
          </Table>
        </div>}
      </>}
      {list && <Pagination page={page} pageSize={pipelinePageSize} totalCount={list.totalCount}
        disabled={loading || busy || !!error} onPageChange={setPage} />}
      <ConfirmDialog open={!!deleting} title={`Delete ${deleting?.name}?`} description="Execution history and generated files will be kept." confirmLabel="Delete pipeline" onCancel={() => setDeleting(null)} onConfirm={() => { if (!deleting) return; const pipeline = deleting; setDeleting(null); void remove(pipeline); }} />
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
            {pipelineTemplates.map(template => <button type="button" className="template-choice" key={template.id} onClick={() => createFrom(template)}>
              <span className="template-choice-icon" aria-hidden="true"><Icon name={template.source.startsWith('PostgreSQL') ? 'database' : template.source === 'Excel' ? 'table' : 'globe'} /></span>
              <span><strong>{template.name}</strong><small>{template.description}</small><em>{template.source}</em></span>
            </button>)}
          </div>
        </DialogContent>
      </Dialog>
    </main>
  </>;
}
