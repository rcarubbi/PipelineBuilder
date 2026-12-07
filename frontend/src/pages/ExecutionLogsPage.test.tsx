import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { api } from '../pipeline/api';
import type { Run } from '../pipeline/types';
import { ExecutionLogsPage } from './ExecutionLogsPage';

vi.mock('../pipeline/api', () => ({ api: { history: vi.fn() } }));

const run: Run = {
  id: 'run-1', pipelineId: 'pipeline-1', pipelineName: 'Customers', revision: 3, environment: 'test', status: 'Succeeded',
  rowsRead: 10, rowsWritten: 7, error: null, blockId: null,
  createdAt: '2026-11-12T12:00:00Z', startedAt: '2026-11-12T12:00:01Z', finishedAt: '2026-11-12T12:00:02Z',
  trigger: 'Scheduled: nightly', triggeredBy: 'Scheduler',
};

beforeEach(() => { vi.mocked(api.history).mockReset(); history.replaceState(null, '', '/'); });
afterEach(() => vi.restoreAllMocks());

it('keeps execution history visible beneath the loading overlay during refresh', async () => {
  vi.mocked(api.history).mockResolvedValueOnce({ page: 1, hasMore: false, totalCount: 1, runs: [run] });
  render(<ExecutionLogsPage />);
  await screen.findByText('OK');
  vi.mocked(api.history).mockReturnValueOnce(new Promise(() => {}));
  await userEvent.setup().click(screen.getByRole('button', { name: 'Refresh history' }));
  expect(screen.getByText('OK')).toBeInTheDocument();
  expect(screen.getByText('Loading execution history…').closest('.loading-overlay')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Refresh history' })).toHaveAttribute('aria-busy', 'true');
});

it('shows OK and its summary in green, and Failure and its reason in red', async () => {
  vi.mocked(api.history).mockResolvedValue({ page: 1, hasMore: false, totalCount: 3, runs: [run,
    { ...run, id: 'run-2', status: 'Failed', error: 'Record 4 has an invalid age.', blockId: 'csv' },
    { ...run, id: 'run-3', status: 'Interrupted', error: 'The process stopped during execution.' },
  ] });
  render(<ExecutionLogsPage />);

  expect(await screen.findByText('OK')).toBeInTheDocument();
  const header = within(screen.getByRole('banner'));
  expect(header.getByRole('heading', { name: 'Pipeline Builder', level: 1 })).toBeInTheDocument();
  expect(screen.getByRole('navigation', { name: 'Breadcrumb' })).toHaveTextContent('Run history');
  expect(screen.getByText('OK').closest('.run-result')).toHaveClass('run-ok');
  expect(screen.getByText('Read 10 records · written 7 · filtered 3 · rejected 0.')).toBeInTheDocument();
  expect(screen.getAllByText('Customers')).toHaveLength(3);
  expect(screen.getAllByText('pipeline-1')).toHaveLength(3);
  expect(screen.getByText('Failure').closest('.run-result')).toHaveClass('run-failure');
  expect(screen.getByText('Failure')).toHaveClass('run-failure-badge');
  expect(screen.getByText('Record 4 has an invalid age.')).toBeInTheDocument();
  expect(screen.getByText('csv')).toBeInTheDocument();
  expect(screen.getByText('Interrupted').closest('.run-result')).toHaveClass('run-failure');
  expect(screen.getByText('The process stopped during execution.')).toBeInTheDocument();
  expect(screen.getAllByText('Trigger: Scheduled: nightly')).toHaveLength(3);
  expect(screen.getAllByText('Triggered by: Scheduler')).toHaveLength(3);
  expect(screen.getAllByRole('link', { name: 'Open run details' })[0]).toHaveAttribute('href', '/run/run-1');
});

it('distinguishes queued, running, cancelled and gracefully stopped runs', async () => {
  vi.mocked(api.history).mockResolvedValue({ page: 1, hasMore: false, totalCount: 4, runs: ['Queued', 'Running', 'Cancelled', 'Stopped'].map(status => ({ ...run, id: `run-${status}`, status: status as Run['status'] })) });
  render(<ExecutionLogsPage />);

  for (const status of ['Queued', 'Running', 'Cancelled', 'Stopped']) expect((await screen.findByText(status)).closest('.run-result')).toHaveClass('run-pending');
  expect(screen.getByText('Execution stopped gracefully.')).toBeInTheDocument();
  expect(screen.getByText('Execution was cancelled.')).toBeInTheDocument();
  expect(screen.queryByText('OK')).not.toBeInTheDocument();
});

it('shows the account that manually triggered a run', async () => {
  vi.mocked(api.history).mockResolvedValue({
    page: 1, hasMore: false, totalCount: 1,
    runs: [{ ...run, trigger: 'Manual', triggeredBy: 'operator@example.test' }],
  });
  render(<ExecutionLogsPage />);

  expect(await screen.findByText('Triggered by: operator@example.test')).toBeInTheDocument();
});

it('handles empty history and refreshes it', async () => {
  vi.mocked(api.history).mockResolvedValueOnce({ page: 1, hasMore: false, totalCount: 0, runs: [] }).mockResolvedValueOnce({ page: 1, hasMore: false, totalCount: 1, runs: [run] });
  render(<ExecutionLogsPage />);
  expect(await screen.findByText('No executions on this page.')).toBeInTheDocument();

  await userEvent.setup().click(screen.getByRole('button', { name: 'Refresh history' }));

  expect(await screen.findByText('OK')).toBeInTheDocument();
  expect(api.history).toHaveBeenCalledTimes(2);
});

it('navigates between pages, neighbors, first and last', async () => {
  vi.mocked(api.history).mockResolvedValueOnce({ page: 1, hasMore: true, totalCount: 250, runs: [run] })
    .mockResolvedValueOnce({ page: 2, hasMore: true, totalCount: 250, runs: [{ ...run, id: 'older', status: 'Failed', error: 'Invalid record.' }] })
    .mockResolvedValueOnce({ page: 10, hasMore: false, totalCount: 250, runs: [{ ...run, id: 'last', status: 'Failed', error: 'Last page.' }] })
    .mockResolvedValueOnce({ page: 1, hasMore: true, totalCount: 250, runs: [run] });
  render(<ExecutionLogsPage />);
  await screen.findByText('OK');
  expect(screen.getByRole('button', { name: 'First page' })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Page 2' })).toBeInTheDocument();

  await userEvent.setup().click(screen.getByRole('button', { name: 'Next page' }));

  expect(await screen.findByText('Failure')).toBeInTheDocument();
  expect(api.history).toHaveBeenLastCalledWith(2, undefined, 25);
  expect(screen.getByText('Page 2 of 10 · 250 total')).toBeInTheDocument();
  await userEvent.setup().click(screen.getByRole('button', { name: 'Last page' }));
  expect(await screen.findByText('Last page.')).toBeInTheDocument();
  expect(api.history).toHaveBeenLastCalledWith(10, undefined, 25);
  expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
  await userEvent.setup().click(screen.getByRole('button', { name: 'First page' }));
  expect(api.history).toHaveBeenLastCalledWith(1, undefined, 25);
});

it('keeps the same page size when navigating to a partially filled last page', async () => {
  const firstPage = Array.from({ length: 25 }, (_, index) => ({ ...run, id: `run-${index}` }));
  vi.mocked(api.history).mockResolvedValueOnce({ page: 1, hasMore: true, totalCount: 26, runs: firstPage })
    .mockResolvedValueOnce({ page: 2, hasMore: false, totalCount: 26, runs: [{ ...run, id: 'last-run' }] });
  render(<ExecutionLogsPage />);

  await screen.findAllByText('OK');
  expect(api.history).toHaveBeenCalledWith(1, undefined, 25);
  await userEvent.setup().click(screen.getByRole('button', { name: 'Last page' }));
  expect(await screen.findByText('Page 2 of 2 · 26 total')).toBeInTheDocument();
  expect(api.history).toHaveBeenLastCalledWith(2, undefined, 25);
});

it('shows request errors and lets the user retry', async () => {
  vi.mocked(api.history).mockRejectedValueOnce(new Error('Server unavailable.')).mockResolvedValueOnce({ page: 1, hasMore: false, totalCount: 1, runs: [run] });
  render(<ExecutionLogsPage />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Server unavailable.');

  await userEvent.setup().click(screen.getByRole('button', { name: 'Refresh history' }));

  expect(await screen.findByText('OK')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

it('requests only the selected pipeline history', async () => {
  history.replaceState(null, '', '/logs?pipeline=pipeline-1');
  vi.mocked(api.history).mockResolvedValue({ page: 1, hasMore: false, totalCount: 1, pipelineName: 'Customers', runs: [run] });
  render(<ExecutionLogsPage />);

  await screen.findByText('OK');

  expect(api.history).toHaveBeenCalledWith(1, 'pipeline-1', 25);
  const navigation = within(screen.getByRole('navigation', { name: 'Main navigation' }));
  expect(navigation.getByRole('link', { name: 'Pipelines' })).toHaveAttribute('href', '/pipelines');
  expect(screen.getByRole('heading', { name: 'Run history', level: 2 })).toBeInTheDocument();
  expect(screen.getByText(/Showing runs for/)).toHaveTextContent('Customers');
  expect(screen.getByText(/Showing runs for/)).toHaveTextContent('pipeline-1');
  const table = within(screen.getByRole('table', { name: 'Execution logs' }));
  expect(table.queryByText('pipeline-1')).not.toBeInTheDocument();
  expect(screen.queryByText(/Pipeline executions — page/)).not.toBeInTheDocument();
});
