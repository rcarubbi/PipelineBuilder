import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { api } from '../pipeline/api';
import type { Run } from '../pipeline/types';
import { RunDetailsPage } from './RunDetailsPage';

vi.mock('../pipeline/api', () => ({ api: { getRun: vi.fn(), cancel: vi.fn(), stop: vi.fn(), retryRun: vi.fn(), load: vi.fn(), outputFiles: vi.fn() } }));

const queued: Run = {
  id: 'run-1', pipelineId: 'pipeline-1', revision: 3, environment: 'test', status: 'Queued',
  rowsRead: 0, rowsWritten: 0, error: null, blockId: null, createdAt: '2026-11-20T10:00:00Z',
  startedAt: null, finishedAt: null, trigger: 'Manual',
};

beforeEach(() => {
  vi.mocked(api.getRun).mockReset();
  vi.mocked(api.cancel).mockReset();
  vi.mocked(api.stop).mockReset();
  vi.mocked(api.retryRun).mockReset();
  vi.mocked(api.load).mockReset();
  vi.mocked(api.outputFiles).mockReset();
  vi.mocked(api.outputFiles).mockResolvedValue([]);
});

it('lists committed parts for a failed run but not unfinished files', async () => {
  vi.mocked(api.getRun).mockResolvedValue({ ...queued, status: 'Failed', error: 'Later batch failed.' });
  vi.mocked(api.outputFiles).mockResolvedValue([
    { runId: 'run-1', pipelineId: 'pipeline-1', pipelineName: 'Example', createdAt: '2026-11-20T10:00:00Z', fileName: 'result_1.csv', size: 12 },
    { runId: 'run-2', pipelineId: 'pipeline-1', pipelineName: 'Example', createdAt: '2026-11-20T10:00:00Z', fileName: 'other_1.csv', size: 9 },
  ]);

  render(<RunDetailsPage runId="run-1" />);

  expect(await screen.findByRole('link', { name: 'result_1.csv' })).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'other_1.csv' })).not.toBeInTheDocument();
});

it('queues a retry and links to the new attempt', async () => {
  vi.mocked(api.getRun).mockResolvedValue({ ...queued, status: 'Failed', error: 'Temporary input error.' });
  vi.mocked(api.retryRun).mockResolvedValue({ ...queued, id: 'run-2', trigger: 'Retry' });

  render(<RunDetailsPage runId="run-1" />);
  fireEvent.click(await screen.findByRole('button', { name: 'Retry from beginning' }));

  expect(await screen.findByText(/Retry queued:/)).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'run-2' })).toHaveAttribute('href', '/run/run-2');
  expect(api.retryRun).toHaveBeenCalledWith('run-1');
});

it('shows the exact failed attempt and its failing step', async () => {
  vi.mocked(api.getRun).mockResolvedValue({ ...queued, pipelineName: 'Example', status: 'Failed', error: 'Output already exists.', blockId: 'output-1' });
  vi.mocked(api.load).mockResolvedValue({
    id: 'pipeline-1', revision: 3, document: { name: 'Example', workspace: {}, environments: {},
      definition: { formatVersion: 1, steps: [{ type: 'write', id: 'output-1', provider: { providerType: 'csv', id: 'out-provider', path: 'out.csv', schema: [], delimiter: ',', hasHeader: true } }] } },
  });

  render(<RunDetailsPage runId="run-1" />);

  expect(await screen.findByText('Failed')).toBeInTheDocument();
  expect(screen.getByRole('alert')).toHaveTextContent('Output already exists.');
  expect(screen.getByRole('alert')).toHaveTextContent('CSV output');
  expect(screen.getByRole('heading', { name: 'Example' })).toBeInTheDocument();
  expect(api.getRun).toHaveBeenCalledWith('run-1');
});

it('shows persisted step execution status and timing', async () => {
  vi.mocked(api.getRun).mockResolvedValue({
    ...queued,
    status: 'Failed',
    stepLogs: [{
      stepId: 'input-1', stepType: 'Read (CSV)', status: 'Succeeded',
      startedAt: '2026-11-20T10:00:00Z', finishedAt: '2026-11-20T10:00:01Z', error: null,
    }],
  });

  render(<RunDetailsPage runId="run-1" />);

  expect(await screen.findByRole('region', { name: 'Step execution log' })).toHaveTextContent('Read CSV');
  expect(screen.getByRole('region', { name: 'Step execution log' })).toHaveTextContent('Succeeded');
});

it('requests cancellation and reflects the persisted terminal status', async () => {
  vi.mocked(api.getRun).mockResolvedValueOnce(queued).mockResolvedValueOnce({ ...queued, status: 'Cancelled' });
  vi.mocked(api.cancel).mockResolvedValue({ cancellationRequested: true });
  render(<RunDetailsPage runId="run-1" />);

  fireEvent.click(await screen.findByRole('button', { name: 'Cancel queued run' }));

  await waitFor(() => expect(screen.getByText('Cancelled')).toBeInTheDocument());
  expect(api.cancel).toHaveBeenCalledWith('run-1');
  expect(screen.queryByRole('button', { name: 'Cancel queued run' })).not.toBeInTheDocument();
});

it('refreshes when cancellation loses a race with the worker claim', async () => {
  vi.mocked(api.getRun).mockResolvedValueOnce(queued).mockResolvedValueOnce({ ...queued, status: 'Running' });
  vi.mocked(api.cancel).mockRejectedValue(new Error('Run is already running.'));
  render(<RunDetailsPage runId="run-1" />);

  fireEvent.click(await screen.findByRole('button', { name: 'Cancel queued run' }));

  expect(await screen.findByRole('button', { name: 'Stop execution' })).toBeInTheDocument();
  expect(screen.getByRole('alert')).toHaveTextContent('Run is already running.');
});

it('requests graceful stop for a running execution', async () => {
  vi.mocked(api.getRun).mockResolvedValueOnce({ ...queued, status: 'Running' })
    .mockResolvedValueOnce({ ...queued, status: 'Running', stopState: 'Requested' });
  vi.mocked(api.stop).mockResolvedValue({ stopRequested: true });
  render(<RunDetailsPage runId="run-1" />);

  fireEvent.click(await screen.findByRole('button', { name: 'Stop execution' }));

  await waitFor(() => expect(screen.getByRole('button', { name: 'Stop requested' })).toBeDisabled());
  expect(api.stop).toHaveBeenCalledWith('run-1');
});

it('shows a pending interruption instead of offering another stop request', async () => {
  vi.mocked(api.getRun).mockResolvedValue({ ...queued, status: 'Running', error: 'The RabbitMQ Stop subscription was lost.' });
  render(<RunDetailsPage runId="run-1" />);

  expect(await screen.findByText(/Execution interruption requested:/)).toHaveTextContent('Stop subscription was lost.');
  expect(screen.getByRole('button', { name: 'Interruption requested' })).toBeDisabled();
});
