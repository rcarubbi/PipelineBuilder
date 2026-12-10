import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '../pipeline/pluginKindFixture';
import { api } from '../pipeline/api';
import type { PipelineTemplate } from '../pipeline/templates';
import { PipelinesPage } from './PipelinesPage';

vi.mock('../pipeline/api', () => ({ api: { pipelines: vi.fn(), run: vi.fn(), deletePipeline: vi.fn(), load: vi.fn(), importPipeline: vi.fn(), schedules: vi.fn() } }));

const pipeline = { id: 'pipeline-1', name: 'Customers', revision: 3, environments: ['development', 'test'], triggers: [] };
const schedule = { id: 'schedule-1', alias: 'weekday-morning', cronExpression: '30 8 * * 1,2,3,4,5', isEnabled: true, revision: 1, pipelines: [], nextRuns: [] };
beforeEach(() => {
  vi.mocked(api.pipelines).mockReset().mockResolvedValue({ page: 1, hasMore: false, totalCount: 1, pipelines: [pipeline] });
  vi.mocked(api.schedules).mockReset().mockResolvedValue({ schedules: [schedule] });
  vi.mocked(api.run).mockReset();
  vi.mocked(api.deletePipeline).mockReset();
  vi.mocked(api.load).mockReset().mockResolvedValue({
    id: 'pipeline-1', revision: 3,
    document: { name: 'Customers', definition: { formatVersion: 1, steps: [] }, workspace: {}, environments: {}, triggers: [] },
  });
  vi.mocked(api.importPipeline).mockReset();
});
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it('keeps pipelines visible beneath the loading overlay during refresh', async () => {
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  vi.mocked(api.pipelines).mockReturnValueOnce(new Promise(() => {}));
  await userEvent.setup().click(screen.getByRole('button', { name: 'Refresh pipelines' }));
  expect(screen.getByText('Customers')).toBeInTheDocument();
  expect(screen.getByText('Loading pipelines…').closest('.loading-overlay')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Refresh pipelines' })).toHaveAttribute('aria-busy', 'true');
});

it('lists pipelines with accessible icon actions and navigation hints', async () => {
  render(<PipelinesPage />);
  expect(await screen.findByText('Customers')).toBeInTheDocument();
  const header = within(screen.getByRole('banner'));
  expect(header.getByRole('heading', { name: 'Pipeline Builder', level: 1 })).toBeInTheDocument();
  expect(within(screen.getByRole('navigation', { name: 'Main navigation' })).getByRole('link', { name: 'Pipelines' })).toHaveAttribute('aria-current', 'page');
  expect(screen.getByRole('link', { name: 'Create new pipeline' })).toHaveAttribute('href', '/designer');
  expect(screen.getByRole('link', { name: 'Open Customers in designer' })).toHaveAttribute('href', '/designer?pipeline=pipeline-1');
  expect(screen.getByRole('link', { name: 'View logs for Customers' })).toHaveAttribute('href', '/logs?pipeline=pipeline-1');
  expect(screen.getByRole('link', { name: 'View files for Customers' })).toHaveAttribute('href', '/files?pipeline=pipeline-1');
  expect(screen.getByText('Manual only')).toBeInTheDocument();
  expect(screen.getByRole('table', { name: 'Saved pipelines' })).toBeInTheDocument();
  expect(screen.getByText('Customers').closest('.pipeline-name')).toHaveTextContent(/Input\s*·\s*Transform\s*·\s*Output/);
  expect(screen.queryByText(/Saved pipelines — page/)).not.toBeInTheDocument();
  const run = screen.getByRole('button', { name: 'Run Customers' });
  expect(run).toHaveAttribute('title', 'Run Customers');
  expect(run).toHaveTextContent('Run');
  expect(run.querySelector('svg')).toHaveAttribute('aria-hidden', 'true');
  expect(within(screen.getByRole('navigation', { name: 'Main navigation' })).getByRole('link', { name: 'Schedules' })).toHaveAttribute('href', '/schedules');
});

it('lets a user choose a blank canvas or open an example as an unsaved template draft', async () => {
  const openDesigner = vi.fn<(pipelineId?: string, template?: PipelineTemplate | null) => void>();
  const user = userEvent.setup();
  render(<PipelinesPage onOpenDesigner={openDesigner} />);
  await screen.findByText('Customers');

  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  expect(await screen.findByRole('dialog', { name: 'Start a pipeline' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /Blank canvas/ })).toBeInTheDocument();
  expect(screen.getByText(/nothing is saved until you choose Save/)).toBeInTheDocument();
  for (const [category, count] of Object.entries({ Files: 6, Databases: 10, APIs: 6, Messaging: 6 })) {
    expect(screen.getByRole('button', { name: `${category}, ${count} templates` })).toBeInTheDocument();
  }
  expect(screen.queryByRole('button', { name: /PostgreSQL sales by region/ })).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Databases, 10 templates' }));
  expect(screen.getByRole('heading', { name: 'Databases templates' })).toBeInTheDocument();
  expect(screen.getAllByRole('button').filter(button => button.classList.contains('template-choice'))).toHaveLength(10);
  await user.click(screen.getByRole('button', { name: /PostgreSQL sales by region/ }));

  expect(openDesigner).toHaveBeenCalledWith(undefined, expect.objectContaining({
    id: 'postgres-region-sales',
    name: 'PostgreSQL sales by region',
  }));
  expect(api.pipelines).toHaveBeenCalledTimes(1);

  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  await user.click(screen.getByRole('button', { name: /Blank canvas/ }));
  expect(openDesigner).toHaveBeenLastCalledWith(undefined, null);

  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  await user.click(screen.getByRole('button', { name: 'APIs, 6 templates' }));
  await user.click(screen.getByRole('button', { name: /API orders enriched with territories \(join\)/ }));
  expect(openDesigner).toHaveBeenLastCalledWith(undefined, expect.objectContaining({
    id: 'api-orders-territory-join',
    definition: expect.objectContaining({ steps: expect.arrayContaining([expect.objectContaining({ type: 'join' })]) }),
  }));
});

it('shows plugin-contributed templates in their category', async () => {
  const openDesigner = vi.fn<(pipelineId?: string, template?: PipelineTemplate | null) => void>();
  const user = userEvent.setup();
  render(<PipelinesPage onOpenDesigner={openDesigner} />);
  await screen.findByText('Customers');
  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));

  const category = await screen.findByRole('button', { name: 'Fixture, 1 template' });
  expect(category.querySelector('.template-category-icon img')).toHaveAttribute('src', '/fixture-logo.png');
  await user.click(category);
  expect(screen.getByRole('heading', { name: 'Fixture templates' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: /Fixture plugin pipeline/ }));
  expect(openDesigner).toHaveBeenCalledWith(undefined, expect.objectContaining({ id: 'fixture-plugin-template' }));
});

it('searches only the selected category and returns to the category grid', async () => {
  const user = userEvent.setup();
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  await user.click(screen.getByRole('button', { name: 'APIs, 6 templates' }));

  const search = screen.getByRole('searchbox', { name: 'Search APIs templates' });
  expect(search).toHaveFocus();
  await user.type(search, 'adult');

  expect(screen.getByRole('button', { name: /Adult customers to sample API/ })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /PostgreSQL/ })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Order totals by status/ })).not.toBeInTheDocument();
  await user.clear(search);
  await user.type(search, 'no matching template');
  expect(screen.getByText('No templates match “no matching template”. Try another search.')).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Back to categories' }));
  expect(screen.getByRole('button', { name: 'Files, 6 templates' })).toHaveFocus();
  expect(screen.queryByRole('searchbox', { name: 'Search APIs templates' })).not.toBeInTheDocument();
});

it('shows development environment values and included demo secrets on template cards', async () => {
  const user = userEvent.setup();
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  await user.click(screen.getByRole('button', { name: 'Databases, 10 templates' }));

  const salesTemplate = screen.getByRole('button', { name: /PostgreSQL sales by region/ });
  expect(within(salesTemplate).getByText(/Environment values:/)).toHaveTextContent('POSTGRES_HOST, OUTPUT_FILE');
  expect(within(salesTemplate).getByText(/Demo secret included:/)).toHaveTextContent('DEMO_POSTGRES_PASSWORD');
  expect(within(salesTemplate).getByText('Stored as managed secrets on save; Compose demo only.')).toBeInTheDocument();
  expect(within(salesTemplate).queryByText('local-demo-reader-password')).not.toBeInTheDocument();
});

it('offers a CSV-to-PostgreSQL output template', async () => {
  const openDesigner = vi.fn<(pipelineId?: string, template?: PipelineTemplate | null) => void>();
  const user = userEvent.setup();
  render(<PipelinesPage onOpenDesigner={openDesigner} />);
  await screen.findByText('Customers');

  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  await user.click(screen.getByRole('button', { name: 'Databases, 10 templates' }));
  await user.click(await screen.findByRole('button', { name: /Customers CSV to PostgreSQL/ }));

  expect(openDesigner).toHaveBeenCalledWith(undefined, expect.objectContaining({
    id: 'customers-to-postgres',
    environments: { development: { INPUT_FILE: 'customers.csv', POSTGRES_HOST: 'demo-postgres' } },
    definition: expect.objectContaining({ steps: expect.arrayContaining([
      expect.objectContaining({ type: 'write', provider: expect.objectContaining({ providerType: 'postgres', host: '${env.POSTGRES_HOST}',
        database: 'sales_demo', targetTable: 'imported_customers', writeMode: 'Upsert', conflictColumns: ['id'] }) }),
    ]) }),
  }));
});

it('offers a CSV-to-API output template for the Compose sample endpoint', async () => {
  const openDesigner = vi.fn<(pipelineId?: string, template?: PipelineTemplate | null) => void>();
  const user = userEvent.setup();
  render(<PipelinesPage onOpenDesigner={openDesigner} />);
  await screen.findByText('Customers');

  await user.click(screen.getByRole('link', { name: 'Create new pipeline' }));
  await user.click(screen.getByRole('button', { name: 'APIs, 6 templates' }));
  await user.click(await screen.findByRole('button', { name: /Customers CSV to API/ }));

  expect(openDesigner).toHaveBeenCalledWith(undefined, expect.objectContaining({
    id: 'customers-to-api',
    definition: expect.objectContaining({ steps: expect.arrayContaining([
      expect.objectContaining({ type: 'write', provider: expect.objectContaining({
        providerType: 'api', url: '${env.API_BASE_URL}/customers', method: 'POST', batchSize: 0,
      }) }),
    ]) }),
  }));
});

it('runs the saved revision in the environment selected by the user', async () => {
  vi.mocked(api.run).mockResolvedValue({ id: 'run-1' } as Awaited<ReturnType<typeof api.run>>);
  const user = userEvent.setup();
  render(<PipelinesPage />);
  await screen.findByText('Customers');

  await user.selectOptions(screen.getByRole('combobox', { name: 'Environment for Customers' }), 'test');
  await user.click(screen.getByRole('button', { name: 'Run Customers' }));

  expect(api.run).toHaveBeenCalledWith('pipeline-1', 3, 'test');
  expect(await screen.findByRole('link', { name: 'Track this execution' })).toHaveAttribute('href', '/run/run-1');
  expect(screen.getByRole('link', { name: 'view history' })).toHaveAttribute('href', '/logs?pipeline=pipeline-1');
});

it('requires confirmation before deleting and refreshes the list afterward', async () => {
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', { configurable: true, value(this: HTMLDialogElement) { this.setAttribute('open', ''); } });
  vi.mocked(api.deletePipeline).mockResolvedValue({ deleted: true });
  const user = userEvent.setup();
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  await user.click(screen.getByRole('button', { name: 'Delete Customers' }));
  expect(screen.getByText('Managed secrets will be deleted. Execution history and generated files stay, but retries may fail when they need those secrets.')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(api.deletePipeline).not.toHaveBeenCalled();

  vi.mocked(api.pipelines).mockResolvedValue({ page: 1, hasMore: false, totalCount: 0, pipelines: [] });
  await user.click(screen.getByRole('button', { name: 'Delete Customers' }));
  await user.click(screen.getByRole('button', { name: 'Delete pipeline' }));
  expect(api.deletePipeline).toHaveBeenCalledWith('pipeline-1', 3);
  expect(await screen.findByText(/No pipelines yet/)).toBeInTheDocument();
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

it('keeps a pipeline visible when deletion is rejected', async () => {
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', { configurable: true, value(this: HTMLDialogElement) { this.setAttribute('open', ''); } });
  vi.mocked(api.deletePipeline).mockRejectedValue(new Error('Pipeline has active runs.'));
  render(<PipelinesPage />);
  await screen.findByText('Customers');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Delete Customers' }));
  await userEvent.setup().click(screen.getByRole('button', { name: 'Delete pipeline' }));

  expect(await screen.findByRole('alert')).toHaveTextContent('Pipeline has active runs.');
  expect(screen.getByText('Customers')).toBeInTheDocument();
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
});

it('handles an empty list without hiding the create action', async () => {
  vi.mocked(api.pipelines).mockResolvedValue({ page: 1, hasMore: false, totalCount: 0, pipelines: [] });
  render(<PipelinesPage />);

  const emptyState = await screen.findByText(/No pipelines yet/);
  expect(emptyState).toHaveClass('empty-state');
  expect(screen.getByRole('link', { name: 'Create new pipeline' })).toBeVisible();
  expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
});

it('imports a JSON definition from the pipeline list', async () => {
  vi.mocked(api.importPipeline).mockResolvedValue({ id: 'imported-id' } as Awaited<ReturnType<typeof api.importPipeline>>);
  const user = userEvent.setup();
  render(<PipelinesPage />);
  await screen.findByText('Customers');

  const definition = { formatVersion: 1, steps: [
    { type: 'read', id: 'csv', provider: { providerType: 'csv', id: 'csv-provider', path: 'input.csv', delimiter: ',', hasHeader: true, schema: [{ name: 'id', type: 'int64', nullable: false }] } },
    { type: 'write', id: 'parquet', provider: { providerType: 'parquet', id: 'parquet-provider', path: 'output.parquet' } },
  ] };
  const file = new File([JSON.stringify(definition)], 'Imported.json', { type: 'application/json' });
  const input = document.querySelector<HTMLInputElement>('input[type="file"]')!;
  await user.upload(input, file);

  await waitFor(() => expect(api.importPipeline).toHaveBeenCalledWith(expect.objectContaining({ name: 'Imported', environments: { default: {} } })));
});

it('exports the latest saved pipeline from its row', async () => {
  const createObjectURL = vi.fn().mockReturnValue('blob:export');
  vi.stubGlobal('URL', Object.assign(class extends URL {}, { createObjectURL, revokeObjectURL: vi.fn() }));
  vi.mocked(api.load).mockResolvedValue({ id: pipeline.id, revision: 3, document: { name: pipeline.name, definition: { formatVersion: 1, steps: [] }, workspace: {}, environments: { test: {} } } });
  const user = userEvent.setup();
  render(<PipelinesPage />);
  await screen.findByText('Customers');

  await user.click(screen.getByRole('button', { name: 'Export Customers as JSON' }));

  expect(await screen.findByText('Exported Customers.json.')).toBeInTheDocument();
  expect(api.load).toHaveBeenCalledWith(pipeline.id);
  expect(createObjectURL).toHaveBeenCalledOnce();
});

it('loads subsequent pages', async () => {
  vi.mocked(api.pipelines).mockResolvedValueOnce({ page: 1, hasMore: true, totalCount: 26, pipelines: [pipeline] })
    .mockResolvedValueOnce({ page: 2, hasMore: false, totalCount: 26, pipelines: [{ ...pipeline, id: 'pipeline-2', name: 'Orders' }] });
  render(<PipelinesPage />);
  await screen.findByText('Customers');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Next page' }));

  expect(await screen.findByText('Orders')).toBeInTheDocument();
  expect(api.pipelines).toHaveBeenLastCalledWith(2);
  expect(screen.getByText('Page 2 of 2 · 26 total')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
});

it('shows load errors and supports retry', async () => {
  vi.mocked(api.pipelines).mockRejectedValueOnce(new Error('Server unavailable.'));
  render(<PipelinesPage />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Server unavailable.');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Refresh pipelines' }));

  expect(await screen.findByText('Customers')).toBeInTheDocument();
});

it('shows schedule, file, and pipeline triggers in the pipeline list', async () => {
  const links = ['development', 'test'].map(environment => ({ pipelineId: 'pipeline-1', pipelineName: 'Customers', environment }));
  vi.mocked(api.schedules).mockResolvedValue({ schedules: [{ ...schedule, nextRuns: ['2026-11-16T08:30:00Z'], pipelines: links }] });
  vi.mocked(api.pipelines).mockResolvedValue({ page: 1, hasMore: false, totalCount: 1, pipelines: [{
    ...pipeline,
  }] });
  vi.mocked(api.load).mockResolvedValue({ id: 'pipeline-1', revision: 3, document: {
    name: 'Customers', definition: { formatVersion: 1, steps: [] }, workspace: {}, environments: {}, triggers: [
    { id: 'schedule-trigger', type: 'schedule', schedule: 'weekday-morning', environments: ['development', 'test'] },
    { id: 'file-trigger', type: 'file', path: 'managed/shared/test.txt', change: 'added', environments: ['development'] },
    { id: 'pipeline-trigger', type: 'pipeline', sourcePipelineId: 'source-pipeline', sourceEnvironment: 'test', result: 'Success', environments: ['development'] },
  ] } });
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  const triggers = screen.getByRole('columnheader', { name: 'Triggers' }).closest('table')!;
  expect(within(triggers).getByText('Schedule')).toBeInTheDocument();
  expect(within(triggers).getByText('File')).toBeInTheDocument();
  expect(within(triggers).getByText('Pipeline', { selector: '.trigger-badge' })).toBeInTheDocument();
  expect(within(triggers).getByText('weekday-morning')).toBeInTheDocument();
  expect(within(triggers).getByText('managed/shared/test.txt')).toBeInTheDocument();
  expect(within(triggers).getByText(/source-pipeline/)).toBeInTheDocument();
  expect(within(triggers).getByText(/development, test/)).toBeInTheDocument();
  expect(within(triggers).getAllByText('File', { selector: '.trigger-badge' })).toHaveLength(1);
  expect(within(triggers).getByText('File added').closest('.pipeline-trigger-detail')).toHaveAttribute(
    'class', 'pipeline-trigger-detail',
  );
  expect(within(triggers).getByText('File added').closest('.pipeline-trigger-details')).not.toHaveAttribute('title');
  expect(within(triggers).getByText(/Next:/).closest('.pipeline-trigger-meta')).toBeInTheDocument();
  expect(within(triggers).getByText('development', { selector: '.pipeline-trigger-meta' })).toBeInTheDocument();
  expect(within(triggers).getByText(/Success/).closest('.pipeline-trigger-meta')).toBeInTheDocument();
});

it('limits each trigger type to three details and hints at the rest on hover', async () => {
  vi.mocked(api.load).mockResolvedValue({ id: 'pipeline-1', revision: 3, document: {
    name: 'Customers', definition: { formatVersion: 1, steps: [] }, workspace: {}, environments: {}, triggers: [
      ...['one.csv', 'two.csv', 'three.csv', 'four.csv'].map((path, index) => ({
        id: `file-${index}`, type: 'file' as const, path, change: 'added' as const, environments: ['development'],
      })),
    ],
  } });
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  const details = screen.getAllByText('File added')[0].closest('.pipeline-trigger-details')!;

  const detailContent = details.querySelector<HTMLElement>('.pipeline-trigger-details-content')!;
  expect(details).toHaveClass('has-overflow');
  expect(within(details as HTMLElement).getAllByText('File added')).toHaveLength(3);
  expect(details).toHaveAttribute('title', expect.stringContaining('four.csv'));
  expect(detailContent.children).toHaveLength(3);
});

it('labels pipelines without configured triggers as manual only', async () => {
  render(<PipelinesPage />);
  await screen.findByText('Customers');
  expect(screen.getByText('Manual only')).toBeInTheDocument();
});

it('keeps pipelines usable when schedules cannot be loaded', async () => {
  vi.mocked(api.schedules).mockRejectedValue(new Error('Server unavailable.'));
  render(<PipelinesPage />);

  expect(await screen.findByText('Customers')).toBeInTheDocument();
  expect(await screen.findByRole('alert')).toHaveTextContent('Schedules unavailable: Server unavailable.');
  expect(screen.getByRole('button', { name: 'Run Customers' })).toBeEnabled();
});
