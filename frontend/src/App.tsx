import { isProviderBlockType } from './pipeline/providers';
import { lazy, Suspense, useCallback, useEffect, useRef, useState, type CSSProperties, type KeyboardEvent, type PointerEvent, type RefObject } from 'react';
import type { EditorHandle } from './blockly/BlockEditor';
import { Icon, IconButton, IconLink } from './components/Icon';
import { PageHeader } from './components/PageHeader';
import { ConfirmDialog } from './components/ConfirmDialog';
import { Loading } from './components/Loading';
import { Input } from './components/ui/input';
import { Select } from './components/ui/select';
import { Button } from './components/ui/button';
import { Card } from './components/ui/card';
import { Tabs, TabsContent, TabsList, TabsTrigger } from './components/ui/tabs';
import { Toast, Toaster } from './components/Toast';
import { api } from './pipeline/api';
import { inferSchemas, type Analysis, type Definition, type Run, type SavedPipeline } from './pipeline/types';
import type { PipelineTemplate } from './pipeline/templates';
import { useDesignerLifecycle, type DesignerLeaveGuard } from './pipeline/useDesignerLifecycle';
import { discoverProvider } from './blockly/providerAuthoring';
import { compilePipelineDocument, readPipelineDraft, restoreDesignerWorkspace } from './pipeline/document';
import { PipelineSecretsPanel } from './components/PipelineSecretsPanel';
import { useSession } from './auth/SessionContext';

const BlockEditor = lazy(() => import('./blockly/BlockEditor').then(module => ({ default: module.BlockEditor })));
const BlockProperties = lazy(() => import('./components/BlockProperties').then(module => ({ default: module.BlockProperties })));
const JsonCode = lazy(() => import('./components/JsonCode').then(module => ({ default: module.JsonCode })));

export type DesignerProps = {
  pipelineId?: string;
  initialPipeline?: SavedPipeline;
  initialDraft?: PipelineTemplate | null;
  leaveGuard?: RefObject<DesignerLeaveGuard | null>;
};

export function App({ pipelineId, initialPipeline, initialDraft, leaveGuard }: DesignerProps) {
  const minimumPropertiesWidth = 260;
  const maximumPropertiesWidth = 520;
  const editor = useRef<EditorHandle>(null);
  const designer = useRef<HTMLDivElement>(null);
  const resizeStart = useRef<{ x: number; width: number } | null>(null);
  const [id] = useState(() => pipelineId ?? crypto.randomUUID());
  const [name, setName] = useState(initialPipeline?.document.name ?? initialDraft?.name ?? 'New pipeline');
  const [initialWorkspace, setInitialWorkspace] = useState<Record<string, unknown> | undefined>(() =>
    pipelineId && !initialPipeline || initialDraft ? undefined : { blocks: { languageVersion: 0, blocks: [] } });
  const [loading, setLoading] = useState(!!pipelineId && !initialPipeline);
  const [workspaceReady, setWorkspaceReady] = useState(false);
  const [loadFailed, setLoadFailed] = useState(false);
  const [environment, setEnvironment] = useState(Object.keys(initialPipeline?.document.environments ?? initialDraft?.environments ?? {})[0] ?? '');
  const [workspaceEnvironments, setWorkspaceEnvironments] = useState<Record<string, Record<string, string>>>(initialDraft?.environments ?? {});
  const [savedEnvironmentNames, setSavedEnvironmentNames] = useState(Object.keys(initialPipeline?.document.environments ?? {}));
  const pendingDemoSecrets = useRef(initialDraft?.demoSecrets ?? {});
  const [triggerSchedules, setTriggerSchedules] = useState<string[]>([]);
  const [sourcePipelines, setSourcePipelines] = useState<{ id: string; name: string; environments: string[] }[]>([]);
  const workspaceTools = useRef<typeof import('./blockly/workspace') | null>(null);
  const [definition, setDefinition] = useState<Definition | null>(null);
  const [designError, setDesignError] = useState('');
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [view, setView] = useState<'canvas' | 'json' | 'secrets'>('canvas');
  const { session } = useSession();
  const canManageSecrets = session.roles.includes('pipeline.operator') || session.roles.includes('pipeline.admin');
  const [propertiesOpen, setPropertiesOpen] = useState(true);
  const [propertiesWidth, setPropertiesWidth] = useState(340);
  const [resizingProperties, setResizingProperties] = useState(false);
  const [analysis, setAnalysis] = useState<Analysis | null>(null);
  const [run, setRun] = useState<Run | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');
  const [, setChangeNumber] = useState(0);
  const lifecycle = useDesignerLifecycle(workspaceReady && !loadFailed, leaveGuard);
  const { revision, dirty, restoreSaved, updateDraft } = lifecycle;
  const [deletingBlock, setDeletingBlock] = useState<string | null>(null);
  const [confirmation, setConfirmation] = useState<{ title: string; description: string; confirmLabel: string } | null>(null);
  const confirmationResolver = useRef<((confirmed: boolean) => void) | null>(null);
  const [runNotice, setRunNotice] = useState<string | null>(null);

  useEffect(() => {
    let disposed = false;
    void (async () => {
      try {
        const [tools, saved] = await Promise.all([
          import('./blockly/workspace'),
          initialPipeline ?? (pipelineId ? api.load(pipelineId) : undefined),
        ]);
        if (disposed) return;
        workspaceTools.current = tools;
        if (saved) {
          const { workspace } = restoreDesignerWorkspace(saved.document, tools);
          const { name, environments } = saved.document;
          setName(name);
          setEnvironment(Object.keys(environments)[0] ?? '');
          setWorkspaceEnvironments(environments);
          setSavedEnvironmentNames(Object.keys(environments));
          setInitialWorkspace(workspace);
          restoreSaved(saved.revision, { name, workspace, environments });
        } else if (initialDraft) {
          const environments = initialDraft.environments ?? {};
          pendingDemoSecrets.current = initialDraft.demoSecrets ?? {};
          setEnvironment(Object.keys(environments)[0] ?? '');
          setWorkspaceEnvironments(environments);
          setInitialWorkspace(tools.restoreEnvironmentBlocks(
            tools.definitionToWorkspace(initialDraft.definition), environments,
          ));
        } else setInitialWorkspace({ blocks: { languageVersion: 0, blocks: [] } });
        setWorkspaceReady(true);
      } catch (ex) {
        if (!disposed) {
          setError(ex instanceof Error ? ex.message : 'Could not load editor tools.');
          setLoadFailed(true);
        }
      } finally {
        if (!disposed) setLoading(false);
      }
    })();
    return () => { disposed = true; };
  }, [initialDraft, initialPipeline, pipelineId, restoreSaved]);
  useEffect(() => {
    let disposed = false;
    void (async () => {
      try {
        const [scheduleResult, firstPage] = await Promise.all([api.schedules(), api.pipelines(1)]);
        const pipelines = [...firstPage.pipelines];
        let page = 1;
        while (firstPage.hasMore && pipelines.length < firstPage.totalCount) {
          const nextPage = await api.pipelines(++page);
          pipelines.push(...nextPage.pipelines);
          if (!nextPage.hasMore) break;
        }
        if (disposed) return;
        const schedules = scheduleResult.schedules.map(schedule => schedule.alias);
        const sources = pipelines.map(pipeline => ({ id: pipeline.id, name: pipeline.name, environments: pipeline.environments }));
        setTriggerSchedules(schedules);
        setSourcePipelines(sources);
        const tools = await import('./blockly/workspace');
        if (disposed) return;
        const workspace = editor.current?.workspace();
        if (workspace) tools.setTriggerBlockOptions(workspace, schedules, sources, id);
      } catch {
        // Existing selections remain available as "Missing" values when the lookup fails.
      }
    })();
    return () => { disposed = true; };
  }, [id]);

  const refresh = useCallback(() => {
    setChangeNumber(n => n + 1);
    setAnalysis(null);
    try {
      const workspace = editor.current?.workspace();
      if (!workspace) return;
      const tools = workspaceTools.current;
      if (!tools) return;
      updateDraft(readPipelineDraft(name, workspace, environment, tools));
      const currentEnvironments = tools.compileEnvironments(workspace);
      setWorkspaceEnvironments(currentEnvironments);
      setDefinition(tools.compileWorkspace(workspace)); setDesignError('');
      tools.setTriggerBlockOptions(workspace, triggerSchedules, sourcePipelines, id,
         Object.keys(currentEnvironments));
    }
    catch (ex) { setDefinition(null); setDesignError((ex as Error).message); }
  }, [triggerSchedules, sourcePipelines, id, name, environment, updateDraft]);

  const environmentNames = Object.keys(workspaceEnvironments);
  const availableEnvironments = environmentNames;
  const environmentKey = environmentNames.join('\0');
  useEffect(() => {
    const names = environmentKey ? environmentKey.split('\0') : [];
    if (names.length && !names.includes(environment)) setEnvironment(names[0]);
    else if (!names.length && environment) setEnvironment('');
  }, [environmentKey, environment]);
  const selected = editor.current?.workspace().getBlockById(selectedId ?? '') ?? null;
  const schemas = definition ? (analysis?.schemas ?? inferSchemas(definition)) : [];
  const selectedSchema = schemas.find(s => s.blockId === selectedId) ?? (selected ? {
    input: workspaceTools.current?.schemaBefore(selected) ?? [],
    output: isProviderBlockType(selected.type) ? workspaceTools.current?.getBlockData(selected).schema ?? []
      : selected.type === 'pipeline_read' ? workspaceTools.current?.getBlockData(selected.getInputTargetBlock('PROVIDER') ?? selected).schema ?? []
      : selected.type === 'pipeline_map' ? (workspaceTools.current?.getBlockData(selected).mappings ?? []).map(m => m.target)
        : selected.type === 'pipeline_write' ? [] : workspaceTools.current?.schemaBefore(selected) ?? [],
  } : null);
  const active = run?.status === 'Queued' || run?.status === 'Running';
  const maximumAvailablePropertiesWidth = () => Math.max(minimumPropertiesWidth,
    Math.min(maximumPropertiesWidth, (designer.current?.clientWidth ?? 900) - 328));

  function resizeProperties(event: PointerEvent<HTMLDivElement>) {
    if (!resizeStart.current) return;
    const maximum = maximumAvailablePropertiesWidth();
    const width = resizeStart.current.width + resizeStart.current.x - event.clientX;
    setPropertiesWidth(Math.round(Math.max(minimumPropertiesWidth, Math.min(maximum, width))));
  }

  function handleResizeKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    const maximum = maximumAvailablePropertiesWidth();
    const next = event.key === 'ArrowLeft' ? propertiesWidth + 16
      : event.key === 'ArrowRight' ? propertiesWidth - 16
        : event.key === 'Home' ? minimumPropertiesWidth
          : event.key === 'End' ? maximum : null;
    if (next === null) return;
    event.preventDefault();
    setPropertiesWidth(Math.max(minimumPropertiesWidth, Math.min(maximum, next)));
  }

  async function perform(action: () => Promise<void>) {
    setBusy(true); setError(''); setMessage(''); setRunNotice(null);
    try { await action(); }
    catch (ex) { setError(ex instanceof Error ? ex.message : 'Operation failed.'); }
    finally { setBusy(false); }
  }

  function confirmInDialog(options: { title: string; description: string; confirmLabel: string }): Promise<boolean> {
    setConfirmation(options);
    return new Promise(resolve => { confirmationResolver.current = resolve; });
  }

  function settleConfirmation(confirmed: boolean) {
    const resolve = confirmationResolver.current;
    confirmationResolver.current = null;
    setConfirmation(null);
    resolve?.(confirmed);
  }

  async function save() {
    const workspace = editor.current!.workspace();
    const tools = workspaceTools.current!;
    const submitted = readPipelineDraft(name, workspace, environment, tools);
    const hasChanges = revision === 0 || lifecycle.hasChanges(submitted);
    let result = { id, revision };
    if (hasChanges) {
      const removedEnvironments = savedEnvironmentNames.filter(savedEnvironment =>
        !Object.prototype.hasOwnProperty.call(submitted.environments, savedEnvironment));
      if (removedEnvironments.length > 0 && !await confirmInDialog({
        title: 'Remove environments?',
        description: `Removing these environments will delete their managed secrets: ${removedEnvironments.join(', ')}. Continue?`,
        confirmLabel: 'Remove environments',
      })) return null;
      const saveLocation = location.href;
      updateDraft(submitted);
      const saved = await api.save(id, revision, compilePipelineDocument(submitted, workspace, tools));
      lifecycle.acknowledgeSave(saved.revision, submitted);
      setSavedEnvironmentNames(Object.keys(saved.document.environments));
      if (location.href === saveLocation) history.replaceState(history.state, '', `/designer?pipeline=${encodeURIComponent(id)}`);
      result = { id: saved.id, revision: saved.revision };
    }

    let configuredDemoSecrets = 0;
    for (const [secretEnvironment, secrets] of Object.entries(pendingDemoSecrets.current)) {
      if (!Object.hasOwn(submitted.environments, secretEnvironment)) continue;
      for (const [secretName, secretValue] of Object.entries(secrets)) {
        await api.setPipelineSecret(result.id, secretEnvironment, secretName, secretValue);
        configuredDemoSecrets++;
      }
    }
    pendingDemoSecrets.current = {};
    if (hasChanges) setMessage(`Saved revision ${result.revision}${configuredDemoSecrets ? ' with Compose demo secrets configured.' : '.'}`);
    else if (configuredDemoSecrets) setMessage('Compose demo secrets configured.');
    return result;
  }

  function currentDocument() {
    const workspace = editor.current!.workspace();
    const tools = workspaceTools.current!;
    return compilePipelineDocument(readPipelineDraft(name, workspace, environment, tools), workspace, tools);
  }

  async function validateEnvironment() {
    await api.validateEnvironment(currentDocument(), environment);
    setMessage(`Configuration is valid for “${environment}”. Input availability is checked when the run starts.`);
  }

  async function exportSaved() {
    if (dirty) throw new Error('Save changes before exporting.');
    const saved = await api.load(id);
    if (!await confirmInDialog({
      title: 'Export pipeline JSON?',
      description: 'This JSON export includes environment variable values and may contain secrets. Only share it with trusted people.',
      confirmLabel: 'Export JSON',
    })) return;
    const { downloadPipeline } = await import('./pipeline/exchange');
    setMessage(`Exported ${downloadPipeline(saved)}.`);
  }

  async function discover() {
    if (!selected) return;
    const message = await discoverProvider(selected, value =>
      workspaceTools.current!.resolveWorkspaceText(value, selected.workspace, workspaceEnvironments, environment),
      revision > 0 ? { pipelineId: id, environment } : undefined);
    if (!message) return;
    refresh();
    setMessage(message);
  }

  function moveSelected(direction: -1 | 1) {
    if (!selected || !['pipeline_map', 'pipeline_filter'].includes(selected.type)) return;
    const neighbor = direction === -1 ? selected.getPreviousBlock() : selected.getNextBlock();
    if (!neighbor || !['pipeline_map', 'pipeline_filter'].includes(neighbor.type)) return;
    const first = direction === -1 ? neighbor : selected;
    const second = direction === -1 ? selected : neighbor;
    const before = first.previousConnection!.targetConnection!;
    const after = second.nextConnection!.targetConnection;
    first.previousConnection!.disconnect(); second.previousConnection!.disconnect();
    if (after) second.nextConnection!.disconnect();
    before.connect(second.previousConnection!); second.nextConnection!.connect(first.previousConnection!);
    if (after) first.nextConnection!.connect(after);
    refresh();
  }

  function extendFilter(operator: 'and' | 'or' | 'not', nullCheck = false) {
    if (!selected || selected.type !== 'pipeline_filter') return;
    const workspace = editor.current!.workspace();
    const existing = selected.getInputTargetBlock('CRITERIA');
    if (!existing) return;
    existing.outputConnection!.disconnect();
    const parent = workspace.newBlock(operator === 'not' ? 'predicate_not' : 'predicate_logic');
    if (operator !== 'not') parent.setFieldValue(operator, 'OP');
    parent.getInput(operator === 'not' ? 'VALUE' : 'LEFT')!.connection!.connect(existing.outputConnection!);
    if (operator !== 'not') {
      const right = workspace.newBlock(nullCheck ? 'predicate_null' : 'predicate_compare');
      right.initSvg(); right.render();
      parent.getInput('RIGHT')!.connection!.connect(right.outputConnection!);
    }
    parent.initSvg(); parent.render();
    selected.getInput('CRITERIA')!.connection!.connect(parent.outputConnection!);
    refresh();
  }

  const runId = run?.id;
  useEffect(() => {
    if (!active || !runId) return;
    let disposed = false;
    const timer = window.setInterval(() => {
      api.getRun(runId).then(result => { if (!disposed) setRun(result); }).catch(ex => { if (!disposed) setError((ex as Error).message); });
    }, 1000);
    return () => { disposed = true; window.clearInterval(timer); };
  }, [runId, active]);

  if (loading || !workspaceReady || pipelineId && !initialWorkspace || loadFailed) return <>
    <PageHeader page="Designer" />
    <main><IconLink icon="list" label="Back to pipelines" href="/pipelines" />
      {loading ? <Loading label="Loading pipeline…" /> : error && <Toaster><Toast key={`load-error:${error}`} variant="destructive">{error}</Toast></Toaster>}
    </main>
  </>;

  return <>
    <PageHeader page="Designer" />
    <main className="designer-page">
      <div className="screen-heading"><h2>Designer</h2><p>Connect an input, optional map or filter steps, and one output.</p></div>
      <Card className="designer-toolbar" aria-label="Pipeline actions">
        <div className="designer-identity">
          <IconLink icon="list" label="Back to pipelines" href="/pipelines" />
          <label>Pipeline name<Input value={name} onChange={e => {
            setName(e.target.value);
            setChangeNumber(n => n + 1);
            const workspace = editor.current?.workspace();
            const tools = workspaceTools.current;
            updateDraft(workspace && tools ? readPipelineDraft(e.target.value, workspace, environment, tools) : null);
          }} /></label>
          <label>Environment<Select value={environment} disabled={!availableEnvironments.length} onChange={e => setEnvironment(e.target.value)}>
            {availableEnvironments.length ? availableEnvironments.map(env => <option key={env}>{env}</option>) : <option value="">No environments defined</option>}
          </Select></label>
          <span className="revision-state"><span className={`state-dot${dirty ? ' is-draft' : ''}`} />Revision {revision} · {dirty ? 'unsaved changes' : 'saved'}</span>
        </div>
        <div className="designer-actions" aria-label="Pipeline actions">
          <button className="action-button" disabled={busy || !definition} onClick={() => void perform(async () => { const result = await api.validate(workspaceTools.current!.compileWorkspace(editor.current!.workspace())); setAnalysis(result); setMessage(result.issues.length ? 'Fix the highlighted validation issues.' : 'Pipeline is valid.'); })}><Icon name="check" />Validate</button>
          <button className="action-button" disabled={busy || !definition} onClick={() => void perform(validateEnvironment)}><Icon name="check" />Check environment</button>
          <button className="action-button" disabled={busy || !definition} onClick={() => void perform(async () => { await save(); })}><Icon name="save" />Save</button>
          <button className="action-button" aria-label="Export pipeline as JSON" disabled={busy || revision === 0} onClick={() => void perform(exportSaved)}><Icon name="export" />Export JSON</button>
          <button className="action-button primary" disabled={busy || active || !definition} onClick={() => void perform(async () => {
            const saved = await save();
            if (!saved) return;
            await api.validateEnvironment(currentDocument(), environment);
            const started = await api.run(saved.id, saved.revision, environment);
            setRun(started); setMessage(''); setRunNotice(started.id);
          })}><Icon name="play" />Save &amp; run</button>
        </div>
      </Card>
      {(error || designError || message || runNotice) && <Toaster>
        {error && <Toast key={`error:${error}`} variant="destructive">{error}</Toast>}
        {designError && <Toast key={`design:${designError}`}>{designError}</Toast>}
        {message && <Toast key={`message:${message}`}>{message}</Toast>}
        {runNotice && <Toast key={`run:${runNotice}`}>Run {runNotice} queued. <a className="toast-link" href={`/run/${encodeURIComponent(runNotice)}`}>Track this execution</a> or <a className="toast-link" href={`/logs?pipeline=${encodeURIComponent(id)}`}>view history</a>.</Toast>}
      </Toaster>}
      <div ref={designer} className={`designer${propertiesOpen ? '' : ' properties-collapsed'}${view === 'secrets' ? ' view-secrets' : ''}${resizingProperties ? ' is-resizing' : ''}`}
        style={{ '--properties-width': `${propertiesWidth}px` } as CSSProperties}>
        <section className="workspace">
          <Tabs className="designer-tabs" value={view} onValueChange={value => setView(value as 'canvas' | 'json' | 'secrets')}>
            <div className="view-switch">
              <TabsList className="designer-view-tabs" aria-label="Designer view">
                <TabsTrigger className="designer-view-tab designer-view-tab-canvas" value="canvas" aria-label="Canvas"><Icon name="blocks" /></TabsTrigger>
                <TabsTrigger className="designer-view-tab designer-view-tab-json" value="json" aria-label="Pipeline JSON (read-only)"><Icon name="code" /></TabsTrigger>
                {canManageSecrets && <TabsTrigger className="designer-view-tab designer-view-tab-secrets" value="secrets">Secrets</TabsTrigger>}
              </TabsList>
              <span className="muted">{view === 'canvas' ? 'Canvas' : view === 'json' ? 'Pipeline JSON · read-only; contains environment values' : 'Environment-scoped credentials'}</span>
              <IconButton icon={propertiesOpen ? 'right' : 'left'} className="properties-toggle"
                label={propertiesOpen ? 'Collapse properties' : 'Expand properties'} aria-expanded={propertiesOpen}
                aria-controls="designer-properties" onClick={() => setPropertiesOpen(open => !open)} />
            </div>
          {/* The canvas stays mounted while hidden so Blockly keeps its state. */}
          <TabsContent value="canvas" forceMount id="designer-canvas" className="canvas-panel" role="tabpanel" aria-label="Canvas" hidden={view !== 'canvas'}>
            <Suspense fallback={null}>
            <BlockEditor ref={editor} initialWorkspace={initialWorkspace} onChange={refresh} onSelect={setSelectedId}
              scheduleAliases={triggerSchedules} sourcePipelines={sourcePipelines} currentPipelineId={id} environments={availableEnvironments}
              onReady={() => {
                  const workspace = editor.current?.workspace();
                   if (workspace && workspaceTools.current) lifecycle.normalizeSavedWorkspace(workspaceTools.current.saveWorkspace(workspace));
                  refresh();
                }}
                onRestoreError={message => setError(message)} />
            </Suspense>
          </TabsContent>
          <TabsContent value="json" forceMount id="designer-json" className="json-panel" role="tabpanel" aria-label="Pipeline JSON" hidden={view !== 'json'}>
            {view === 'json' && <Suspense fallback={<Loading label="Loading pipeline JSON…" />}>
              <pre className="json-view" tabIndex={0} aria-readonly="true"><code><JsonCode value={definition ? JSON.stringify({ ...definition, environments: workspaceEnvironments }, null, 2) : `Pipeline is incomplete: ${designError}`} /></code></pre>
            </Suspense>}
          </TabsContent>
          {canManageSecrets && <TabsContent value="secrets" id="designer-secrets" className="secrets-tab-panel" role="tabpanel" aria-label="Pipeline secrets">
            <PipelineSecretsPanel pipelineId={id} environment={environment} revision={revision} />
          </TabsContent>}
          </Tabs>
        </section>
        <div className="properties-resize-handle" role="separator" aria-label="Resize properties panel"
          aria-controls="designer-properties" aria-orientation="vertical" aria-valuemin={minimumPropertiesWidth}
          aria-valuemax={maximumAvailablePropertiesWidth()} aria-valuenow={propertiesWidth} aria-valuetext={`${propertiesWidth} pixels`}
          aria-hidden={!propertiesOpen} tabIndex={propertiesOpen ? 0 : -1}
          onPointerDown={event => {
            event.preventDefault();
            resizeStart.current = { x: event.clientX, width: propertiesWidth };
            if (event.currentTarget.setPointerCapture) event.currentTarget.setPointerCapture(event.pointerId);
            setResizingProperties(true);
          }}
          onPointerMove={resizeProperties}
          onPointerUp={() => { resizeStart.current = null; setResizingProperties(false); }}
          onPointerCancel={() => { resizeStart.current = null; setResizingProperties(false); }}
          onLostPointerCapture={() => { resizeStart.current = null; setResizingProperties(false); }}
          onKeyDown={handleResizeKeyDown} />
        <aside id="designer-properties" aria-label="Properties" aria-hidden={!propertiesOpen} inert={!propertiesOpen}>
          {selected ? <>
            <div className="properties-content">
              <Suspense fallback={<Loading label="Loading block properties…" />}>
                <BlockProperties key={selected.id} block={selected} inputSchema={selectedSchema?.input ?? []} pipelineId={id} onChange={refresh} onDiscover={() => void perform(discover)} />
              </Suspense>
            {selected.type === 'pipeline_filter' && <div className="actions">
              <IconButton icon="and" label="Add AND criterion" onClick={() => extendFilter('and')} /><IconButton icon="or" label="Add OR criterion" onClick={() => extendFilter('or')} />
              <IconButton icon="not" label="Negate criteria" onClick={() => extendFilter('not')} /><IconButton icon="null" label="Add AND null check" onClick={() => extendFilter('and', true)} />
            </div>}
            {['pipeline_map', 'pipeline_filter'].includes(selected.type) && <div className="actions">
              <IconButton icon="up" label="Move step up" onClick={() => moveSelected(-1)} /><IconButton icon="down" label="Move step down" onClick={() => moveSelected(1)} />
              <IconButton icon="trash" label="Remove step" onClick={() => setDeletingBlock(selected.id)} />
            </div>}
            </div>
            {selectedSchema && <section className="inferred-schemas" aria-label="Inferred schemas"><h2>Inferred schemas</h2>{(['input', 'output'] as const).map(side => <div key={side}>
              <h3>{side}</h3><ul>{selectedSchema[side].map(c => <li key={c.name}><code>{c.name}</code>: {c.type}{c.nullable ? ' (nullable)' : ''}</li>)}</ul>
              {selectedSchema[side].length === 0 && <p className="muted">None</p>}
            </div>)}</section>}
          </> : <p>Select a block to edit its properties and inspect its schema.</p>}
        </aside>
      </div>
      {analysis && analysis.issues.length > 0 && <section aria-label="Validation issues"><h2>Validation issues</h2><ul>{analysis.issues.map((issue, index) => <li key={index}><Button variant="ghost" onClick={() => { const block = editor.current!.workspace().getBlockById(issue.blockId); block?.select(); setSelectedId(issue.blockId); }}>{issue.message}</Button></li>)}</ul></section>}
      <ConfirmDialog open={lifecycle.leaveRequested} title="Leave designer?" description="Your unsaved changes will be lost." confirmLabel="Leave without saving" onCancel={lifecycle.stay} onConfirm={lifecycle.discard} />
      <ConfirmDialog open={!!deletingBlock} title="Remove step?" description="This step will be removed from the pipeline." confirmLabel="Remove step" onCancel={() => setDeletingBlock(null)} onConfirm={() => { if (!deletingBlock) return; editor.current?.workspace().getBlockById(deletingBlock)?.dispose(true); setDeletingBlock(null); setSelectedId(null); refresh(); }} />
      <ConfirmDialog open={confirmation !== null} title={confirmation?.title ?? ''} description={confirmation?.description ?? ''}
        confirmLabel={confirmation?.confirmLabel ?? ''} onCancel={() => settleConfirmation(false)} onConfirm={() => settleConfirmation(true)} />
    </main>
  </>;
}
