import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { api } from '../pipeline/api';
import type { Run } from '../pipeline/types';
import { RunDetailsPage } from './RunDetailsPage';

vi.mock('../pipeline/api', () => ({ api: { getRun: vi.fn(), cancel: vi.fn(), load: vi.fn() } }));

const queued: Run = {
  id: 'run-1', pipelineId: 'pipeline-1', revision: 3, environment: 'test', status: 'Queued',
  rowsRead: 0, rowsWritten: 0, error: null, blockId: null, createdAt: '2026-11-20T10:00:00Z',
  startedAt: null, finishedAt: null, trigger: 'Manual',
};

beforeEach(() => {
  vi.mocked(api.getRun).mockReset();
  vi.mocked(api.cancel).mockReset();
  vi.mocked(api.load).mockReset();
});

it('shows the exact failed attempt and its failing step', async () => {
  vi.mocked(api.getRun).mockResolvedValue({ ...queued, pipelineName: 'Example', status: 'Failed', error: 'Output already exists.', blockId: 'output-1' });
  vi.mocked(api.load).mockResolvedValue({
    id: 'pipeline-1', revision: 3, document: { name: 'Example', workspace: {}, environments: {},
      definition: { formatVersion: 1, steps: [{ type: 'csvOutput', id: 'output-1', path: 'out.csv', delimiter: ',', hasHeader: true }] } },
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
      stepId: 'input-1', stepType: 'CsvStep', status: 'Succeeded',
      startedAt: '2026-11-20T10:00:00Z', finishedAt: '2026-11-20T10:00:01Z', error: null,
    }],
  });

  render(<RunDetailsPage runId="run-1" />);

  expect(await screen.findByRole('region', { name: 'Step execution log' })).toHaveTextContent('CSV input');
  expect(screen.getByRole('region', { name: 'Step execution log' })).toHaveTextContent('Succeeded');
});

it('requests cancellation and reflects the persisted terminal status', async () => {
  vi.mocked(api.getRun).mockResolvedValueOnce(queued).mockResolvedValueOnce({ ...queued, status: 'Cancelled' });
  vi.mocked(api.cancel).mockResolvedValue({ cancellationRequested: true });
  render(<RunDetailsPage runId="run-1" />);

  fireEvent.click(await screen.findByRole('button', { name: 'Cancel execution' }));

  await waitFor(() => expect(screen.getByText('Cancelled')).toBeInTheDocument());
  expect(api.cancel).toHaveBeenCalledWith('run-1');
  expect(screen.queryByRole('button', { name: 'Cancel execution' })).not.toBeInTheDocument();
});
