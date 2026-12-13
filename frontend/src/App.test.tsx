import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import * as Blockly from 'blockly/core';
import { App } from './App';
import { Router } from './Router';
import { api } from './pipeline/api';
import { compileWorkspace, definitionToWorkspace, seedWorkspace } from './blockly/workspace';
import { pipelineTemplates } from './pipeline/templates';
import { parseImport } from './pipeline/exchange';
import type { Run, SavedPipeline } from './pipeline/types';
import { SessionProvider } from './auth/SessionContext';

vi.mock('./pipeline/api', () => ({ api: {
  load: vi.fn(), save: vi.fn(), run: vi.fn(), getRun: vi.fn(), validateEnvironment: vi.fn(),
  pipelineSecrets: vi.fn(), setPipelineSecret: vi.fn(), deletePipelineSecret: vi.fn(),
  session: vi.fn(), pipelines: vi.fn(), schedules: vi.fn(), discover: vi.fn(), inputFiles: vi.fn(), providerPluginFrontends: vi.fn(),
} }));
vi.mock('./blockly/BlockEditor', async () => {
  const { forwardRef, useEffect, useImperativeHandle, useState } = await import('react');
  const Blockly = await import('blockly/core');
  const { compileEnvironments, seedWorkspace, setTriggerEnvironmentOptions } = await import('./blockly/workspace');
  return { BlockEditor: forwardRef(function TestEditor({ initialWorkspace, onReady, onSelect, onChange, environments }: {
    initialWorkspace?: Record<string, unknown>; onReady: () => void; onSelect: (id: string) => void;
    onChange: () => void; environments: string[];
  }, ref) {
    const [workspace] = useState(() => new Blockly.Workspace());
    useImperativeHandle(ref, () => ({ workspace: () => workspace }));
    // Mount-only, like the real BlockEditor: later prop changes must not reload the workspace.
    useEffect(() => {
      setTriggerEnvironmentOptions(workspace, environments);
      if (initialWorkspace) Blockly.serialization.workspaces.load(initialWorkspace, workspace);
      else seedWorkspace(workspace);
      onReady();
      return () => workspace.dispose();
    // oxlint-disable-next-line react-hooks/exhaustive-deps
    }, []);
    const compiledEnvironments = (() => { try { return compileEnvironments(workspace); } catch { return {}; } })();
    const literalInput = (block: Blockly.Block, name: string) => {
      const value = block.getInputTargetBlock(name);
      return value?.type === 'value_literal' ? value.getFieldValue('VALUE') : null;
    };
    const testEnvironment = (block: Blockly.Block) => block.type === 'define_environment'
      ? literalInput(block, 'NAME') === 'test'
      : block.type === 'define_environment_variable' && literalInput(block, 'ENVIRONMENT') === 'test';
    return <div aria-label="Test block editor" data-environments={JSON.stringify(Object.fromEntries(
     Object.entries(compiledEnvironments).flatMap(([environment, values]) =>
       Object.entries(values).map(([name, value]) => [`${environment}.${name}`, value]))))} data-block-types={workspace.getTopBlocks(false).map(block => block.type).join(',')}
        data-initial-workspace={JSON.stringify(initialWorkspace)}>
          {workspace.getBlockById('discover-source') && <button onClick={() => onSelect('discover-source')}>Select HTTP provider</button>}
          {workspace.getTopBlocks(false).some(testEnvironment) && <button onClick={() => {
            workspace.getTopBlocks(false).filter(testEnvironment)
              .forEach(block => block.dispose(true));
           onChange();
         }}>Remove test environment</button>}
       </div>;
  }) };
});

let saved: SavedPipeline;
beforeEach(() => {
  history.replaceState(null, '', '/');
  const workspace = new Blockly.Workspace();
  seedWorkspace(workspace);
  workspace.getBlockById('csv-provider')!.getInputTargetBlock('PATH')!.setFieldValue('saved-customers.csv', 'VALUE');
  saved = { id: 'pipeline-1', revision: 4, document: { name: 'Saved export', workspace: Blockly.serialization.workspaces.save(workspace),
    definition: compileWorkspace(workspace), environments: { test: { INPUT_FILE: 'saved-customers.csv', OUTPUT_FILE: 'saved.parquet' } } } };
  workspace.dispose();
  vi.mocked(api.load).mockReset().mockResolvedValue(saved);
  vi.mocked(api.save).mockReset().mockResolvedValue({ ...saved, revision: 5 });
  vi.mocked(api.run).mockReset();
  vi.mocked(api.getRun).mockReset();
  vi.mocked(api.validateEnvironment).mockReset().mockResolvedValue({ valid: true });
  vi.mocked(api.pipelineSecrets).mockReset().mockResolvedValue({ secrets: [] });
  vi.mocked(api.setPipelineSecret).mockReset().mockResolvedValue({ saved: true });
  vi.mocked(api.deletePipelineSecret).mockReset().mockResolvedValue({ deleted: true });
  vi.mocked(api.session).mockReset().mockResolvedValue({ authenticated: true, email: 'operator@example.test', roles: ['pipeline.admin'] });
  vi.mocked(api.providerPluginFrontends).mockReset().mockResolvedValue([]);
  vi.mocked(api.pipelines).mockReset().mockResolvedValue({ pipelines: [{
    id: saved.id, revision: saved.revision, name: saved.document.name, environments: ['test'],
  }], page: 1, totalCount: 1, hasMore: false });
  vi.mocked(api.schedules).mockReset().mockResolvedValue({ schedules: [] });
  vi.mocked(api.inputFiles).mockReset().mockResolvedValue([]);
  vi.mocked(api.discover).mockReset();
});
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it('does not show an empty destructive toast after loading a new pipeline', async () => {
  render(<App />);

  await waitFor(() => expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument());
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

it('shows the loading status and spinner while opening a saved pipeline', async () => {
  let resolveLoad!: (value: SavedPipeline) => void;
  vi.mocked(api.load).mockReturnValueOnce(new Promise(resolve => { resolveLoad = resolve; }));
  render(<App pipelineId="pipeline-1" />);

  expect(screen.getByRole('status')).toHaveTextContent('Loading pipeline');
  expect(document.querySelector('.loading-spinner')).toBeInTheDocument();

  resolveLoad(saved);
  await screen.findByText('Revision 4 · saved');
  expect(screen.queryByRole('status')).not.toBeInTheDocument();
});

it('collapses and expands properties without replacing the canvas', async () => {
  const user = userEvent.setup();
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');
  const canvas = screen.getByLabelText('Test block editor');
  const collapse = screen.getByRole('button', { name: 'Collapse properties' });
  expect(collapse).toHaveAttribute('aria-expanded', 'true');
  await user.click(collapse);
  expect(screen.getByRole('button', { name: 'Expand properties' })).toHaveAttribute('aria-expanded', 'false');
  expect(document.getElementById('designer-properties')).toHaveAttribute('aria-hidden', 'true');
  expect(canvas.closest('.designer')).toHaveClass('properties-collapsed');
  await user.click(screen.getByRole('button', { name: 'Expand properties' }));
  expect(document.getElementById('designer-properties')).toHaveAttribute('aria-hidden', 'false');
  expect(screen.getByLabelText('Test block editor')).toBe(canvas);
});

it('opens the environment-scoped secrets section and releases the block properties pane', async () => {
  const user = userEvent.setup();
  render(<SessionProvider value={{
    session: { authenticated: true, email: 'operator@example.test', roles: ['pipeline.admin'] }, signOut: vi.fn(),
  }}><App pipelineId="pipeline-1" /></SessionProvider>);
  await screen.findByText('Revision 4 · saved');

  await user.click(screen.getByRole('tab', { name: 'Secrets' }));

  expect(await screen.findByRole('heading', { name: 'Secrets for test' })).toBeInTheDocument();
  expect(document.querySelector('.designer')).toHaveClass('view-secrets');
  expect(api.pipelineSecrets).toHaveBeenCalledWith('pipeline-1', 'test');
});

it('confirms that removing an environment deletes its managed secrets before saving', async () => {
  const user = userEvent.setup();
  vi.mocked(api.load).mockResolvedValueOnce({ ...saved, document: {
    ...saved.document, environments: { ...saved.document.environments, production: { OUTPUT_FILE: 'production.parquet' } },
  } });
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');

  await user.click(await screen.findByRole('button', { name: 'Remove test environment' }));
  expect(screen.getByLabelText('Test block editor')).toHaveAttribute('data-environments', JSON.stringify({
    'production.OUTPUT_FILE': 'production.parquet',
  }));
  expect(screen.getByText('Revision 4 · unsaved changes')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));

  const confirmation = await screen.findByRole('dialog', { name: 'Remove environments?' });
  expect(confirmation).toHaveTextContent('Removing these environments will delete their managed secrets: test. Continue?');
  await user.click(within(confirmation).getByRole('button', { name: 'Cancel' }));
  expect(api.save).not.toHaveBeenCalled();
});

it('saves removed environments after confirmation', async () => {
  const user = userEvent.setup();
  vi.mocked(api.load).mockResolvedValueOnce({ ...saved, document: {
    ...saved.document, environments: { ...saved.document.environments, production: { OUTPUT_FILE: 'production.parquet' } },
  } });
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');

  await user.click(await screen.findByRole('button', { name: 'Remove test environment' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(screen.getByRole('button', { name: 'Remove environments' }));

  await waitFor(() => expect(api.save).toHaveBeenCalled());
  expect(vi.mocked(api.save).mock.calls[0][2].environments).toEqual({ production: { OUTPUT_FILE: 'production.parquet' } });
});

it('resizes the properties panel by dragging its divider', async () => {
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');
  const divider = screen.getByRole('separator', { name: 'Resize properties panel' });
  Object.defineProperty(divider.parentElement, 'clientWidth', { configurable: true, value: 1000 });

  fireEvent.pointerDown(divider, { pointerId: 1, clientX: 660 });
  fireEvent.pointerMove(divider, { pointerId: 1, clientX: 620 });
  expect(divider).toHaveAttribute('aria-valuenow', '380');
  fireEvent.pointerUp(divider, { pointerId: 1 });
  expect(divider.parentElement).not.toHaveClass('is-resizing');
});

it('supports keyboard resizing of the properties panel divider', async () => {
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');
  const divider = screen.getByRole('separator', { name: 'Resize properties panel' });
  Object.defineProperty(divider.parentElement, 'clientWidth', { configurable: true, value: 1000 });

  fireEvent.keyDown(divider, { key: 'ArrowLeft' });
  expect(divider).toHaveAttribute('aria-valuenow', '356');
  fireEvent.keyDown(divider, { key: 'Home' });
  expect(divider).toHaveAttribute('aria-valuenow', '260');
});

it('opens a preloaded pipeline without requesting it again', async () => {
  render(<App pipelineId="pipeline-1" initialPipeline={saved} />);
  expect(await screen.findByText('Revision 4 · saved')).toBeInTheDocument();
  expect(screen.getByLabelText('Pipeline name')).toHaveValue('Saved export');
  expect(api.load).not.toHaveBeenCalled();
});

it('does not save or increment revision when the saved pipeline is unchanged', async () => {
  render(<App pipelineId="pipeline-1" />);
  expect(await screen.findByText('Revision 4 · saved')).toBeInTheDocument();
  await userEvent.setup().click(screen.getByRole('button', { name: 'Save' }));
  expect(api.save).not.toHaveBeenCalled();
  expect(screen.getByText('Revision 4 · saved')).toBeInTheDocument();
});

it('recognizes reverted edits and saves only actual changes', async () => {
  const user = userEvent.setup();
  render(<App pipelineId="pipeline-1" />);
  const name = await screen.findByLabelText('Pipeline name');
  await user.type(name, 'x');
  await user.keyboard('{Backspace}');
  expect(screen.getByText('Revision 4 · saved')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(api.save).not.toHaveBeenCalled();
  await user.type(name, ' changed');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(api.save).toHaveBeenCalledWith('pipeline-1', 4, expect.objectContaining({ name: 'Saved export changed' }));
});

it('runs the existing revision after environment validation and links to its execution', async () => {
  vi.mocked(api.run).mockResolvedValue({ id: 'run-1', status: 'Queued' } as Run);
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');
  await userEvent.setup().click(screen.getByRole('button', { name: 'Save & run' }));
  expect(api.validateEnvironment).toHaveBeenCalledWith(expect.objectContaining({ name: 'Saved export' }), 'test');
  expect(api.save).not.toHaveBeenCalled();
  expect(api.run).toHaveBeenCalledWith('pipeline-1', 4, 'test');
  expect(await screen.findByRole('link', { name: 'Track this execution' })).toHaveAttribute('href', '/run/run-1');
  expect(screen.getByRole('link', { name: 'view history' })).toHaveAttribute('href', '/logs?pipeline=pipeline-1');
});

it('does not enqueue when selected environment preflight fails', async () => {
  vi.mocked(api.validateEnvironment).mockRejectedValue(new Error("Missing environment variable 'OUTPUT_FILE'."));
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Save & run' }));

  expect(await screen.findByRole('alert')).toHaveTextContent("Missing environment variable 'OUTPUT_FILE'.");
  expect(api.validateEnvironment).toHaveBeenCalledOnce();
  expect(api.run).not.toHaveBeenCalled();
});

it('checks the selected environment without saving the pipeline', async () => {
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Check environment' }));

  expect(api.validateEnvironment).toHaveBeenCalledWith(expect.objectContaining({ name: 'Saved export' }), 'test');
  expect(api.save).not.toHaveBeenCalled();
  expect(await screen.findByText('Configuration is valid for “test”. Input availability is checked when the run starts.')).toBeInTheDocument();
});

it('protects unsaved edits and allows navigation after saving', async () => {
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', { configurable: true, value(this: HTMLDialogElement) { this.setAttribute('open', ''); } });
  const user = userEvent.setup();
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');
  const name = screen.getByLabelText('Pipeline name');
  await user.type(name, ' changed');
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  await user.click(screen.getByRole('link', { name: 'Back to pipelines' }));
  expect(screen.getByRole('dialog', { name: 'Leave designer?' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await screen.findByText('Revision 5 · saved');
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
  expect(fireEvent.click(screen.getByRole('link', { name: 'Back to pipelines' }))).toBe(true);
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

it.each([
  { direction: 'Back', delta: -1, destination: '/pipelines' },
  { direction: 'Forward', delta: 1, destination: '/pipelines?forward=1' },
])('keeps the edited designer on $direction until the user discards changes', async ({ delta, destination }) => {
  history.replaceState(null, '', '/pipelines');
  const user = userEvent.setup();
  render(<Router />);
  const open = await screen.findByRole('link', { name: 'Open Saved export in designer' });
  const loadsBeforeOpening = vi.mocked(api.load).mock.calls.length;
  await user.click(open);
  await screen.findByText('Revision 4 · saved');
  expect(api.load).toHaveBeenCalledTimes(loadsBeforeOpening + 1);
  if (delta === 1) {
    // Seed a later same-document route, then return to the clean designer before editing.
    history.pushState({ pipelineHistoryPosition: history.state.pipelineHistoryPosition + 1 }, '', destination);
    await new Promise<void>(resolve => {
      window.addEventListener('popstate', () => resolve(), { once: true });
      history.back();
    });
    await screen.findByText('Revision 4 · saved');
  }
  const name = screen.getByLabelText('Pipeline name');
  const canvas = screen.getByLabelText('Test block editor');
  await user.type(name, ' changed');

  history.go(delta);
  const dialog = await screen.findByRole('dialog', { name: 'Leave designer?' });
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(location.pathname + location.search).toBe('/designer?pipeline=pipeline-1');
  expect(name).toHaveValue('Saved export changed');
  expect(screen.getByLabelText('Test block editor')).toBe(canvas);

  history.go(delta);
  const discard = await screen.findByRole('button', { name: 'Leave without saving' });
  await user.click(discard);
  await screen.findByRole('link', { name: 'Open Saved export in designer' });
  expect(location.pathname + location.search).toBe(destination);
  expect(screen.queryByLabelText('Pipeline name')).not.toBeInTheDocument();

  history.go(-delta);
  await screen.findByText('Revision 4 · saved');
  expect(screen.getByLabelText('Pipeline name')).toHaveValue('Saved export');
  history.go(delta);
  await screen.findByRole('link', { name: 'Open Saved export in designer' });
  expect(screen.queryByRole('dialog', { name: 'Leave designer?' })).not.toBeInTheDocument();
});

it('keeps newer edits unsaved when an earlier save finishes', async () => {
  let finishSave!: (value: SavedPipeline) => void;
  vi.mocked(api.save).mockReturnValueOnce(new Promise(resolve => { finishSave = resolve; }));
  const user = userEvent.setup();
  render(<App pipelineId={saved.id} />);
  await screen.findByText('Revision 4 · saved');
  const name = screen.getByLabelText('Pipeline name');
  await user.type(name, ' submitted');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.type(name, ' newer');
  finishSave({ ...saved, revision: 5 });

  await screen.findByText('Revision 5 · unsaved changes');
  expect(name).toHaveValue('Saved export submitted newer');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(api.save).toHaveBeenLastCalledWith(saved.id, 5, expect.objectContaining({ name: 'Saved export submitted newer' }));
});

it('samples edited HTTP settings before compiling the discovered provider', async () => {
  const workspace = new Blockly.Workspace();
  seedWorkspace(workspace);
  const original = workspace.getBlockById('csv-provider')!;
  const read = original.getParent()!;
  original.dispose();
  const provider = workspace.newBlock('provider_api', 'discover-source');
  provider.data = JSON.stringify({ api: {
    method: 'GET', methodVariable: '${env.METHOD}',
    format: 'json', formatVariable: '${env.FORMAT}',
    authentication: 'none', authenticationVariable: '${env.AUTH}',
  } });
  read.getInput('PROVIDER')!.connection!.connect(provider.outputConnection!);
  const source = { ...saved, document: { ...saved.document, workspace: Blockly.serialization.workspaces.save(workspace) } };
  workspace.dispose();
  const schema = [{ name: 'customer', type: 'string' as const, nullable: false }];
  vi.mocked(api.discover).mockResolvedValue({ schema, sampleLimit: 100, dataPaths: ['payload.items'] });
  const user = userEvent.setup();
  render(<App pipelineId={source.id} initialPipeline={source} />);

  await user.click(await screen.findByRole('button', { name: 'Select HTTP provider' }));
  await user.type(await screen.findByLabelText('URL'), 'https://example.test/customers');
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Fetch sample and discover schema' }));

  expect(api.discover).toHaveBeenCalledWith('', ',', true, 'api', undefined, expect.objectContaining({
    url: 'https://example.test/customers', method: 'GET', format: 'json', authentication: 'none', schema: [],
  }), undefined, 'pipeline-1', 'test');
  await screen.findByText('Sampled API response. Review and save the proposed schema.');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const { steps } = vi.mocked(api.save).mock.calls[0][2].definition;
  expect(steps[0]).toMatchObject({ type: 'read', provider: {
    providerType: 'api', url: 'https://example.test/customers', dataPath: 'payload.items', schema,
    method: '${env.METHOD}', format: '${env.FORMAT}', authentication: '${env.AUTH}',
  } });
  expect(steps.at(-1)).toMatchObject({ type: 'write', provider: { providerType: 'parquet' } });
});

it('restores and resaves an imported pipeline document with its environments and triggers', async () => {
  const workspace = structuredClone(saved.document.workspace) as { blocks: { blocks: Record<string, unknown>[] } };
  Object.assign(workspace.blocks.blocks[0], { x: 193, y: 267 });
  const triggers = [{ id: 'watch-file', type: 'file' as const, change: 'updated' as const, path: 'incoming/customers.csv', environments: ['test'] }];
  const imported = await parseImport(JSON.stringify({ format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: {
    ...saved.document, workspace, triggers,
  } }), 'customers.json');
  const user = userEvent.setup();
  render(<App pipelineId={saved.id} initialPipeline={{ ...saved, document: imported }} />);

  const canvas = await screen.findByLabelText('Test block editor');
  const restored = JSON.parse(canvas.dataset.initialWorkspace!);
  expect(restored.blocks.blocks).toContainEqual(expect.objectContaining({ id: 'csv', x: 193, y: 300 }));
  await screen.findByText('Revision 4 · saved');
  await user.clear(screen.getByLabelText('Pipeline name'));
  await user.type(screen.getByLabelText('Pipeline name'), 'Resaved document');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(api.save).toHaveBeenCalledOnce();
  const submitted = vi.mocked(api.save).mock.calls[0][2];
  expect(submitted).toMatchObject({ name: 'Resaved document', environments: imported.environments, triggers });
  const roundTrip = await parseImport(JSON.stringify({
    format: 'pipeline-builder/pipeline', formatVersion: 1, pipeline: submitted,
  }), 'resaved.json');
  expect(roundTrip.definition).toEqual(imported.definition);
});

it('automatically opens the saved workspace and uses its revision when saving', async () => {
  render(<App pipelineId="pipeline-1" />);
  expect(await screen.findByLabelText('Pipeline name')).toHaveValue('Saved export');
  expect(await screen.findByText('Revision 4 · saved')).toBeInTheDocument();

  await userEvent.setup().click(screen.getByRole('button', { name: 'Save' }));

  expect(api.save).not.toHaveBeenCalled();
  expect(screen.getByText('Revision 4 · saved')).toBeInTheDocument();
});

it('exports the latest saved revision from the designer', async () => {
  const createObjectURL = vi.fn().mockReturnValue('blob:export');
  const user = userEvent.setup();
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  render(<App pipelineId="pipeline-1" />);
  await screen.findByLabelText('Pipeline name');

  await user.click(screen.getByRole('button', { name: 'Export pipeline as JSON' }));
  await screen.findByRole('dialog', { name: 'Export pipeline JSON?' });
  await user.click(screen.getByRole('button', { name: 'Export JSON' }));

  expect(await screen.findByText('Exported Saved export.json.')).toBeInTheDocument();
  expect(api.load).toHaveBeenCalledTimes(2);
  expect(api.load).toHaveBeenLastCalledWith('pipeline-1');
  expect(createObjectURL).toHaveBeenCalledOnce();
});

it('does not export environment values when sensitive export is declined', async () => {
  const createObjectURL = vi.fn();
  const user = userEvent.setup();
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  render(<App pipelineId="pipeline-1" />);
  await screen.findByLabelText('Pipeline name');

  await user.click(screen.getByRole('button', { name: 'Export pipeline as JSON' }));
  const confirmation = await screen.findByRole('dialog', { name: 'Export pipeline JSON?' });
  expect(confirmation).toHaveTextContent('includes environment variable values and may contain secrets');
  await user.click(within(confirmation).getByRole('button', { name: 'Cancel' }));

  expect(createObjectURL).not.toHaveBeenCalled();
  expect(screen.queryByText('Exported Saved export.json.')).not.toBeInTheDocument();
});

it('requires designer changes to be saved before export', async () => {
  const user = userEvent.setup();
  render(<App pipelineId="pipeline-1" />);
  const name = await screen.findByLabelText('Pipeline name');
  await user.clear(name);
  await user.type(name, 'Unsaved name');
  await user.click(screen.getByRole('button', { name: 'Export pipeline as JSON' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Save changes before exporting.');
  expect(api.load).toHaveBeenCalledOnce();
});

it('switches between the canvas and a read-only executable JSON view without losing the canvas', async () => {
  const user = userEvent.setup();
  render(<App pipelineId="pipeline-1" />);
  await screen.findByText('Revision 4 · saved');
  const editor = screen.getByLabelText('Test block editor');
  const canvasTab = screen.getByRole('tab', { name: 'Canvas' });
  const jsonTab = screen.getByRole('tab', { name: 'Pipeline JSON (read-only)' });
  expect(canvasTab).toHaveClass('designer-view-tab-canvas');
  expect(jsonTab).toHaveClass('designer-view-tab-json');
  expect(canvasTab).toHaveAttribute('aria-selected', 'true');
  expect(screen.queryByRole('tabpanel', { name: 'Pipeline JSON' })).not.toBeInTheDocument();
  expect(document.querySelector('#designer-json pre')).not.toBeInTheDocument();
  expect(screen.queryByText('Pipeline JSON', { selector: 'summary' })).not.toBeInTheDocument();

  await user.click(jsonTab);

  expect(jsonTab).toHaveAttribute('aria-selected', 'true');
  expect(document.getElementById('designer-canvas')).toHaveAttribute('hidden');
  const json = within(screen.getByRole('tabpanel', { name: 'Pipeline JSON (read-only)' }));
  const view = await waitFor(() => {
    const preview = document.querySelector('#designer-json pre');
    expect(preview).toBeInTheDocument();
    return preview!;
  });
  expect(view.textContent).toContain('"formatVersion": 1');
  expect(JSON.parse(view.textContent!)).toEqual({ ...saved.document.definition, environments: saved.document.environments });
  expect(view.querySelectorAll('.json-token-property').length).toBeGreaterThan(0);
  expect(json.queryByRole('textbox')).not.toBeInTheDocument();

  await user.click(canvasTab);

  expect(screen.getByRole('tabpanel', { name: 'Canvas' })).toBeVisible();
  expect(screen.getByLabelText('Test block editor')).toBe(editor);
});

it('restores saved environment values as Blockly blocks without an external editor', async () => {
  render(<App pipelineId="pipeline-1" />);
  const canvas = await screen.findByLabelText('Test block editor');
  await waitFor(() => expect(canvas).toHaveAttribute('data-environments', JSON.stringify({
    'test.INPUT_FILE': 'saved-customers.csv', 'test.OUTPUT_FILE': 'saved.parquet',
  })));
  expect(screen.queryByText('Environments')).not.toBeInTheDocument();
  expect(screen.getByLabelText('Environment')).toHaveValue('test');
});

it('does not replace a failed load with an editable new pipeline', async () => {
  vi.mocked(api.load).mockRejectedValue(new Error('Pipeline not found.'));
  render(<App pipelineId="missing" />);

  expect(await screen.findByRole('alert')).toHaveTextContent('Pipeline not found.');
  expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Back to pipelines' })).toHaveAttribute('href', '/pipelines');
  expect(screen.getByRole('navigation', { name: 'Breadcrumb' })).toHaveTextContent('HomePipelinesDesigner');
});

it('creates a new draft without loading a saved pipeline or showing old header content', async () => {
  render(<App />);
  expect(await screen.findByLabelText('Pipeline name')).toHaveValue('New pipeline');
  await waitFor(() => expect(screen.getByLabelText('Test block editor')).toHaveAttribute('data-block-types', ''));
  expect(screen.getByLabelText('Environment')).toBeDisabled();
  expect(screen.getByLabelText('Environment')).toHaveTextContent('No environments defined');
  expect(api.load).not.toHaveBeenCalled();
  const header = within(screen.getByRole('banner'));
  expect(header.getByRole('heading', { name: 'Pipeline Builder', level: 1 })).toBeInTheDocument();
  expect(screen.getByRole('navigation', { name: 'Breadcrumb' })).toHaveTextContent('HomePipelinesDesigner');
  const navigation = within(screen.getByRole('navigation', { name: 'Main navigation' }));
  expect(navigation.getByRole('link', { name: 'Pipelines' })).toHaveAttribute('aria-current', 'page');
  expect(navigation.getByRole('link', { name: 'Schedules' })).toHaveAttribute('href', '/schedules');
  expect(screen.queryByText('CSV in. Typed transformations. Parquet out.')).not.toBeInTheDocument();
  expect(screen.queryByText('POC · server files · fail-fast')).not.toBeInTheDocument();
});

it('saves the join example with its default environment values', async () => {
  const template = pipelineTemplates.find(item => item.id === 'api-orders-territory-join')!;
  render(<App initialDraft={template} />);

  expect(await screen.findByLabelText('Pipeline name')).toHaveValue(template.name);
  expect(screen.getByLabelText('Test block editor')).toHaveAttribute('data-environments', JSON.stringify({
    'development.API_BASE_URL': 'http://sample-api:8081',
    'development.TERRITORIES_FILE': 'territories.csv',
    'development.OUTPUT_FILE': 'api_open_orders_with_territories.csv',
  }));
  await userEvent.setup().click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => expect(api.save).toHaveBeenCalledWith(expect.any(String), 0,
    expect.objectContaining({ environments: template.environments })));
});

it('stores template demo secrets after saving and before running without exporting their values', async () => {
  const template = pipelineTemplates.find(item => item.id === 'postgres-region-sales')!;
  let finishSecret!: (result: { saved: boolean }) => void;
  vi.mocked(api.save).mockImplementation(async (id, revision, document) => ({ id, revision: revision + 1, document }));
  vi.mocked(api.setPipelineSecret).mockReturnValueOnce(new Promise(resolve => { finishSecret = resolve; }));
  vi.mocked(api.run).mockResolvedValue({ id: 'demo-run', status: 'Succeeded' } as Run);
  const user = userEvent.setup();
  render(<App initialDraft={template} />);
  await screen.findByLabelText('Pipeline name');

  await user.click(screen.getByRole('button', { name: 'Save & run' }));
  await waitFor(() => expect(api.setPipelineSecret).toHaveBeenCalledWith(
    vi.mocked(api.save).mock.calls[0][0], 'development', 'DEMO_POSTGRES_PASSWORD', 'local-demo-reader-password',
  ));
  expect(vi.mocked(api.setPipelineSecret).mock.invocationCallOrder[0])
    .toBeGreaterThan(vi.mocked(api.save).mock.invocationCallOrder[0]);
  expect(vi.mocked(api.run)).not.toHaveBeenCalled();
  expect(JSON.stringify(vi.mocked(api.save).mock.calls[0][2])).not.toContain('local-demo-reader-password');

  await act(async () => finishSecret({ saved: true }));
  await waitFor(() => expect(api.run).toHaveBeenCalledWith(vi.mocked(api.save).mock.calls[0][0], 1, 'development'));
});

it('retries failed demo secret provisioning and never runs before it succeeds', async () => {
  const template = pipelineTemplates.find(item => item.id === 'postgres-region-sales')!;
  vi.mocked(api.save).mockImplementation(async (id, revision, document) => ({ id, revision: revision + 1, document }));
  vi.mocked(api.setPipelineSecret).mockRejectedValueOnce(new Error('Secret storage unavailable.'))
    .mockResolvedValue({ saved: true });
  vi.mocked(api.run).mockResolvedValue({ id: 'demo-run', status: 'Succeeded' } as Run);
  const user = userEvent.setup();
  render(<App initialDraft={template} />);
  await screen.findByLabelText('Pipeline name');

  await user.click(screen.getByRole('button', { name: 'Save & run' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Secret storage unavailable.');
  expect(api.validateEnvironment).not.toHaveBeenCalled();
  expect(api.run).not.toHaveBeenCalled();

  await user.click(screen.getByRole('button', { name: 'Save & run' }));
  await waitFor(() => expect(api.run).toHaveBeenCalledWith(
    vi.mocked(api.save).mock.calls[0][0], 1, 'development',
  ));
  expect(api.save).toHaveBeenCalledOnce();
  expect(api.setPipelineSecret).toHaveBeenCalledTimes(2);
});

it('keeps saved pipelines without environments free of a fabricated environment', async () => {
  const template = pipelineTemplates.find(item => item.id === 'api-orders-territory-join')!;
  const existing: SavedPipeline = {
    id: 'pipeline-1', revision: 4,
    document: {
      name: template.name, definition: template.definition,
      workspace: definitionToWorkspace(template.definition), environments: {},
    },
  };
  vi.mocked(api.save).mockResolvedValue({ ...existing, revision: 5 });
  render(<App pipelineId={existing.id} initialPipeline={existing} />);
  expect(await screen.findByLabelText('Environment')).toBeDisabled();
  expect(screen.getByLabelText('Environment')).toHaveTextContent('No environments defined');
});

it('keeps variable management in Blockly without a separate environment panel', async () => {
  const { container } = render(<App />);
  await screen.findByLabelText('Pipeline name');

  expect(screen.getByLabelText('Test block editor')).toBeInTheDocument();
  expect(screen.queryByText('Environments')).not.toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Run' })).not.toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Open saved pipeline' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Add map / convert' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Add filter' })).not.toBeInTheDocument();
  expect(screen.queryByRole('navigation', { name: 'Pipeline steps' })).not.toBeInTheDocument();
  expect(container.querySelector('.canvas-actions, .step-list')).not.toBeInTheDocument();
});

it('still saves and starts a run with feedback outside the removed panel', async () => {
  const queued: Run = { id: 'run-1', pipelineId: saved.id, revision: 5, environment: 'test', status: 'Queued',
    rowsRead: 0, rowsWritten: 0, error: null, blockId: null, createdAt: '2026-11-12T12:00:00Z', startedAt: null, finishedAt: null, trigger: 'Manual' };
  vi.mocked(api.run).mockResolvedValue(queued);
  vi.mocked(api.getRun).mockResolvedValue({ ...queued, status: 'Succeeded' });
  render(<App pipelineId={saved.id} />);
  await screen.findByLabelText('Pipeline name');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Save & run' }));

  expect(api.run).toHaveBeenCalledWith(saved.id, 4, 'test');
  expect(api.validateEnvironment).toHaveBeenCalledOnce();
  const toast = await screen.findByRole('status');
  expect(toast).toHaveTextContent('Run run-1 queued. Track this execution or view history.');
  expect(toast.closest('.toast-container')).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Run' })).not.toBeInTheDocument();
});
