import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SessionProvider } from '../auth/SessionContext';
import { api } from '../pipeline/api';
import { FilesPage } from './FilesPage';

vi.mock('../pipeline/api', () => ({
  api: {
    inputFiles: vi.fn(), pipelines: vi.fn(), uploadInput: vi.fn(), deleteInput: vi.fn(),
  },
}));

beforeEach(() => {
  vi.mocked(api.inputFiles).mockResolvedValue([
    { id: 'input-1', name: 'customers.csv', pipelineId: null, size: 2048, createdAt: '2026-11-30T10:00:00Z', runId: null },
    { id: 'output-1', name: 'result.parquet', pipelineId: 'pipeline-1', size: 4096, createdAt: '2026-11-30T10:01:00Z', runId: 'run-1' },
  ]);
  vi.mocked(api.pipelines).mockResolvedValue({
    pipelines: [{ id: 'pipeline-1', name: 'Customers', revision: 1, environments: ['dev'] }],
    page: 1, hasMore: false, totalCount: 1,
  });
  vi.mocked(api.uploadInput).mockResolvedValue({});
  vi.mocked(api.deleteInput).mockResolvedValue(undefined);
});

afterEach(() => vi.clearAllMocks());

it('browses folders and exposes uploaded and generated files as reusable downloads', async () => {
  const user = userEvent.setup();
  render(<SessionProvider value={{ session: { authenticated: true, email: 'operator@example.test', roles: ['pipeline.operator'] }, signOut() { } }}>
    <FilesPage />
  </SessionProvider>);

  await user.click(await screen.findByRole('button', { name: /Shared/ }));
  expect(await screen.findByText('customers.csv')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Download customers.csv' })).toHaveAttribute('href', '/api/v1/files/inputs/input-1/download');

  await user.click(screen.getByRole('button', { name: 'Folders' }));
  await user.click(screen.getByRole('button', { name: /Customers/ }));
  expect(await screen.findByText('result.parquet')).toBeInTheDocument();
  expect(screen.getByText(/Pipeline output/)).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Download result.parquet' })).toHaveAttribute('href', '/api/v1/files/inputs/output-1/download');
  await user.click(screen.getByRole('button', { name: 'Delete result.parquet' }));
  expect(screen.getByRole('dialog')).toHaveTextContent('Delete result.parquet?');
  await user.click(screen.getByRole('button', { name: 'Delete file' }));
  await waitFor(() => expect(api.deleteInput).toHaveBeenCalledWith('output-1'));
  expect(await screen.findByRole('status')).toHaveTextContent('Deleted result.parquet.');
  expect(screen.getByRole('status').closest('.toast-container')).toBeInTheDocument();
});

it('uploads selected file into the chosen pipeline taxonomy', async () => {
  const user = userEvent.setup();
  render(<SessionProvider value={{ session: { authenticated: true, email: 'operator@example.test', roles: ['pipeline.operator'] }, signOut() { } }}>
    <FilesPage />
  </SessionProvider>);

  await user.click(await screen.findByRole('button', { name: /Customers/ }));
  const file = new File(['id\n1'], 'customers.csv', { type: 'text/csv' });
  fireEvent.change(screen.getByLabelText('Upload file'), { target: { files: [file] } });

  await waitFor(() => expect(api.uploadInput).toHaveBeenCalledWith(file, 'pipeline-1'));
});

it('opens directly into the pipeline folder from the pipeline list link', async () => {
  window.history.replaceState(null, '', '/?page=files&pipeline=pipeline-1');
  render(<FilesPage />);

  expect(await screen.findByRole('heading', { name: 'Customers' })).toBeInTheDocument();
  expect(await screen.findByText('result.parquet')).toBeInTheDocument();
});
