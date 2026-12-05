import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import * as Blockly from 'blockly/core';
import { App } from './App';
import { api } from './pipeline/api';
import { compileWorkspace, definitionToWorkspace, seedWorkspace } from './blockly/workspace';
import { pipelineTemplates } from './pipeline/templates';
import type { Definition, Run, SavedPipeline } from './pipeline/types';

vi.mock('./pipeline/api', () => ({ api: { load: vi.fn(), save: vi.fn(), run: vi.fn(), getRun: vi.fn(), validateEnvironment: vi.fn() } }));
vi.mock('./blockly/BlockEditor', async () => {
  const { forwardRef, useEffect, useImperativeHandle, useState } = await import('react');
  const Blockly = await import('blockly/core');
  const { seedWorkspace } = await import('./blockly/workspace');
  return { BlockEditor: forwardRef(function TestEditor({ initialWorkspace, onReady }: { initialWorkspace?: Record<string, unknown>; onReady: () => void }, ref) {
    const [workspace] = useState(() => new Blockly.Workspace());
    useImperativeHandle(ref, () => ({ workspace: () => workspace }));
    useEffect(() => {
      if (initialWorkspace) Blockly.serialization.workspaces.load(initialWorkspace, workspace);
      else seedWorkspace(workspace);
      onReady();
      return () => workspace.dispose();
    }, []);
    return <div aria-label="Test block editor" data-environments={JSON.stringify(Object.fromEntries(
     workspace.getTopBlocks(false).filter(block => block.type === 'define_environment').map(block => [
       `${block.getFieldValue('ENVIRONMENT')}.${block.getFieldValue('NAME')}`, block.getFieldValue('VALUE'),
     ])))} data-block-types={workspace.getTopBlocks(false).map(block => block.type).join(',')}/>;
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

it('upgrades a saved version 1 definition when saved from the migrated canvas', async () => {
  const definition: Definition = { formatVersion: 1, steps: [
    { type: 'csv', id: 'legacy-read', path: 'input.csv', schema: [{ name: 'id', type: 'int64', nullable: false }], delimiter: ',', hasHeader: true },
    { type: 'parquet', id: 'legacy-write', path: 'output.parquet' },
  ] };
  const legacyPipeline = { ...saved, document: { ...saved.document, definition, workspace: {} } };
  vi.mocked(api.save).mockResolvedValueOnce({ ...legacyPipeline, revision: saved.revision + 1 });
  const user = userEvent.setup();
  render(<App pipelineId={legacyPipeline.id} initialPipeline={legacyPipeline} />);

  const save = await screen.findByRole('button', { name: 'Save' });
  await waitFor(() => expect(save).toBeEnabled());
  await user.click(save);

  await waitFor(() => expect(api.save).toHaveBeenCalledOnce());
  const updated = vi.mocked(api.save).mock.calls[0][2];
  expect(updated.definition.formatVersion).toBe(2);
  expect(updated.definition.steps.map(step => step.type)).toEqual(['read', 'write']);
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
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  vi.spyOn(window, 'confirm').mockReturnValue(true);
  render(<App pipelineId="pipeline-1" />);
  await screen.findByLabelText('Pipeline name');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Export pipeline as JSON' }));

  expect(await screen.findByText('Exported Saved export.json.')).toBeInTheDocument();
  expect(api.load).toHaveBeenCalledTimes(2);
  expect(api.load).toHaveBeenLastCalledWith('pipeline-1');
  expect(createObjectURL).toHaveBeenCalledOnce();
});

it('does not export environment values when sensitive export is declined', async () => {
  const createObjectURL = vi.fn();
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  vi.spyOn(window, 'confirm').mockReturnValue(false);
  render(<App pipelineId="pipeline-1" />);
  await screen.findByLabelText('Pipeline name');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Export pipeline as JSON' }));

  expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining('includes environment variable values'));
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
  expect(view.textContent).toContain('"formatVersion": 2');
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

it('saves the join example with its default environment so it can run immediately', async () => {
  const template = pipelineTemplates.find(item => item.id === 'api-orders-territory-join')!;
  render(<App initialDraft={template} />);

  expect(await screen.findByLabelText('Pipeline name')).toHaveValue(template.name);
  await userEvent.setup().click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => expect(api.save).toHaveBeenCalledWith(expect.any(String), 0,
    expect.objectContaining({ environments: { development: {} } })));
});

it('persists the fallback environment before running an older saved join template', async () => {
  const template = pipelineTemplates.find(item => item.id === 'api-orders-territory-join')!;
  const existing: SavedPipeline = {
    id: 'pipeline-1', revision: 4,
    document: {
      name: template.name, definition: template.definition,
      workspace: definitionToWorkspace(template.definition), environments: {},
    },
  };
  vi.mocked(api.save).mockResolvedValue({ ...existing, revision: 5 });
  vi.mocked(api.run).mockResolvedValue({ id: 'run-join', environment: 'development' } as Run);
  render(<App pipelineId={existing.id} initialPipeline={existing} />);

  await userEvent.setup().click(await screen.findByRole('button', { name: 'Save & run' }));

  await waitFor(() => expect(api.save).toHaveBeenCalledWith(existing.id, 4,
    expect.objectContaining({ environments: { development: {} } })));
  expect(api.run).toHaveBeenCalledWith(existing.id, 5, 'development');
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
